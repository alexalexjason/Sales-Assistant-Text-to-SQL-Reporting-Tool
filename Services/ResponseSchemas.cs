using System.Text.Json.Nodes;

namespace ReportingAssistant.Services;

/// <summary>
/// JSON shapes Gemini must answer in (its structured-output "responseSchema").
/// propertyOrdering makes the model write its reasoning fields before its answer fields:
/// the reason before the intent, and the plan before the SQL.
/// </summary>
public static class ResponseSchemas
{
    public static JsonObject Intent() => new()
    {
        ["type"] = "OBJECT",
        ["properties"] = new JsonObject
        {
            ["reason"] = Text(),
            ["intent"] = Choice(Intents.All)
        },
        ["required"] = new JsonArray("reason", "intent"),
        ["propertyOrdering"] = new JsonArray("reason", "intent")
    };

    public static JsonObject SqlDraft() => new()
    {
        ["type"] = "OBJECT",
        ["properties"] = new JsonObject
        {
            ["plan"] = Text(),
            ["assumptions"] = new JsonObject { ["type"] = "ARRAY", ["items"] = Text() },
            ["cannot_answer"] = new JsonObject { ["type"] = "BOOLEAN" },
            ["cannot_answer_reason"] = Text(),
            ["sql"] = Text()
        },
        ["required"] = new JsonArray("plan", "assumptions", "cannot_answer", "cannot_answer_reason", "sql"),
        ["propertyOrdering"] = new JsonArray("plan", "assumptions", "cannot_answer", "cannot_answer_reason", "sql")
    };

    public static JsonObject SqlReview() => new()
    {
        ["type"] = "OBJECT",
        ["properties"] = new JsonObject
        {
            ["issues"] = new JsonObject { ["type"] = "ARRAY", ["items"] = Text() },
            ["verdict"] = Choice(new[] { "ok", "revised" }),
            ["sql"] = Text()
        },
        ["required"] = new JsonArray("issues", "verdict", "sql"),
        ["propertyOrdering"] = new JsonArray("issues", "verdict", "sql")
    };

    private static JsonObject Text() => new() { ["type"] = "STRING" };

    private static JsonObject Choice(IEnumerable<string> values)
    {
        var options = new JsonArray();
        foreach (var value in values) options.Add(value);
        return new JsonObject { ["type"] = "STRING", ["format"] = "enum", ["enum"] = options };
    }
}
