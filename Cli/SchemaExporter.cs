using System.Text;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Options;
using ReportingAssistant.Services;

namespace ReportingAssistant.Cli;

/// <summary>
/// dotnet run -- export-schema: rewrites Prompts/schema.txt from the live database, so the column list
/// the model sees matches the real tables. Uses ConnectionStrings:Admin (Windows login), because the
/// read-only login is not allowed to read the system catalogs.
/// </summary>
public static class SchemaExporter
{
    // Column types a reporting query never needs; they would only add noise to the prompt.
    private static readonly HashSet<string> SkippedTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "xml", "geography", "geometry", "hierarchyid", "varbinary", "image", "uniqueidentifier"
    };

    private static readonly HashSet<string> ReservedWords = new(StringComparer.OrdinalIgnoreCase) { "Group", "Order", "Key" };

    public static async Task<int> RunAsync(IServiceProvider services, CancellationToken ct)
    {
        var configuration = services.GetRequiredService<IConfiguration>();
        var options = services.GetRequiredService<IOptionsMonitor<AssistantOptions>>().CurrentValue;
        var prompts = services.GetRequiredService<PromptLibrary>();
        var connectionString = configuration.GetConnectionString("Admin");
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            Console.WriteLine("ConnectionStrings:Admin isn't set.");
            return 1;
        }

        var hidden = new HashSet<string>(options.HiddenColumns, StringComparer.OrdinalIgnoreCase);
        var columnsByTable = options.AllowedTables.ToDictionary(t => t, _ => new List<string>(), StringComparer.OrdinalIgnoreCase);

        const string sql = """
            SELECT TABLE_SCHEMA, TABLE_NAME, COLUMN_NAME, DATA_TYPE,
                   CHARACTER_MAXIMUM_LENGTH, NUMERIC_PRECISION, NUMERIC_SCALE
            FROM INFORMATION_SCHEMA.COLUMNS
            ORDER BY TABLE_SCHEMA, TABLE_NAME, ORDINAL_POSITION
            """;

        await using (var connection = new SqlConnection(connectionString))
        {
            await connection.OpenAsync(ct);
            await using var command = new SqlCommand(sql, connection);
            await using var reader = await command.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                var table = $"{reader.GetString(0)}.{reader.GetString(1)}";
                if (!columnsByTable.TryGetValue(table, out var columns)) continue;

                var column = reader.GetString(2);
                var type = reader.GetString(3);
                if (hidden.Contains($"{table}.{column}") || column.Equals("rowguid", StringComparison.OrdinalIgnoreCase) || SkippedTypes.Contains(type))
                {
                    continue;
                }

                var length = reader.IsDBNull(4) ? (int?)null : Convert.ToInt32(reader.GetValue(4));
                var precision = reader.IsDBNull(5) ? (int?)null : Convert.ToInt32(reader.GetValue(5));
                var scale = reader.IsDBNull(6) ? (int?)null : Convert.ToInt32(reader.GetValue(6));
                var shownType = type.ToLowerInvariant() switch
                {
                    "nvarchar" or "varchar" or "nchar" or "char" => $"{type}({(length == -1 ? "max" : length?.ToString())})",
                    "decimal" or "numeric" => $"{type}({precision},{scale})",
                    _ => type
                };
                var shownName = ReservedWords.Contains(column) ? $"[{column}]" : column;
                columns.Add($"{shownName} {shownType}");
            }
        }

        var text = new StringBuilder();
        foreach (var table in options.AllowedTables)
        {
            var columns = columnsByTable[table];
            if (columns.Count == 0)
            {
                Console.WriteLine($"  warning: {table} wasn't found in the database");
                continue;
            }
            text.Append(table).Append(": ").AppendLine(string.Join(", ", columns));
        }

        var path = prompts.PathOf(PromptLibrary.SchemaFile);
        var previous = File.Exists(path) ? File.ReadAllText(path).Replace("\r\n", "\n").Trim() : "";
        var next = text.ToString().Replace("\r\n", "\n").Trim();
        if (previous == next)
        {
            Console.WriteLine($"{path} already matches the database. Nothing changed.");
            return 0;
        }

        File.WriteAllText(path, next + "\n", new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        Console.WriteLine($"Wrote {path} ({options.AllowedTables.Count} tables). Review the change before your graded runs.");
        return 0;
    }
}
