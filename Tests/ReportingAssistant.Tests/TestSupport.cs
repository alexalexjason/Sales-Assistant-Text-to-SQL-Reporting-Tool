using System.Text.Json;
using Microsoft.Extensions.Options;
using ReportingAssistant.Services;

namespace ReportingAssistant.Tests;

internal sealed class FixedOptionsMonitor<T> : IOptionsMonitor<T>
{
    public FixedOptionsMonitor(T value) => CurrentValue = value;

    public T CurrentValue { get; }

    public T Get(string? name) => CurrentValue;

    public IDisposable? OnChange(Action<T, string?> listener) => null;
}

internal static class AppSettings
{
    public static AssistantOptions LoadAssistantOptions()
    {
        var path = Path.Combine(FindProjectFolder(), "appsettings.json");
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        var assistant = doc.RootElement.GetProperty("Assistant");
        return new AssistantOptions
        {
            AllowedTables = assistant.GetProperty("AllowedTables").EnumerateArray().Select(t => t.GetString()!).ToList(),
            HiddenColumns = assistant.GetProperty("HiddenColumns").EnumerateArray().Select(c => c.GetString()!).ToList(),
            CountColumns = assistant.GetProperty("CountColumns").EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetString()!)
        };
    }

    private static string FindProjectFolder()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "ReportingAssistant.csproj")))
            {
                return dir.FullName;
            }
        }
        throw new InvalidOperationException($"Couldn't find ReportingAssistant.csproj above {AppContext.BaseDirectory}");
    }
}
