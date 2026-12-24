using System.Globalization;
using System.Text;

namespace ReportingAssistant.Services;

/// <summary>Minimal RFC 4180 CSV reading and writing (quoted fields may contain commas and line breaks).</summary>
public static class Csv
{
    private static readonly char[] NeedsQuoting = { ',', '"', '\n', '\r' };

    public static string Line(IEnumerable<string?> values) => string.Join(",", values.Select(Escape));

    public static string Escape(string? value)
    {
        value ??= "";
        // Stop spreadsheet apps treating text such as "=..." as a formula. Negative numbers are left alone.
        if (value.Length > 0
            && (value[0] is '=' or '+' or '@' or '\t'
                || (value[0] == '-' && !double.TryParse(value, NumberStyles.Any, CultureInfo.InvariantCulture, out _))))
        {
            value = "'" + value;
        }

        var quote = value.IndexOfAny(NeedsQuoting) >= 0 || value.StartsWith(' ') || value.EndsWith(' ');
        return quote ? "\"" + value.Replace("\"", "\"\"") + "\"" : value;
    }

    public static List<List<string>> Parse(string text)
    {
        var rows = new List<List<string>>();
        var row = new List<string>();
        var field = new StringBuilder();
        var inQuotes = false;

        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (inQuotes)
            {
                if (c == '"')
                {
                    if (i + 1 < text.Length && text[i + 1] == '"')
                    {
                        field.Append('"');
                        i++;
                    }
                    else
                    {
                        inQuotes = false;
                    }
                }
                else
                {
                    field.Append(c);
                }
            }
            else if (c == '"')
            {
                inQuotes = true;
            }
            else if (c == ',')
            {
                row.Add(field.ToString());
                field.Clear();
            }
            else if (c == '\n')
            {
                row.Add(field.ToString());
                field.Clear();
                rows.Add(row);
                row = new List<string>();
            }
            else if (c != '\r')
            {
                field.Append(c);
            }
        }

        if (field.Length > 0 || row.Count > 0)
        {
            row.Add(field.ToString());
            rows.Add(row);
        }
        return rows;
    }
}

/// <summary>Plain-text version of a result table, for the CSV files and the console.</summary>
public static class ResultText
{
    public static string Render(AssistantResponse r, int maxRows)
    {
        if (!r.Executed || r.Columns.Count == 0) return "";

        var lines = new List<string>
        {
            string.Join(" | ", r.Columns.Select((c, i) => string.IsNullOrWhiteSpace(c) ? $"Column{i + 1}" : c))
        };
        lines.AddRange(r.Rows.Take(maxRows).Select(row => string.Join(" | ", row)));
        if (r.Rows.Count > maxRows)
        {
            lines.Add($"... {r.Rows.Count - maxRows} more row(s)");
        }
        if (r.Truncated)
        {
            lines.Add($"(stopped at the row cap of {r.RowCount})");
        }
        return string.Join("\n", lines);
    }
}
