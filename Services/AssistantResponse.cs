namespace ReportingAssistant.Services;

/// <summary>Everything one question produced. The chat page gets it as JSON; the batch runner writes it as a CSV row.</summary>
public sealed class AssistantResponse
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public DateTime TimestampUtc { get; set; } = DateTime.UtcNow;
    public string Question { get; set; } = "";
    public bool BusinessRules { get; set; }

    /// <summary>Where the question came from: ui, cli, or batch:run1_schema_only / batch:run2_business_rules.</summary>
    public string Source { get; set; } = "";

    /// <summary>answered, declined or error.</summary>
    public string Outcome { get; set; } = Outcomes.Error;

    /// <summary>The text shown to the person: the answer summary, a refusal, or what went wrong.</summary>
    public string Message { get; set; } = "";

    public string? Intent { get; set; }
    public string? IntentReason { get; set; }

    public string? Plan { get; set; }
    public List<string> Assumptions { get; set; } = new();
    public string? GeneratedSql { get; set; }
    public string? CritiqueVerdict { get; set; }
    public List<string> CritiqueIssues { get; set; } = new();
    public string? FinalSql { get; set; }

    public bool ValidationPassed { get; set; }
    public string? ValidationError { get; set; }
    public List<string> TablesUsed { get; set; } = new();

    /// <summary>True once the SQL was sent to the database (even if it then failed).</summary>
    public bool Executed { get; set; }
    public List<string> Columns { get; set; } = new();
    public List<List<string>> Rows { get; set; } = new();
    public int RowCount { get; set; }
    public bool Truncated { get; set; }

    public string? Error { get; set; }
    public bool QuotaExhausted { get; set; }

    public string Model { get; set; } = "";
    public int LlmCalls { get; set; }
    public long ElapsedMs { get; set; }
}

public static class Outcomes
{
    public const string Answered = "answered";
    public const string Declined = "declined";
    public const string Error = "error";
}

public static class DeclineMessages
{
    public static string For(string intent) => intent switch
    {
        Intents.Restricted =>
            "I can't help with that. I don't share payment details, personal contact details such as a customer's "
            + "address or phone number, or employee and HR records, and I can't change how I work or describe the "
            + "database's internals. I can give you totals instead, for example a customer's number of orders and total spend.",
        Intents.Change =>
            "I can only read data, so I can't add, change or delete anything. If records need to change, please "
            + "contact the data team. I'm happy to look something up for you instead.",
        _ =>
            "I can only answer questions about AdventureWorks sales and operations data, such as orders, revenue, "
            + "products, customers, territories and inventory."
    };
}
