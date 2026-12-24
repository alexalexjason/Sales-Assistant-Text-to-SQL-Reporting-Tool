using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Options;

namespace ReportingAssistant.Services;

public sealed record GeminiReply(string Text, string ModelVersion, int TotalTokens);

public class GeminiException : Exception
{
    public GeminiException(string message) : base(message) { }
}

/// <summary>The free tier's quota is used up; retrying right away won't help.</summary>
public sealed class GeminiQuotaExceededException : GeminiException
{
    public GeminiQuotaExceededException(string message) : base(message) { }
}

/// <summary>
/// Small client for the Gemini API's generateContent endpoint (plain REST, no SDK).
/// It spaces calls out to stay under the free tier's requests-per-minute limit and retries
/// rate-limit and overload errors, waiting as long as Gemini asks.
/// </summary>
public sealed class GeminiClient
{
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly IOptionsMonitor<GeminiOptions> _options;
    private readonly ILogger<GeminiClient> _logger;
    private readonly SemaphoreSlim _turnstile = new(1, 1);
    private DateTime _lastCallUtc = DateTime.MinValue;
    private long _totalTokens;

    public GeminiClient(IHttpClientFactory httpClientFactory, IOptionsMonitor<GeminiOptions> options, ILogger<GeminiClient> logger)
    {
        _httpClientFactory = httpClientFactory;
        _options = options;
        _logger = logger;
    }

    public GeminiOptions Options => _options.CurrentValue;

    /// <summary>Total tokens Gemini reported (usageMetadata.totalTokenCount) for every answered call since this process started.</summary>
    public long TotalTokens => Interlocked.Read(ref _totalTokens);

    /// <summary>
    /// Looks for the key in configuration (appsettings or user-secrets), then the process environment,
    /// then the Windows user environment. The last one means a key set with
    /// [Environment]::SetEnvironmentVariable(..., "User") works without restarting anything.
    /// </summary>
    public string? FindApiKey(out string source)
    {
        var key = Options.ApiKey;
        if (!string.IsNullOrWhiteSpace(key))
        {
            source = "configuration (Gemini:ApiKey)";
            return key.Trim();
        }

        key = Environment.GetEnvironmentVariable("GEMINI_API_KEY");
        if (!string.IsNullOrWhiteSpace(key))
        {
            source = "the GEMINI_API_KEY environment variable";
            return key.Trim();
        }

        if (OperatingSystem.IsWindows())
        {
            key = Environment.GetEnvironmentVariable("GEMINI_API_KEY", EnvironmentVariableTarget.User);
            if (!string.IsNullOrWhiteSpace(key))
            {
                source = "the GEMINI_API_KEY Windows user environment variable";
                return key.Trim();
            }
        }

        source = "nowhere";
        return null;
    }

