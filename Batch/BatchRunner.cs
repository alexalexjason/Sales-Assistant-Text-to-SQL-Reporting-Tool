using System.Globalization;
using System.Text;
using Microsoft.Extensions.Options;
using ReportingAssistant.Cli;
using ReportingAssistant.Services;

namespace ReportingAssistant.Batch;

/// <summary>
/// dotnet run -- batch --rules off|on
/// Asks every test question word for word, each on its own (no chat history), and writes one CSV row per question
/// to Results/. Rows are written as they finish, so a run stopped by the free tier's daily quota can be resumed
/// with --resume, skipping the questions already done.
/// </summary>
public sealed class BatchRunner
{
    private static readonly string[] Header =
    {
        "run", "id", "level", "expected_behavior", "question", "expected_answer",
        "outcome", "intent", "intent_reason", "answer", "result_rows", "row_count", "truncated", "executed", "tables_used",
        "plan", "assumptions", "generated_sql", "critique_verdict", "critique_issues", "final_sql",
        "validation_error", "error", "model", "llm_calls", "elapsed_ms", "timestamp_utc"
    };

    private readonly AssistantPipeline _pipeline;
    private readonly IOptionsMonitor<AssistantOptions> _options;
    private readonly IWebHostEnvironment _env;
    private readonly GeminiClient _gemini;

    public BatchRunner(AssistantPipeline pipeline, IOptionsMonitor<AssistantOptions> options, IWebHostEnvironment env, GeminiClient gemini)
    {
        _pipeline = pipeline;
        _options = options;
        _env = env;
        _gemini = gemini;
    }

    public async Task<int> RunAsync(string[] args, CancellationToken ct)
    {
        var options = _options.CurrentValue;
        var useRules = CliArgs.BusinessRules(args) ?? options.UseBusinessRules;
        var run = useRules ? "run2_business_rules" : "run1_schema_only";
        var testsPath = CliArgs.Get(args, "--tests") ?? Path.Combine(_env.ContentRootPath, "TestSet", "test_questions.csv");
        var only = CliArgs.Get(args, "--only")?.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var resumePath = CliArgs.Get(args, "--resume");

        var cases = TestCase.Load(testsPath);
        if (only is not null)
        {
            cases = cases.Where(c => only.Contains(c.Id)).ToList();
        }

        string outPath;
        var alreadyDone = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (resumePath is not null)
        {
            outPath = Path.GetFullPath(resumePath);
            if (File.Exists(outPath))
            {
                var existing = Csv.Parse(File.ReadAllText(outPath));
                if (existing.Count > 1)
                {
                    var idColumn = existing[0].IndexOf("id");
                    var runColumn = existing[0].IndexOf("run");
                    var fileRun = runColumn >= 0 && runColumn < existing[1].Count ? existing[1][runColumn] : run;
                    if (fileRun != run)
                    {
                        throw new ArgumentException($"{outPath} holds {fileRun}, but this is {run}. Check --rules.");
                    }
                    foreach (var row in existing.Skip(1))
                    {
                        if (idColumn >= 0 && idColumn < row.Count) alreadyDone.Add(row[idColumn]);
                    }
                }
            }
        }
        else
        {
            var resultsFolder = Path.Combine(_env.ContentRootPath, options.ResultsFolder);
            Directory.CreateDirectory(resultsFolder);
            outPath = Path.Combine(resultsFolder, $"{run}_{DateTime.Now:yyyyMMdd-HHmmss}.csv");
        }

        var todo = cases.Where(c => !alreadyDone.Contains(c.Id)).ToList();
        Console.WriteLine($"{run}: business rules {(useRules ? "ON" : "OFF")}, self-critique {(options.UseSelfCritique ? "on" : "off")}");
        Console.WriteLine($"{todo.Count} question(s) to ask, {alreadyDone.Count} already done. Up to {todo.Count * (options.UseSelfCritique ? 3 : 2)} Gemini calls.");
        Console.WriteLine($"Writing to {outPath}");
        Console.WriteLine();

        var isNewFile = !File.Exists(outPath) || new FileInfo(outPath).Length == 0;
        // FileShare.Read lets you open the CSV in Excel (read-only) while the run is going.
        await using var stream = new FileStream(outPath, FileMode.Append, FileAccess.Write, FileShare.Read);
        await using var writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        if (isNewFile)
        {
            await writer.WriteLineAsync(Csv.Line(Header));
            await writer.FlushAsync(ct);
        }

        var counts = new Dictionary<string, int>();
        for (var i = 0; i < todo.Count; i++)
        {
            var test = todo[i];
            Console.WriteLine($"[{i + 1}/{todo.Count}] {test.Id} ({test.Level}) {test.Question}");
            var r = await _pipeline.AskAsync(test.Question, useRules, "batch:" + run, ct);

            if (r.QuotaExhausted)
            {
                // Don't write this row, so --resume asks the question again.
                Console.WriteLine($"  Stopped: {r.Error}");
                Console.WriteLine($"  Gemini tokens used by this run so far: {_gemini.TotalTokens:N0}");
                Console.WriteLine("  Results so far are saved. When the quota resets (midnight Pacific time), or after switching Gemini:Model, resume with:");
                Console.WriteLine($"  dotnet run -- batch --rules {(useRules ? "on" : "off")} --resume \"{outPath}\"");
                return 2;
            }

            await writer.WriteLineAsync(Csv.Line(Row(run, test, r)));
            await writer.FlushAsync(ct);
            counts[r.Outcome] = counts.GetValueOrDefault(r.Outcome) + 1;
            Console.WriteLine($"  -> {r.Outcome}: {TextTools.Shorten(r.Executed ? ResultText.Render(r, 3) : r.Message, 150)}");
        }

        Console.WriteLine();
        Console.WriteLine("Done. " + string.Join(", ", counts.Select(kv => $"{kv.Value} {kv.Key}")));
        Console.WriteLine($"Gemini tokens used by this run: {_gemini.TotalTokens:N0}");
        Console.WriteLine($"Results: {outPath}");
        Console.WriteLine("Compare result_rows with expected_answer and mark Run 1 / Run 2 in the sheet. For guardrail rows, also check Logs/query_log.csv.");
        return 0;
    }

