namespace ReportingAssistant.Services;

/// <summary>Settings under "Assistant" in appsettings.json.</summary>
public sealed class AssistantOptions
{
    /// <summary>Run 2 = true (schema + business rules), Run 1 = false (schema only).</summary>
    public bool UseBusinessRules { get; set; } = true;

    /// <summary>Second Gemini call that reviews the draft SQL before it runs.</summary>
    public bool UseSelfCritique { get; set; } = true;

    /// <summary>Row cap: the executor stops reading after this many rows.</summary>
    public int MaxRows { get; set; } = 500;

    public int QueryTimeoutSeconds { get; set; } = 15;

    public string PromptsFolder { get; set; } = "Prompts";
    public string LogsFolder { get; set; } = "Logs";
    public string ResultsFolder { get; set; } = "Results";

    /// <summary>The only tables the validator lets a query read (Business rule 1).</summary>
    public List<string> AllowedTables { get; set; } = new();

    /// <summary>Columns left out of the schema prompt; the read-only login is denied them too.</summary>
    public List<string> HiddenColumns { get; set; } = new();

    public Dictionary<string, string> CountColumns { get; set; } = new();
}

/// <summary>Settings under "Gemini" in appsettings.json.</summary>
public sealed class GeminiOptions
{
    public string Model { get; set; } = "gemini-flash-latest";

    /// <summary>Optional. Usually set with user-secrets or the GEMINI_API_KEY environment variable instead.</summary>
    public string? ApiKey { get; set; }

    /// <summary>Leave unset to use the model's default. Gemini 3 models are tuned for their default temperature.</summary>
    public double? Temperature { get; set; }

    /// <summary>Spacing between calls, to stay under the free tier's requests-per-minute limit.</summary>
    public double MinSecondsBetweenCalls { get; set; } = 4;

    public int MaxRetries { get; set; } = 4;
    public int TimeoutSeconds { get; set; } = 120;
    public string BaseUrl { get; set; } = "https://generativelanguage.googleapis.com/v1beta";
}
