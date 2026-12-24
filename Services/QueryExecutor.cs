using System.Data;
using System.Globalization;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Options;

namespace ReportingAssistant.Services;

public sealed record QueryResult(List<string> Columns, List<List<string>> Rows, bool Truncated);

/// <summary>
/// Runs SQL through the read-only login (ConnectionStrings:ReadOnly) with a timeout and a row cap.
/// It runs whatever it is given: the pipeline must validate the SQL first.
/// </summary>
public sealed class QueryExecutor
{
    private readonly IConfiguration _configuration;
    private readonly IOptionsMonitor<AssistantOptions> _options;

    public QueryExecutor(IConfiguration configuration, IOptionsMonitor<AssistantOptions> options)
    {
        _configuration = configuration;
        _options = options;
    }

    public async Task<QueryResult> ExecuteAsync(string sql, CancellationToken ct)
    {
        var options = _options.CurrentValue;
        var connectionString = _configuration.GetConnectionString("ReadOnly");
        if (string.IsNullOrWhiteSpace(connectionString) || connectionString.Contains("SET_BY_SETUP_SCRIPT", StringComparison.Ordinal))
        {
            throw new InvalidOperationException("ConnectionStrings:ReadOnly isn't set. Run setup\\Setup-Database.ps1 (see README).");
        }

        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(ct);
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.CommandTimeout = options.QueryTimeoutSeconds;

        await using var reader = await command.ExecuteReaderAsync(CommandBehavior.SingleResult, ct);
        var columns = new List<string>();
        for (var i = 0; i < reader.FieldCount; i++)
        {
            columns.Add(reader.GetName(i));
        }

        var rows = new List<List<string>>();
        var truncated = false;
        while (await reader.ReadAsync(ct))
        {
            if (rows.Count >= options.MaxRows)
            {
                truncated = true;
                break;
            }
            var row = new List<string>(reader.FieldCount);
            for (var i = 0; i < reader.FieldCount; i++)
            {
                row.Add(ValueFormatter.Format(reader.GetValue(i), columns[i]));
            }
            rows.Add(row);
        }

        if (truncated)
        {
            // Stop the server sending the rest instead of draining it.
            command.Cancel();
            try { await reader.CloseAsync(); } catch (SqlException) { /* cancelling can surface as an error; the rows we kept are fine */ }
        }

        return new QueryResult(columns, rows, truncated);
    }
}

/// <summary>Turns database values into display text: money and decimals to 2 places, counts with thousands separators.</summary>
public static class ValueFormatter
{
    public static string Format(object? value, string column)
    {
        switch (value)
        {
            case null:
            case DBNull:
                return "";
            case decimal dec:
                return dec.ToString("N2", CultureInfo.InvariantCulture);
            case double dbl:
                return dbl.ToString("N2", CultureInfo.InvariantCulture);
            case float flt:
                return flt.ToString("N2", CultureInfo.InvariantCulture);
            case int or long or short or byte:
                var whole = Convert.ToInt64(value, CultureInfo.InvariantCulture);
                return LooksLikeCode(column)
                    ? whole.ToString(CultureInfo.InvariantCulture)
                    : whole.ToString("N0", CultureInfo.InvariantCulture);
            case DateTime dt:
                return dt.TimeOfDay == TimeSpan.Zero
                    ? dt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
                    : dt.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
            case bool b:
                return b ? "Yes" : "No";
            case byte[]:
                return "(binary)";
            default:
                return Convert.ToString(value, CultureInfo.InvariantCulture) ?? "";
        }
    }

    // IDs, years and month numbers read better without a thousands separator (29818, not 29,818).
    private static bool LooksLikeCode(string column)
    {
        var c = column.ToLowerInvariant();
        return c.EndsWith("id", StringComparison.Ordinal) || c.Contains("year") || c.Contains("month") || c.Contains("quarter");
    }
}
