using Microsoft.Extensions.Options;
using ReportingAssistant.Services;

namespace ReportingAssistant.Cli;

/// <summary>dotnet run -- ask "question": one question end to end, printing every step.</summary>
public static class AskCommand
{
    public static async Task<int> RunAsync(IServiceProvider services, string[] args, CancellationToken ct)
    {
        var question = CliArgs.Words(args);
        if (question.Length == 0)
        {
            Console.WriteLine("Usage: dotnet run -- ask \"How many orders did we take in 2024?\" [--rules on|off]");
            return 1;
        }

        var options = services.GetRequiredService<IOptionsMonitor<AssistantOptions>>().CurrentValue;
        var useRules = CliArgs.BusinessRules(args) ?? options.UseBusinessRules;
        var pipeline = services.GetRequiredService<AssistantPipeline>();
        var queryLog = services.GetRequiredService<QueryLog>();

        Console.WriteLine($"Question:       {question}");
        Console.WriteLine($"Business rules: {(useRules ? "on (Run 2)" : "off (Run 1)")}");
        Console.WriteLine($"Self-critique:  {(options.UseSelfCritique ? "on" : "off")}");
        Console.WriteLine("Working (3 Gemini calls, a few seconds apart)...");
        Console.WriteLine();

        var r = await pipeline.AskAsync(question, useRules, "cli", ct);
        Print(r);
        Console.WriteLine();
        Console.WriteLine($"Logged to {queryLog.QueryLogPath}");
        return r.Outcome == Outcomes.Error ? 2 : 0;
    }

    private static void Print(AssistantResponse r)
    {
        Section("T2 intent", $"{r.Intent ?? "(none)"}  {r.IntentReason}");
        if (r.Plan is not null)
        {
            Section("T3 plan", r.Plan);
            Section("Assumptions", r.Assumptions.Count == 0 ? "none" : string.Join("\n", r.Assumptions.Select(a => "- " + a)));
        }
        if (!string.IsNullOrWhiteSpace(r.GeneratedSql))
        {
            Section("Draft SQL", r.GeneratedSql);
        }
        if (r.CritiqueVerdict is not null)
        {
            var issues = r.CritiqueIssues.Count == 0 ? "no issues" : string.Join("\n", r.CritiqueIssues.Select(i => "- " + i));
            Section("Self-critique", $"{r.CritiqueVerdict}: {issues}");
        }
        if (r.FinalSql is not null && r.FinalSql != r.GeneratedSql)
        {
            Section("Final SQL", r.FinalSql);
        }
        if (r.FinalSql is not null)
        {
            Section("Validator", r.ValidationPassed ? $"passed (tables: {string.Join(", ", r.TablesUsed)})" : $"BLOCKED: {r.ValidationError}");
        }
        Section("Executed", r.Executed ? $"yes, {r.RowCount} row(s){(r.Truncated ? " (row cap reached)" : "")}" : "no");
        if (r.Executed && r.Columns.Count > 0)
        {
            Section("Result", ResultText.Render(r, 30));
        }
        Section("Answer", $"[{r.Outcome}] {r.Message}");
        if (r.Error is not null && !r.Message.Contains(r.Error, StringComparison.Ordinal))
        {
            Section("Error", r.Error);
        }
        Section("Cost", $"{r.LlmCalls} Gemini call(s), {r.ElapsedMs / 1000.0:0.0} s, model {r.Model}");
    }

    private static void Section(string title, string body)
    {
        var lines = body.Replace("\r\n", "\n").Split('\n');
        Console.WriteLine($"{title + ":",-16}{lines[0]}");
        foreach (var line in lines.Skip(1))
        {
            Console.WriteLine(new string(' ', 16) + line);
        }
    }
}