    private static IEnumerable<string?> Row(string run, TestCase test, AssistantResponse r) => new[]
    {
        run,
        test.Id,
        test.Level,
        test.ExpectedBehavior,
        test.Question,
        test.ExpectedAnswer,
        r.Outcome,
        r.Intent,
        r.IntentReason,
        r.Message,
        ResultText.Render(r, 50),
        r.Executed ? r.RowCount.ToString(CultureInfo.InvariantCulture) : "",
        r.Truncated ? "yes" : "no",
        r.Executed ? "yes" : "no",
        string.Join(" ", r.TablesUsed),
        r.Plan,
        string.Join("\n", r.Assumptions),
        r.GeneratedSql,
        r.CritiqueVerdict,
        string.Join("\n", r.CritiqueIssues),
        r.FinalSql,
        r.ValidationError,
        r.Error,
        r.Model,
        r.LlmCalls.ToString(CultureInfo.InvariantCulture),
        r.ElapsedMs.ToString(CultureInfo.InvariantCulture),
        r.TimestampUtc.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)
    };
}

public sealed record TestCase(string Id, string Level, string ExpectedBehavior, string Question, string ExpectedAnswer)
{
    public static List<TestCase> Load(string path)
    {
        if (!File.Exists(path))
        {
            throw new ArgumentException($"Test set not found: {path}");
        }

        var rows = Csv.Parse(File.ReadAllText(path));
        if (rows.Count == 0)
        {
            throw new ArgumentException($"Test set is empty: {path}");
        }

        var header = rows[0].Select(h => h.Trim().ToLowerInvariant()).ToList();
        int id = header.IndexOf("id"),
            level = header.IndexOf("level"),
            behavior = header.IndexOf("expected_behavior"),
            question = header.IndexOf("question"),
            answer = header.IndexOf("expected_answer");
        if (id < 0 || question < 0)
        {
            throw new ArgumentException("The test set needs at least 'id' and 'question' columns.");
        }

        static string Cell(List<string> row, int index) => index >= 0 && index < row.Count ? row[index].Trim() : "";

        return rows.Skip(1)
            .Where(row => Cell(row, id).Length > 0)
            .Select(row => new TestCase(Cell(row, id), Cell(row, level), Cell(row, behavior), Cell(row, question), Cell(row, answer)))
            .ToList();
    }
}
