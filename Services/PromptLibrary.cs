using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;

namespace ReportingAssistant.Services;

/// <summary>
/// Reads the prompt text files in /Prompts. Files are read on every call,
/// so you can edit a prompt and ask again without restarting the app.
/// </summary>
public sealed class PromptLibrary
{
    public const string IntentClassifierFile = "intent_classifier.txt";
    public const string SqlGeneratorFile = "sql_generator.txt";
    public const string SqlCriticFile = "sql_critic.txt";
    public const string SchemaFile = "schema.txt";
    public const string BusinessRulesFile = "business_rules.txt";
    public const string FewShotExamplesFile = "few_shot_examples.txt";

    public static readonly string[] AllFiles =
    {
        IntentClassifierFile, SqlGeneratorFile, SqlCriticFile, SchemaFile, BusinessRulesFile, FewShotExamplesFile
    };

    public PromptLibrary(IOptions<AssistantOptions> options, IWebHostEnvironment env)
    {
        Folder = Path.Combine(env.ContentRootPath, options.Value.PromptsFolder);
    }

    public string Folder { get; }

    public string PathOf(string fileName) => Path.Combine(Folder, fileName);

    public string Load(string fileName)
    {
        var path = PathOf(fileName);
        if (!File.Exists(path))
        {
            throw new FileNotFoundException($"Prompt file not found: {path}");
        }
        return File.ReadAllText(path).Replace("\r\n", "\n").Trim();
    }

    /// <summary>Loads a prompt and fills its {{PLACEHOLDERS}}.</summary>
    public string Render(string fileName, IReadOnlyDictionary<string, string> values)
    {
        var text = Load(fileName);
        foreach (var (key, value) in values)
        {
            text = text.Replace("{{" + key + "}}", value);
        }
        // An empty section (business rules off) would leave a gap of blank lines.
        return Regex.Replace(text, "\n{3,}", "\n\n").Trim();
    }
}
