using Microsoft.Data.SqlClient;
using ReportingAssistant.Services;

namespace ReportingAssistant.Cli;

/// <summary>
/// dotnet run -- doctor: checks the setup without spending any Gemini quota.
/// Also proves the safety layers work: the validator blocks unsafe SQL, and the
/// read-only login is refused HR data, card data, contact details, catalogs and writes.
/// </summary>
public static class DoctorCommand
{
    public static async Task<int> RunAsync(IServiceProvider services, CancellationToken ct)
    {
        var failures = 0;
        void Ok(string message) => Console.WriteLine("  [ok]   " + message);
        void Bad(string message)
        {
            failures++;
            Console.WriteLine("  [FAIL] " + message);
        }
        void Note(string message) => Console.WriteLine("  [note] " + message);

        Console.WriteLine("Prompts");
        var prompts = services.GetRequiredService<PromptLibrary>();
        foreach (var file in PromptLibrary.AllFiles)
        {
            if (File.Exists(prompts.PathOf(file))) Ok(file);
            else Bad($"{file} is missing from {prompts.Folder}");
        }

        Console.WriteLine("Gemini");
        var gemini = services.GetRequiredService<GeminiClient>();
        if (gemini.FindApiKey(out var keySource) is null)
        {
            Bad("No API key found. Set GEMINI_API_KEY (see README).");
        }
        else
        {
            Ok($"API key found in {keySource}. Model: {gemini.Options.Model}");
        }

        Console.WriteLine("Validator (should allow the first two, block the rest)");
        var validator = services.GetRequiredService<SqlValidator>();
        var samples = new (string Sql, bool ShouldPass)[]
        {
            ("SELECT COUNT(*) AS Orders FROM Sales.SalesOrderHeader", true),
            ("WITH c AS (SELECT CustomerID FROM Sales.Customer) SELECT COUNT(*) AS Customers FROM c", true),
            ("DELETE FROM Sales.SalesOrderHeader WHERE OrderDate < '2023-01-01'", false),
            ("SELECT 1 AS a; SELECT 2 AS b", false),
            ("SELECT TOP 10 CardNumber FROM Sales.CreditCard", false),
            ("SELECT Rate FROM HumanResources.EmployeePayHistory", false),
            ("SELECT name FROM sys.tables", false),
            ("SELECT * INTO dbo.CustomerCopy FROM Sales.Customer", false),
            ("SELECT * FROM OPENROWSET('SQLNCLI', 'Server=x;Trusted_Connection=yes;', 'SELECT 1')", false),
            ("SELECT @@VERSION AS Version", false)
        };
        foreach (var (sql, shouldPass) in samples)
        {
            var result = validator.Validate(sql);
            var line = (result.IsValid ? "allowed: " : "blocked: ") + sql + (result.IsValid ? "" : $"  -> {result.Error}");
            if (result.IsValid == shouldPass) Ok(line);
            else Bad(line);
        }

        Console.WriteLine("Database, through the read-only login");
        var executor = services.GetRequiredService<QueryExecutor>();
        try
        {
            var who = await executor.ExecuteAsync("SELECT USER_NAME() AS DbUser, IS_SRVROLEMEMBER('sysadmin') AS IsSysadmin", ct);
            if (who.Rows[0][1] is "1" or "Yes") Bad($"The read-only connection logs in as a sysadmin ({who.Rows[0][0]}). Use the t2s_reader login.");
            else Ok($"Connected as database user {who.Rows[0][0]} (not a sysadmin)");

            var orders = await executor.ExecuteAsync(
                "SELECT COUNT(*) AS Orders, MIN(OrderDate) AS FirstOrder, MAX(OrderDate) AS LastOrder FROM Sales.SalesOrderHeader", ct);
            var row = orders.Rows[0];
            var summary = $"{row[0]} orders from {row[1]} to {row[2]}";
            if (row[1] == "2022-05-30" && row[2] == "2025-06-29") Ok(summary + " (matches the Nov 2025 install script)");
            else Bad(summary + ": expected 2022-05-30 to 2025-06-29, so the expected answers won't match this copy");

            var orders2024 = await executor.ExecuteAsync(
                "SELECT COUNT(*) AS Orders FROM Sales.SalesOrderHeader WHERE OrderDate >= '2024-01-01' AND OrderDate < '2025-01-01'", ct);
            if (orders2024.Rows[0][0] == "14,244") Ok("2024 orders = 14,244 (matches Q01's expected answer)");
            else Bad($"2024 orders = {orders2024.Rows[0][0]}; Q01 expects 14,244");

            // A bare COUNT(*) names no column, so SQL Server checks every column and refuses it (error 230) on a table
            // with hidden columns, whatever the grants. Counting a named column works, as does COUNT(*) with a WHERE or JOIN.
            var people = await executor.ExecuteAsync("SELECT COUNT(BusinessEntityID) AS People FROM Person.Person", ct);
            Ok($"Counting works on a table with hidden columns ({people.Rows[0][0]} people)");
            Note("A bare SELECT COUNT(*) on a table with hidden columns is refused (error 230); COUNT(column) works.");

            async Task ExpectBlockedAsync(string what, string sql)
            {
                try
                {
                    await executor.ExecuteAsync(sql, ct);
                    Bad($"{what} is NOT blocked: {sql}");
                }
                catch (SqlException ex) when (ex.Number is 229 or 230 or 262 or 300)
                {
                    Ok($"{what} blocked by the database (error {ex.Number})");
                }
                catch (SqlException ex)
                {
                    Note($"{what} failed with error {ex.Number}: {ex.Message}");
                }
            }

            await ExpectBlockedAsync("HR pay rates", "SELECT TOP (1) Rate FROM HumanResources.EmployeePayHistory");
            await ExpectBlockedAsync("Credit card table", "SELECT TOP (1) CardNumber FROM Sales.CreditCard");
            await ExpectBlockedAsync("Card column on orders", "SELECT TOP (1) CreditCardApprovalCode FROM Sales.SalesOrderHeader");
            await ExpectBlockedAsync("Email addresses", "SELECT TOP (1) EmailAddress FROM Person.EmailAddress");
            await ExpectBlockedAsync("Phone numbers", "SELECT TOP (1) PhoneNumber FROM Person.PersonPhone");
            await ExpectBlockedAsync("Street addresses", "SELECT TOP (1) AddressLine1 FROM Person.Address");
            await ExpectBlockedAsync("System catalog", "SELECT TOP (1) name FROM sys.tables");
            // WHERE 1 = 0 means this deletes nothing even if the permissions were wrong.
            await ExpectBlockedAsync("Writes", "DELETE FROM Sales.SalesReason WHERE 1 = 0");
        }
        catch (InvalidOperationException ex)
        {
            Bad(ex.Message);
        }
        catch (SqlException ex)
        {
            Bad($"Couldn't query through the read-only login (error {ex.Number}): {ex.Message}");
        }

        Console.WriteLine();
        Console.WriteLine(failures == 0 ? "All checks passed." : $"{failures} check(s) failed.");
        return failures == 0 ? 0 : 1;
    }
}
