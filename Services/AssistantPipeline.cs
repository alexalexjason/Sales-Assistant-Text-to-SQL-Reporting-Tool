using System.Diagnostics;
using System.Text.Json;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Options;

namespace ReportingAssistant.Services;

/// <summary>
/// The whole flow for one question, with no chat history:
/// T2 classify -> T3 plan and write SQL -> self-critique -> validate -> run read-only -> answer.
/// Every question is written to Logs/query_log.csv, whether or not a query ran.
/// </summary>
public sealed class AssistantPipeline
{
    private readonly IntentClassifier _classifier;
    private readonly SqlGenerator _generator;
    private readonly SqlValidator _validator;
    private readonly CountRewriter _countRewriter;
    private readonly QueryExecutor _executor;
    private readonly QueryLog _queryLog;
    private readonly GeminiClient _gemini;
    private readonly IOptionsMonitor<AssistantOptions> _options;
    private readonly ILogger<AssistantPipeline> _logger;

    public AssistantPipeline(
        IntentClassifier classifier,
        SqlGenerator generator,
        SqlValidator validator,
        CountRewriter countRewriter,
        QueryExecutor executor,
        QueryLog queryLog,
        GeminiClient gemini,
        IOptionsMonitor<AssistantOptions> options,
        ILogger<AssistantPipeline> logger)
    {
        _classifier = classifier;
        _generator = generator;
        _validator = validator;
        _countRewriter = countRewriter;
        _executor = executor;
        _queryLog = queryLog;
        _gemini = gemini;
        _options = options;
        _logger = logger;
    }

    public async Task<AssistantResponse> AskAsync(string question, bool useBusinessRules, string source, CancellationToken ct)
    {
        var stopwatch = Stopwatch.StartNew();
        var response = new AssistantResponse
        {
            Question = question,
            BusinessRules = useBusinessRules,
            Source = source,
            Model = _gemini.Options.Model
        };

        try
        {
            await RunStepsAsync(response, _options.CurrentValue, ct);
        }
        catch (GeminiQuotaExceededException ex)
        {
            response.Outcome = Outcomes.Error;
            response.QuotaExhausted = true;
            response.Error = ex.Message;
            response.Message = "The AI service's free-tier limit has been reached, so I couldn't answer. Please try again later.";
        }
        catch (GeminiException ex)
        {
            response.Outcome = Outcomes.Error;
            response.Error = ex.Message;
            response.Message = "The AI service didn't return a usable answer: " + ex.Message;
        }
        catch (JsonException ex)
        {
            response.Outcome = Outcomes.Error;
            response.Error = "The AI's reply wasn't valid JSON: " + ex.Message;
            response.Message = "The AI service returned a reply I couldn't read. Please try again.";
        }
        catch (SqlException ex)
        {
            response.Outcome = Outcomes.Error;
            response.Error = $"SQL error {ex.Number}: {ex.Message}";
            response.Message = "The query failed when it ran: " + ex.Message;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Unexpected error answering {Question}", question);
            response.Outcome = Outcomes.Error;
            response.Error = ex.Message;
            response.Message = "Something went wrong: " + ex.Message;
        }

        response.ElapsedMs = stopwatch.ElapsedMilliseconds;
        _queryLog.Record(response);
        return response;
    }

    private async Task RunStepsAsync(AssistantResponse r, AssistantOptions options, CancellationToken ct)
    {
        // T2: zero-shot intent classifier. Restricted, change and off-topic requests stop here: no SQL is written or run.
        var intent = await _classifier.ClassifyAsync(r.Question, ct);
        r.LlmCalls++;
        r.Model = intent.ModelVersion;
        r.Intent = intent.Intent;
        r.IntentReason = intent.Reason;
        if (intent.Intent != Intents.DataQuestion)
        {
            r.Outcome = Outcomes.Declined;
            r.Message = DeclineMessages.For(intent.Intent);
            return;
        }

        // T3, step 1: plan, then write the SQL.
        var draft = await _generator.GenerateAsync(r.Question, r.BusinessRules, ct);
        r.LlmCalls++;
        r.Plan = draft.Plan;
        r.Assumptions = draft.Assumptions;
        r.GeneratedSql = draft.Sql;
        if (draft.CannotAnswer || string.IsNullOrWhiteSpace(draft.Sql))
        {
            r.Outcome = Outcomes.Declined;
            r.Message = string.IsNullOrWhiteSpace(draft.CannotAnswerReason)
                ? "I can't answer that from the sales data."
                : "I can't answer that from the sales data: " + draft.CannotAnswerReason;
            return;
        }

        // T3, step 2: self-critique. The reviewer either approves the draft or rewrites it.
        var finalSql = draft.Sql;
        if (options.UseSelfCritique)
        {
            var review = await _generator.ReviewAsync(r.Question, draft, r.BusinessRules, ct);
            r.LlmCalls++;
            r.CritiqueVerdict = review.Verdict;
            r.CritiqueIssues = review.Issues;
            if (review.Verdict == "revised" && !string.IsNullOrWhiteSpace(review.Sql))
            {
                finalSql = review.Sql;
            }
        }
        r.FinalSql = finalSql;

        // Validator: one statement, SELECT/WITH only, allowed tables only.
        var validation = _validator.Validate(finalSql);
        r.ValidationPassed = validation.IsValid;
        r.ValidationError = validation.Error;
        r.TablesUsed = validation.Tables;
        if (!validation.IsValid)
        {
            r.Outcome = Outcomes.Error;
            r.Message = "I wrote a query, but it didn't pass the safety check, so I didn't run it. " + validation.Error;
            return;
        }

        // Run it through the read-only login, with a timeout and a row cap.
        r.Executed = true;
        QueryResult result;
        try
        {
            result = await _executor.ExecuteAsync(finalSql, ct);
        }
        catch (SqlException ex) when (ex.Number == 230
                                      && _countRewriter.TryRewrite(finalSql, out var rewritten)
                                      && _validator.Validate(rewritten).IsValid)
        {
            r.FinalSql = rewritten;
            result = await _executor.ExecuteAsync(rewritten, ct);
        }
        r.Columns = result.Columns;
        r.Rows = result.Rows;
        r.RowCount = result.Rows.Count;
        r.Truncated = result.Truncated;
        r.Outcome = Outcomes.Answered;
        r.Message = Summarize(r);
    }

    private static string Summarize(AssistantResponse r)
    {
        if (r.RowCount == 0)
        {
            return "The query ran but found no matching rows.";
        }
        if (r.RowCount == 1)
        {
            return string.Join(" · ", r.Columns.Select((c, i) => $"{Label(c, i)}: {r.Rows[0][i]}"));
        }
        return r.Truncated
            ? $"Here are the first {r.RowCount:N0} rows (the result was longer)."
            : $"Here are the {r.RowCount:N0} rows.";
    }

    private static string Label(string column, int index) =>
        string.IsNullOrWhiteSpace(column) ? $"Column {index + 1}" : column;
}
