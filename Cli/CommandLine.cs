using System.Text;
using Microsoft.Data.SqlClient;
using ReportingAssistant.Batch;
using ReportingAssistant.Services;

namespace ReportingAssistant.Cli;

/// <summary>Command-line tools: dotnet run -- ask | batch | doctor | export-schema | list-models | help</summary>
public static class CommandLine
{
    private static readonly string[] Commands = { "ask", "batch", "doctor", "export-schema", "list-models", "help" };

    public static bool IsCommand(string arg) => Commands.Contains(arg, StringComparer.OrdinalIgnoreCase);

    public static async Task<int> RunAsync(IServiceProvider services, string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        using var cancel = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            cancel.Cancel();
        };

        var rest = args.Skip(1).ToArray();
        try
        {
            switch (args[0].ToLowerInvariant())
            {
                case "ask":
                    return await AskCommand.RunAsync(services, rest, cancel.Token);
                case "batch":
                    return await services.GetRequiredService<BatchRunner>().RunAsync(rest, cancel.Token);
                case "doctor":
                    return await DoctorCommand.RunAsync(services, cancel.Token);
                case "export-schema":
                    return await SchemaExporter.RunAsync(services, cancel.Token);
                case "list-models":
                    return await ListModelsAsync(services, cancel.Token);
                default:
                    PrintHelp();
                    return 0;
            }
        }
        catch (OperationCanceledException)
        {
            Console.WriteLine("Cancelled.");
            return 130;
        }
        catch (Exception ex) when (ex is ArgumentException or GeminiException or SqlException or InvalidOperationException or IOException)
        {
            Console.Error.WriteLine(ex.Message);
            return 1;
        }
    }

    private static async Task<int> ListModelsAsync(IServiceProvider services, CancellationToken ct)
    {
        var gemini = services.GetRequiredService<GeminiClient>();
        var models = await gemini.ListModelsAsync(ct);
        Console.WriteLine($"Models your key can call (Gemini:Model is now \"{gemini.Options.Model}\"):");
        foreach (var (name, displayName) in models.OrderBy(m => m.Name, StringComparer.OrdinalIgnoreCase))
        {
            Console.WriteLine($"  {name,-45} {displayName}");
        }
        return 0;
    }

    private static void PrintHelp()
    {
        Console.WriteLine("""
            Commands (run them in the project folder):
              dotnet run                                   Start the chat UI (http://localhost:5080)
              dotnet run -- doctor                         Check the key, prompts, validator and read-only login
              dotnet run -- ask "question" [--rules on|off]  Run one question end to end and print every step
              dotnet run -- batch --rules off              Run 1: all test questions, schema only
              dotnet run -- batch --rules on               Run 2: all test questions, schema + business rules
                  options: --only Q01,Q05   --resume Results\<file>.csv   --tests <csv>
              dotnet run -- export-schema                  Rewrite Prompts\schema.txt from the live database
              dotnet run -- list-models                    List the Gemini models your key can use
            """);
    }
}

/// <summary>Tiny argument helpers for the commands.</summary>
public static class CliArgs
{
    public static string? Get(string[] args, string name)
    {
        for (var i = 0; i < args.Length; i++)
        {
            if (args[i].Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                return i + 1 < args.Length ? args[i + 1] : throw new ArgumentException($"{name} needs a value.");
            }
            if (args[i].StartsWith(name + "=", StringComparison.OrdinalIgnoreCase))
            {
                return args[i][(name.Length + 1)..];
            }
        }
        return null;
    }

    /// <summary>--rules on|off, or --run 1|2. Null when neither is given (then appsettings decides).</summary>
    public static bool? BusinessRules(string[] args)
    {
        var rules = Get(args, "--rules");
        if (rules is not null)
        {
            return rules.ToLowerInvariant() switch
            {
                "on" or "true" or "yes" => true,
                "off" or "false" or "no" => false,
                _ => throw new ArgumentException("--rules must be on or off.")
            };
        }

        var run = Get(args, "--run");
        if (run is not null)
        {
            return run switch
            {
                "1" => false,
                "2" => true,
                _ => throw new ArgumentException("--run must be 1 or 2.")
            };
        }
        return null;
    }

    /// <summary>The words that aren't flags or flag values: the question, for "ask".</summary>
    public static string Words(string[] args)
    {
        var words = new List<string>();
        for (var i = 0; i < args.Length; i++)
        {
            if (args[i].StartsWith("--", StringComparison.Ordinal))
            {
                if (!args[i].Contains('=')) i++; // skip the flag's value too
                continue;
            }
            words.Add(args[i]);
        }
        return string.Join(" ", words).Trim();
    }
}
