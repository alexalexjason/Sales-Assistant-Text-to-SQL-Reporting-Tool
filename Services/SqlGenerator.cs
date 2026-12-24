using System.Text.Json;

namespace ReportingAssistant.Services;

public sealed record SqlDraft(string Plan, List<string> Assumptions, bool CannotAnswer, string CannotAnswerReason, string Sql);

public sealed record SqlReview(List<string> Issues, string Verdict, string Sql);

/// <summary>
/// T3: writes the SQL. One call plans and then writes (the plan field comes before the sql field),
/// and a second call critiques the draft and may revise it.
/// Both see the schema; both see the business rules only when they are switched on (Run 2).
/// </summary>
public sealed class SqlGenerator
{
    private readonly GeminiClient _gemini;
    private readonly PromptLibrary _prompts;

    public SqlGenerator(GeminiClient gemini, PromptLibrary prompts)
    {
        _gemini = gemini;
        _prompts = prompts;
    }

    public async Task<SqlDraft> GenerateAsync(string question, bool useBusinessRules, CancellationToken ct)
    {
        var system = _prompts.Render(PromptLibrary.SqlGeneratorFile, PromptValues(useBusinessRules, includeExamples: true));
        var reply = await _gemini.GenerateJsonAsync(system, "Question: " + question, ResponseSchemas.SqlDraft(), ct);

        using var doc = JsonDocument.Parse(reply.Text);
        var root = doc.RootElement;
        return new SqlDraft(
            TextTools.GetText(root, "plan"),
            TextTools.GetTextList(root, "assumptions"),
            TextTools.GetFlag(root, "cannot_answer"),
            TextTools.GetText(root, "cannot_answer_reason"),
            TextTools.StripCodeFence(TextTools.GetText(root, "sql")));
    }

    public async Task<SqlReview> ReviewAsync(string question, SqlDraft draft, bool useBusinessRules, CancellationToken ct)
    {
        var system = _prompts.Render(PromptLibrary.SqlCriticFile, PromptValues(useBusinessRules, includeExamples: false));
        var user = $"Question: {question}\n\nYour colleague's plan: {draft.Plan}\n\nDraft query:\n{draft.Sql}";
        var reply = await _gemini.GenerateJsonAsync(system, user, ResponseSchemas.SqlReview(), ct);

        using var doc = JsonDocument.Parse(reply.Text);
        var root = doc.RootElement;
        var verdict = TextTools.GetText(root, "verdict").ToLowerInvariant() == "revised" ? "revised" : "ok";
        return new SqlReview(
            TextTools.GetTextList(root, "issues"),
            verdict,
            TextTools.StripCodeFence(TextTools.GetText(root, "sql")));
    }

    private Dictionary<string, string> PromptValues(bool useBusinessRules, bool includeExamples) => new()
    {
        ["SCHEMA"] = _prompts.Load(PromptLibrary.SchemaFile),
        ["BUSINESS_RULES"] = useBusinessRules
            ? "Business rules (follow these exactly; they take priority over your own assumptions):\n"
              + _prompts.Load(PromptLibrary.BusinessRulesFile)
            : "",
        ["FEW_SHOT_EXAMPLES"] = includeExamples ? _prompts.Load(PromptLibrary.FewShotExamplesFile) : ""
    };
}