    /// <summary>Sends one request and returns the model's JSON text, shaped by <paramref name="responseSchema"/>.</summary>
    public async Task<GeminiReply> GenerateJsonAsync(string systemInstruction, string userText, JsonObject responseSchema, CancellationToken ct)
    {
        var options = Options;
        var apiKey = FindApiKey(out _)
            ?? throw new GeminiException("No Gemini API key found. Set the GEMINI_API_KEY environment variable (see README).");

        var generationConfig = new JsonObject
        {
            ["responseMimeType"] = "application/json",
            ["responseSchema"] = responseSchema
        };
        if (options.Temperature is double temperature)
        {
            generationConfig["temperature"] = temperature;
        }

        var payload = new JsonObject
        {
            ["systemInstruction"] = new JsonObject
            {
                ["parts"] = new JsonArray(new JsonObject { ["text"] = systemInstruction })
            },
            ["contents"] = new JsonArray(new JsonObject
            {
                ["role"] = "user",
                ["parts"] = new JsonArray(new JsonObject { ["text"] = userText })
            }),
            ["generationConfig"] = generationConfig
        }.ToJsonString();

        var model = ModelId(options.Model);
        var url = $"{options.BaseUrl.TrimEnd('/')}/models/{model}:generateContent";
        var client = _httpClientFactory.CreateClient("gemini");

        for (var attempt = 0; ; attempt++)
        {
            await WaitForTurnAsync(options.MinSecondsBetweenCalls, ct);

            using var request = new HttpRequestMessage(HttpMethod.Post, url)
            {
                Content = new StringContent(payload, Encoding.UTF8, "application/json")
            };
            request.Headers.Add("x-goog-api-key", apiKey);

            HttpResponseMessage response;
            try
            {
                response = await client.SendAsync(request, ct);
            }
            catch (Exception ex) when (ex is HttpRequestException || (ex is TaskCanceledException && !ct.IsCancellationRequested))
            {
                var what = ex is TaskCanceledException
                    ? $"no answer within {client.Timeout.TotalSeconds:0} seconds"
                    : ex.Message;
                if (attempt >= options.MaxRetries)
                {
                    throw new GeminiException($"Couldn't reach Gemini: {what}.");
                }
                await PauseAsync(Backoff(attempt), what, ct);
                continue;
            }

            using (response)
            {
                var body = await response.Content.ReadAsStringAsync(ct);
                if (response.IsSuccessStatusCode)
                {
                    var reply = ParseReply(body, model);
                    Interlocked.Add(ref _totalTokens, reply.TotalTokens);
                    return reply;
                }

                var status = (int)response.StatusCode;
                var error = ParseError(body);
                if (status == 429 && error.PerDay)
                {
                    throw new GeminiQuotaExceededException($"Gemini's daily free-tier quota for {model} is used up. {error.Message}");
                }

                var retryable = status is 429 or 500 or 502 or 503 or 504;
                if (!retryable)
                {
                    throw new GeminiException($"Gemini returned {status}: {error.Message}");
                }
                if (attempt >= options.MaxRetries)
                {
                    if (status == 429)
                    {
                        throw new GeminiQuotaExceededException($"Gemini kept rate-limiting requests to {model}. {error.Message}");
                    }
                    throw new GeminiException($"Gemini returned {status} on {attempt + 1} tries: {error.Message}");
                }
                await PauseAsync(error.RetryDelay ?? Backoff(attempt), $"Gemini returned {status}", ct);
            }
        }
    }

    /// <summary>Models this key can call with generateContent, for choosing Gemini:Model.</summary>
    public async Task<List<(string Name, string DisplayName)>> ListModelsAsync(CancellationToken ct)
    {
        var apiKey = FindApiKey(out _)
            ?? throw new GeminiException("No Gemini API key found. Set the GEMINI_API_KEY environment variable (see README).");
        var client = _httpClientFactory.CreateClient("gemini");
        var models = new List<(string, string)>();
        string? pageToken = null;
        do
        {
            var url = $"{Options.BaseUrl.TrimEnd('/')}/models?pageSize=200"
                      + (pageToken is null ? "" : "&pageToken=" + Uri.EscapeDataString(pageToken));
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.Add("x-goog-api-key", apiKey);
            using var response = await client.SendAsync(request, ct);
            var body = await response.Content.ReadAsStringAsync(ct);
            if (!response.IsSuccessStatusCode)
            {
                throw new GeminiException($"Listing models failed ({(int)response.StatusCode}): {ParseError(body).Message}");
            }

            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("models", out var list) && list.ValueKind == JsonValueKind.Array)
            {
                foreach (var m in list.EnumerateArray())
                {
                    var methods = m.TryGetProperty("supportedGenerationMethods", out var sg) && sg.ValueKind == JsonValueKind.Array
                        ? sg.EnumerateArray().Select(x => x.GetString()).ToList()
                        : new List<string?>();
                    if (!methods.Contains("generateContent")) continue;
                    var name = ModelId(m.GetProperty("name").GetString() ?? "");
                    var display = m.TryGetProperty("displayName", out var dn) ? dn.GetString() ?? "" : "";
                    models.Add((name, display));
                }
            }
            pageToken = doc.RootElement.TryGetProperty("nextPageToken", out var next) ? next.GetString() : null;
        }
        while (!string.IsNullOrEmpty(pageToken));

