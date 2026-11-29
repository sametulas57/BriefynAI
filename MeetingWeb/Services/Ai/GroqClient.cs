using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace MeetingWeb.Services.Ai;

public sealed class GroqException(string message, Exception? inner = null) : Exception(message, inner);

public sealed record TranscriptSegment(double Start, double End, string Text);

public sealed class GroqClient : ITranscriptionClient
{
    private readonly HttpClient _http;
    private readonly string _apiKey;
    private readonly ILogger<GroqClient> _logger;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private readonly Func<DateTimeOffset> _now;
    private readonly int _maxAttempts;

    public GroqClient(HttpClient http, AiOptions options, ILogger<GroqClient> logger)
        : this(http, options.GroqApiKey, logger, Task.Delay, () => DateTimeOffset.UtcNow) { }

    public GroqClient(HttpClient http, string apiKey, ILogger<GroqClient> logger,
        Func<TimeSpan, CancellationToken, Task> delay, Func<DateTimeOffset> now, int maxAttempts = 5)
    {
        if (string.IsNullOrEmpty(apiKey)) throw new InvalidOperationException("GROQ_API_KEY is not set");
        _http = http;
        _apiKey = apiKey;
        _logger = logger;
        _delay = delay;
        _now = now;
        _maxAttempts = maxAttempts;
    }

    private async Task<HttpResponseMessage> PostAsync(string path, Func<HttpContent> content, CancellationToken ct)
    {
        HttpResponseMessage? last = null;
        // Free tier has per-minute limits: on 429 wait as long as Groq asks (capped), on 5xx back off briefly.
        for (var attempt = 1; attempt <= _maxAttempts; attempt++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = content() };
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _apiKey);
            last = await _http.SendAsync(request, ct);
            if ((int)last.StatusCode == 429 && attempt < _maxAttempts)
            {
                var header = last.Headers.TryGetValues("Retry-After", out var values) ? values.FirstOrDefault() : null;
                var wait = RetryAfter.Seconds(header, _now());
                last.Dispose();
                _logger.LogWarning("Groq rate limit, waiting {Seconds:F0}s (attempt {Attempt})", wait.TotalSeconds, attempt);
                await _delay(wait, ct);
                continue;
            }
            if ((int)last.StatusCode >= 500 && attempt < _maxAttempts)
            {
                last.Dispose();
                await _delay(TimeSpan.FromSeconds(2 * attempt), ct);
                continue;
            }
            return last;
        }
        // A positive attempt count yields a response; keep the legacy zero-attempt return unchanged.
        return last!;
    }

    private async Task<JsonDocument> TranscriptionAsync(string audioPath, string model, string language, string prompt, string format, CancellationToken ct)
    {
        HttpContent Content()
        {
            var multipart = new MultipartFormDataContent();
            try
            {
                multipart.Add(new StringContent(model), "model");
                multipart.Add(new StringContent(language), "language");
                multipart.Add(new StringContent(prompt), "prompt");
                multipart.Add(new StringContent(format), "response_format");
                multipart.Add(new StringContent("0"), "temperature");
                var file = new StreamContent(File.OpenRead(audioPath));
                file.Headers.ContentType = new MediaTypeHeaderValue("audio/flac");
                multipart.Add(file, "file", Path.GetFileName(audioPath));
                return multipart;
            }
            catch
            {
                multipart.Dispose();
                throw;
            }
        }

        using var response = await PostAsync("audio/transcriptions", Content, ct);
        if ((int)response.StatusCode != 200) throw new GroqException($"transcription failed: HTTP {(int)response.StatusCode}");
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
    }

    public async Task<string> TranscribeAsync(string audioPath, string model, string language, string prompt, CancellationToken ct)
    {
        using var result = await TranscriptionAsync(audioPath, model, language, prompt, "json", ct);
        return result.RootElement.TryGetProperty("text", out var text) ? CodePointText.Strip(text.GetString()!) : "";
    }

    public async Task<IReadOnlyList<TranscriptSegment>> TranscribeSegmentsAsync(string audioPath, string model, string language, string prompt, CancellationToken ct)
    {
        using var result = await TranscriptionAsync(audioPath, model, language, prompt, "verbose_json", ct);
        if (!result.RootElement.TryGetProperty("segments", out var segments)) return [];
        return segments.EnumerateArray().Select(segment => new TranscriptSegment(
            segment.GetProperty("start").GetDouble(), segment.GetProperty("end").GetDouble(), CodePointText.Strip(segment.GetProperty("text").GetString()!))).ToArray();
    }

    public async Task<JsonElement> ChatJsonAsync(string model, IReadOnlyList<LlmMessage> messages, JsonObject schema, CancellationToken ct)
    {
        var body = new JsonObject
        {
            ["model"] = model,
            ["messages"] = JsonSerializer.SerializeToNode(messages),
            ["temperature"] = 0.2,
            ["response_format"] = new JsonObject
            {
                ["type"] = "json_schema",
                ["json_schema"] = new JsonObject { ["name"] = "result", ["schema"] = schema.DeepClone(), ["strict"] = true }
            }
        };
        if (model.StartsWith("qwen/", StringComparison.Ordinal))
            body["reasoning_format"] = "hidden"; // qwen3 thinks first; keep only the answer

        // Raw UTF-8 and compact, not System.Text.Json's \uXXXX escapes (see PromptJson).
        HttpContent Content() => new StringContent(PromptJson.Dumps(body, compact: true), Encoding.UTF8, "application/json");
        var response = await PostAsync("chat/completions", Content, ct);
        if ((int)response.StatusCode == 400)
        {
            response.Dispose();
            // Some models do not support strict schemas: fall back to JSON mode with the schema in the prompt.
            body["response_format"] = new JsonObject { ["type"] = "json_object" };
            body["messages"]![0]!["content"] = messages[0].Content
                + "\nYalnız şu JSON şemasına uyan bir nesne döndür: " + PromptJson.Dumps(schema);
            response = await PostAsync("chat/completions", Content, ct);
        }
        using (response)
        {
            if ((int)response.StatusCode != 200) throw new GroqException($"chat failed: HTTP {(int)response.StatusCode}");
            try
            {
                using var envelope = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
                var content = envelope.RootElement.GetProperty("choices")[0].GetProperty("message").GetProperty("content").GetString();
                using var result = JsonDocument.Parse(content!);
                return result.RootElement.Clone();
            }
            catch (Exception error) when (error is KeyNotFoundException or IndexOutOfRangeException or JsonException or InvalidOperationException or ArgumentNullException)
            {
                throw new GroqException("chat returned no valid JSON", error);
            }
        }
    }
}

public static class RetryAfter
{
    public static TimeSpan Seconds(string? value, DateTimeOffset now, double defaultSeconds = 10, double capSeconds = 60)
    {
        var wait = defaultSeconds;
        if (value is not null)
        {
            var number = value.Trim();
            if (double.TryParse(number, NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds))
                wait = seconds;
            else if (number.Equals("inf", StringComparison.OrdinalIgnoreCase) || number.Equals("+inf", StringComparison.OrdinalIgnoreCase))
                wait = double.PositiveInfinity;
            else if (number.Equals("-inf", StringComparison.OrdinalIgnoreCase))
                wait = double.NegativeInfinity;
            else if (value.Contains(':') && DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var retryAt))
                wait = (retryAt - now).TotalSeconds;
        }
        // Python's max(0, min(nan, cap)) returns zero.
        return TimeSpan.FromSeconds(double.IsNaN(wait) ? 0 : Math.Max(0, Math.Min(wait, capSeconds)));
    }
}
