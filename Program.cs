using ReportingAssistant.Batch;
using ReportingAssistant.Cli;
using ReportingAssistant.Services;

// "dotnet run" starts the chat UI. "dotnet run -- <command>" runs a command-line tool instead:
// ask, batch, doctor, export-schema, list-models (see README).
var isCommand = args.Length > 0 && CommandLine.IsCommand(args[0]);

var builder = WebApplication.CreateBuilder(new WebApplicationOptions
{
    // Commands parse their own arguments, so they aren't passed to ASP.NET Core's configuration.
    Args = isCommand ? Array.Empty<string>() : args,
    ContentRootPath = FindProjectFolder()
});

// The read-only connection string (and, optionally, the Gemini key) can live in user-secrets, outside this folder.
builder.Configuration.AddUserSecrets(typeof(Program).Assembly, optional: true);

builder.Services.Configure<AssistantOptions>(builder.Configuration.GetSection("Assistant"));
builder.Services.Configure<GeminiOptions>(builder.Configuration.GetSection("Gemini"));
builder.Services.AddHttpClient("gemini", client =>
    client.Timeout = TimeSpan.FromSeconds(builder.Configuration.GetValue("Gemini:TimeoutSeconds", 120)));

builder.Services.AddSingleton<PromptLibrary>();
builder.Services.AddSingleton<GeminiClient>();
builder.Services.AddSingleton<IntentClassifier>();
builder.Services.AddSingleton<SqlGenerator>();
builder.Services.AddSingleton<SqlValidator>();
builder.Services.AddSingleton<CountRewriter>();
builder.Services.AddSingleton<QueryExecutor>();
builder.Services.AddSingleton<QueryLog>();
builder.Services.AddSingleton<AssistantPipeline>();
builder.Services.AddSingleton<BatchRunner>();
builder.Services.AddRazorPages();

if (isCommand)
{
    builder.Logging.SetMinimumLevel(LogLevel.Warning);
}

var app = builder.Build();

if (isCommand)
{
    return await CommandLine.RunAsync(app.Services, args);
}

app.UseStaticFiles();
app.UseRouting();
app.MapRazorPages();
app.Run();
return 0;

// Prompts/, Logs/ and Results/ live in the project folder, so find it even when the app runs from bin/.
static string FindProjectFolder()
{
    var dir = new DirectoryInfo(AppContext.BaseDirectory);
    for (var depth = 0; depth < 6 && dir is not null; depth++, dir = dir.Parent)
    {
        if (File.Exists(Path.Combine(dir.FullName, "ReportingAssistant.csproj")))
        {
            return dir.FullName;
        }
    }
    return Directory.GetCurrentDirectory();
}
