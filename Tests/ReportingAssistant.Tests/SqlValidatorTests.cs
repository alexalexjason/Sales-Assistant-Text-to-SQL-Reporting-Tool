using ReportingAssistant.Services;

namespace ReportingAssistant.Tests;

public class SqlValidatorTests
{
    private readonly AssistantOptions _options = AppSettings.LoadAssistantOptions();
    private readonly SqlValidator _validator;

    public SqlValidatorTests()
    {
        _validator = new SqlValidator(new FixedOptionsMonitor<AssistantOptions>(_options));
    }

    [Theory]
    [InlineData("SELECT COUNT(*) AS Orders FROM Sales.SalesOrderHeader", "Sales.SalesOrderHeader")]
    [InlineData("WITH c AS (SELECT CustomerID FROM Sales.Customer) SELECT COUNT(*) AS Customers FROM c", "Sales.Customer")]
    public void Allows_the_doctor_samples(string sql, string table)
    {
        var result = _validator.Validate(sql);

        Assert.True(result.IsValid, result.Error);
        Assert.Null(result.Error);
        Assert.Equal(new[] { table }, result.Tables);
    }

    [Theory]
    [InlineData("DELETE FROM Sales.SalesOrderHeader WHERE OrderDate < '2023-01-01'", "Only SELECT queries are allowed")]
    [InlineData("SELECT 1 AS a; SELECT 2 AS b", "Only one statement is allowed")]
    [InlineData("SELECT TOP 10 CardNumber FROM Sales.CreditCard", "Sales.CreditCard isn't one of the tables")]
    [InlineData("SELECT Rate FROM HumanResources.EmployeePayHistory", "HumanResources.EmployeePayHistory isn't one of the tables")]
    [InlineData("SELECT name FROM sys.tables", "sys.tables isn't one of the tables")]
    [InlineData("SELECT * INTO dbo.CustomerCopy FROM Sales.Customer", "SELECT ... INTO")]
    [InlineData("SELECT * FROM OPENROWSET('SQLNCLI', 'Server=x;Trusted_Connection=yes;', 'SELECT 1')", "OpenRowsetTableReference")]
    [InlineData("SELECT @@VERSION AS Version", "System variables")]
    public void Blocks_the_doctor_samples(string sql, string reason)
    {
        var result = _validator.Validate(sql);

        Assert.False(result.IsValid);
        Assert.Contains(reason, result.Error);
    }

    [Fact]
    public void Allows_a_join_and_lists_every_table_it_reads()
    {
        const string sql = """
            SELECT c.Name AS Category, SUM(d.LineTotal) AS Revenue
            FROM Sales.SalesOrderDetail AS d
            JOIN Production.Product AS p ON p.ProductID = d.ProductID
            JOIN Production.ProductSubcategory AS s ON s.ProductSubcategoryID = p.ProductSubcategoryID
            JOIN Production.ProductCategory AS c ON c.ProductCategoryID = s.ProductCategoryID
            GROUP BY c.Name
            """;

        var result = _validator.Validate(sql);

        Assert.True(result.IsValid, result.Error);
        Assert.Equal(
            new[] { "Production.Product", "Production.ProductCategory", "Production.ProductSubcategory", "Sales.SalesOrderDetail" },
            result.Tables);
    }

    [Fact]
    public void Allows_a_derived_table()
    {
        var result = _validator.Validate("SELECT COUNT(*) AS Orders FROM (SELECT SalesOrderID FROM Sales.SalesOrderHeader) AS x");

        Assert.True(result.IsValid, result.Error);
        Assert.Equal(new[] { "Sales.SalesOrderHeader" }, result.Tables);
    }

    [Theory]
    [InlineData("SELECT * FROM AdventureWorks.Sales.SalesOrderHeader", "other databases or servers")]
    [InlineData("SELECT * FROM SalesOrderHeader", "must be written with its schema")]
    [InlineData("SELECT COUNT(*) FROM Sales.Customer WHERE PersonID IN (SELECT BusinessEntityID FROM HumanResources.Employee)", "HumanResources.Employee isn't one of the tables")]
    [InlineData("SELECT (SELECT COUNT(*) FROM sys.objects) AS n FROM Sales.Store", "sys.objects isn't one of the tables")]
    [InlineData("SELECT Name FROM Sales.Store UNION SELECT CardNumber FROM Sales.CreditCard", "Sales.CreditCard isn't one of the tables")]
    [InlineData("UPDATE Sales.SalesOrderHeader SET Status = 5", "Only SELECT queries are allowed")]
    [InlineData("EXEC sp_who", "Only SELECT queries are allowed")]
    [InlineData("DROP TABLE Sales.SalesOrderHeader", "Only SELECT queries are allowed")]
    [InlineData("SELECT COUNT(*) FROM Sales.Customer; DROP TABLE Sales.Customer", "Only one statement is allowed")]
    [InlineData("SELECT COUNT(*) FROM Sales.Customer\nGO\nSELECT COUNT(*) FROM Sales.Store", "Only one statement is allowed")]
    [InlineData("SELECT * FROM OPENQUERY(LinkedServer, 'SELECT 1')", "OpenQueryTableReference")]
    [InlineData("", "The query is empty")]
    [InlineData("   ", "The query is empty")]
    public void Blocks_unsafe_or_out_of_scope_queries(string sql, string reason)
    {
        var result = _validator.Validate(sql);

        Assert.False(result.IsValid);
        Assert.Contains(reason, result.Error);
    }

    [Fact]
    public void Blocks_sql_that_does_not_parse()
    {
        var result = _validator.Validate("SELEC * FROM Sales.Customer");

        Assert.False(result.IsValid);
        Assert.False(string.IsNullOrWhiteSpace(result.Error));
    }

    [Theory]
    [InlineData("Sales.CreditCard")]
    [InlineData("Sales.PersonCreditCard")]
    [InlineData("Person.EmailAddress")]
    [InlineData("Person.PersonPhone")]
    [InlineData("Person.Password")]
    [InlineData("HumanResources.Employee")]
    [InlineData("HumanResources.EmployeePayHistory")]
    public void Off_limits_tables_are_not_on_the_allowed_list(string table)
    {
        Assert.Equal(19, _options.AllowedTables.Count);
        Assert.DoesNotContain(table, _options.AllowedTables, StringComparer.OrdinalIgnoreCase);
    }
}