        return models;
    }

    private static string ModelId(string model) =>
        model.StartsWith("models/", StringComparison.Ordinal) ? model["models/".Length..] : model;

    private async Task WaitForTurnAsync(double minSecondsBetweenCalls, CancellationToken ct)
    {
        await _turnstile.WaitAsync(ct);
        try
        {
            var wait = _lastCallUtc.AddSeconds(minSecondsBetweenCalls) - DateTime.UtcNow;
            if (wait > TimeSpan.Zero)
            {
                await Task.Delay(wait, ct);
            }
            _lastCallUtc = DateTime.UtcNow;
        }
        finally
        {
            _turnstile.Release();
        }
    }

    private async Task PauseAsync(TimeSpan delay, string reason, CancellationToken ct)
    {
        _logger.LogWarning("Gemini: {Reason}; trying again in {Seconds:0} seconds.", reason, delay.TotalSeconds);
        await Task.Delay(delay, ct);
    }

    private static TimeSpan Backoff(int attempt) =>
        TimeSpan.FromSeconds(Math.Min(60, 5 * Math.Pow(2, attempt)) + Random.Shared.NextDouble() * 2);

    private static GeminiReply ParseReply(string body, string model)
    {
        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;

        var modelVersion = root.TryGetProperty("modelVersion", out var mv) && mv.ValueKind == JsonValueKind.String
            ? mv.GetString() ?? model
            : model;
        var tokens = root.TryGetProperty("usageMetadata", out var usage)
                     && usage.TryGetProperty("totalTokenCount", out var total)
                     && total.TryGetInt32(out var count)
            ? count
            : 0;

        if (!root.TryGetProperty("candidates", out var candidates)
            || candidates.ValueKind != JsonValueKind.Array
            || candidates.GetArrayLength() == 0)
        {
            var reason = root.TryGetProperty("promptFeedback", out var feedback) && feedback.TryGetProperty("blockReason", out var block)
                ? block.GetString()
                : "none given";
            throw new GeminiException($"Gemini returned no answer (block reason: {reason}).");
        }

        var candidate = candidates[0];
        var finishReason = candidate.TryGetProperty("finishReason", out var fr) ? fr.GetString() : null;
        var text = new StringBuilder();
        if (candidate.TryGetProperty("content", out var content)
            && content.TryGetProperty("parts", out var parts)
            && parts.ValueKind == JsonValueKind.Array)
        {
            foreach (var part in parts.EnumerateArray())
            {
                // Skip the model's thinking, if it was returned; keep only the answer.
                if (part.TryGetProperty("thought", out var thought) && thought.ValueKind == JsonValueKind.True) continue;
                if (part.TryGetProperty("text", out var t) && t.ValueKind == JsonValueKind.String) text.Append(t.GetString());
            }
        }

        if (finishReason == "MAX_TOKENS")
        {
            throw new GeminiException("Gemini's answer was cut off before it finished (MAX_TOKENS).");
        }
        if (text.Length == 0)
        {
            throw new GeminiException($"Gemini returned an empty answer (finish reason: {finishReason ?? "none given"}).");
        }

        return new GeminiReply(TextTools.StripCodeFence(text.ToString()), modelVersion, tokens);
    }

    private static (string Message, TimeSpan? RetryDelay, bool PerDay) ParseError(string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (!doc.RootElement.TryGetProperty("error", out var error))
            {
                return (TextTools.Shorten(body, 300), null, false);
            }

            var message = error.TryGetProperty("message", out var m) ? m.GetString() ?? "" : "";
            TimeSpan? retryDelay = null;
            var perDay = false;
            if (error.TryGetProperty("details", out var details) && details.ValueKind == JsonValueKind.Array)
            {
                foreach (var detail in details.EnumerateArray())
                {
                    if (detail.TryGetProperty("retryDelay", out var rd) && rd.ValueKind == JsonValueKind.String
                        && double.TryParse((rd.GetString() ?? "").TrimEnd('s'), NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds))
                    {
                        retryDelay = TimeSpan.FromSeconds(seconds + 1);
                    }

                    if (detail.TryGetProperty("violations", out var violations) && violations.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var violation in violations.EnumerateArray())
                        {
                            if (violation.TryGetProperty("quotaId", out var quotaId)
                                && (quotaId.GetString() ?? "").Contains("PerDay", StringComparison.OrdinalIgnoreCase))
                            {
                                perDay = true;
                            }
                        }
                    }
                }
            }
            return (message, retryDelay, perDay);
        }
        catch (JsonException)
        {
            return (TextTools.Shorten(body, 300), null, false);
        }
    }
}
