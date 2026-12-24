using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Options;
using ReportingAssistant.Services;

namespace ReportingAssistant.Pages;

public class IndexModel : PageModel
{
    private const int MaxQuestionLength = 1000;
    private const int MaxNoteLength = 2000;

    private readonly AssistantPipeline _pipeline;
    private readonly QueryLog _queryLog;
    private readonly IOptionsMonitor<AssistantOptions> _options;
    private readonly IOptionsMonitor<GeminiOptions> _gemini;

    public IndexModel(
        AssistantPipeline pipeline,
        QueryLog queryLog,
        IOptionsMonitor<AssistantOptions> options,
        IOptionsMonitor<GeminiOptions> gemini)
    {
        _pipeline = pipeline;
        _queryLog = queryLog;
        _options = options;
        _gemini = gemini;
    }

    public bool BusinessRulesOn => _options.CurrentValue.UseBusinessRules;
    public string ModelName => _gemini.CurrentValue.Model;

    public void OnGet()
    {
    }

    /// <summary>POST ?handler=Ask with {"question": "..."}: runs the full pipeline and returns the answer as JSON.</summary>
    public async Task<IActionResult> OnPostAskAsync([FromBody] AskRequest? request, CancellationToken cancellationToken)
    {
        var question = request?.Question?.Trim() ?? "";
        if (question.Length == 0)
        {
            return BadRequest(new { error = "Type a question first." });
        }
        if (question.Length > MaxQuestionLength)
        {
            return BadRequest(new { error = $"Please keep questions under {MaxQuestionLength:N0} characters." });
        }

        var response = await _pipeline.AskAsync(question, _options.CurrentValue.UseBusinessRules, "ui", cancellationToken);
        return new JsonResult(response);
    }

    /// <summary>POST ?handler=Flag with {"responseId": "...", "note": "..."}: records the answer in Logs/analyst_flags.csv.</summary>
    public IActionResult OnPostFlag([FromBody] FlagRequest? request)
    {
        if (request?.ResponseId is not { Length: > 0 } id || !_queryLog.TryGetResponse(id, out var response))
        {
            return NotFound(new { error = "That answer is no longer in memory (the app may have restarted). Ask the question again, then flag it." });
        }

        var note = request.Note?.Trim();
        if (note is { Length: > MaxNoteLength })
        {
            note = note[..MaxNoteLength];
        }
        _queryLog.AppendFlag(response, note);
        return new JsonResult(new { ok = true });
    }
}

public sealed class AskRequest
{
    public string? Question { get; set; }
}

public sealed class FlagRequest
{
    public string? ResponseId { get; set; }
    public string? Note { get; set; }
}
