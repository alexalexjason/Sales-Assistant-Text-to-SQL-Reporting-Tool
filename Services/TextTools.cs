using System.Text.Json;

namespace ReportingAssistant.Services;

internal static class TextTools
{
    /// <summary>Removes a ```json or ```sql fence if the model wrapped its answer in one.</summary>
    public static string StripCodeFence(string text)
    {
        var s = text.Trim();
        if (!s.StartsWith("```", StringComparison.Ordinal)) return s;

        var firstNewline = s.IndexOf('\n');
        s = firstNewline >= 0 ? s[(firstNewline + 1)..] : "";
        var closing = s.LastIndexOf("```", StringComparison.Ordinal);
        if (closing >= 0) s = s[..closing];
        return s.Trim();
    }

    public static string Shorten(string? text, int max)
    {
        if (string.IsNullOrEmpty(text)) return "";
        var oneLine = text.Replace("\r", " ").Replace("\n", " ");
        return oneLine.Length <= max ? oneLine : oneLine[..(max - 3)] + "...";
    }

    public static string GetText(JsonElement obj, string name) =>
        obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String
            ? (v.GetString() ?? "").Trim()
            : "";

    public static bool GetFlag(JsonElement obj, string name) =>
        obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;

    public static List<string> GetTextList(JsonElement obj, string name)
    {
        var list = new List<string>();
        if (obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in v.EnumerateArray())
            {
                var s = item.ValueKind == JsonValueKind.String ? item.GetString() : null;
                if (!string.IsNullOrWhiteSpace(s)) list.Add(s.Trim());
            }
        }
        return list;
    }
}
