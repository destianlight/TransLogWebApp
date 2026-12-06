using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using TransLogWebApp.Data;

namespace TransLogWebApp.Ai;

/// <summary>Why an AI call did not give a usable answer.</summary>
public enum AiFailure
{
    None = 0,

    /// <summary>The answer was empty, cut off (finish_reason "length") or not a json object. Worth one retry.</summary>
    BadAnswer = 1,

    /// <summary>Not the item's fault: no answer, timeout, 401/402/403, 429 or 5xx. The worker tries again later.</summary>
    Provider = 2,

    /// <summary>The provider refused this request (400, 404, 413, 415, 422: for example a photo it cannot open). Not retried.</summary>
    Refused = 3,
}

/// <summary>One AI answer: the json text, the tokens it cost and how long it took.</summary>
public sealed record AiAnswer(
    string? Json,
    string? Model,
    AiTokens Tokens,
    string? FinishReason,
    TimeSpan Duration,
    AiFailure Failure = AiFailure.None,
    string? Error = null)
{
    public bool Ok => Failure == AiFailure.None && Json is not null;
}

/// <summary>A picture sent inside a request (no Files API, decided 6 Dec 2026).</summary>
public sealed record AiImage(byte[] Bytes, string Mime);

/// <summary>
/// One chat request. Order in the message (for the provider's cache): the system text (fixed), then the user text, then
/// the pictures (the part that changes every time).
/// </summary>
public sealed record AiRequest(
    string System,
    string User,
    IReadOnlyList<AiImage>? Images = null,
    bool Think = false,
    int MaxTokens = 4000);

/// <summary>Which of the provider's own web tools a text-only call may use (price check).</summary>
public enum WebTool
{
    /// <summary>Read only the links in the message (DeepSeek deepseek_read_url); no searching.</summary>
    ReadUrl = 0,

    /// <summary>Search the web (DeepSeek deepseek_web_search); used only to find a page, never for the prices.</summary>
    Search = 1,
}

/// <summary>A text-only answer that may have used web tools: the answer and every page address the tools used.</summary>
public sealed record WebAnswer(AiAnswer Answer, IReadOnlyList<string> Pages);

/// <summary>Talks to one AI provider. Built by <see cref="IAiClientFactory"/>. Swappable: OpenRouter comes later.</summary>
public interface IAiClient
{
    /// <summary>A chat call that must answer with one json object (json mode, temperature 0 when thinking is off).</summary>
    Task<AiAnswer> AskAsync(AiRequest request, CancellationToken ct = default);

    /// <summary>A text-only call with one of the provider's web tools, thinking off. The json object is found in the answer text.</summary>
    Task<WebAnswer> AskWebAsync(string prompt, WebTool tool, int maxTokens, CancellationToken ct = default);
}

/// <summary>Makes the client for a provider's kind.</summary>
public interface IAiClientFactory
{
    /// <summary>Null when that kind of provider is not built yet.</summary>
    IAiClient? Create(AiProvider provider, string apiKey);
}

public sealed class AiClientFactory(IHttpClientFactory http) : IAiClientFactory
{
    /// <summary>Named HttpClient for AI calls (long timeout: a photo can take a while).</summary>
    public const string HttpName = "ai-call";

    public IAiClient? Create(AiProvider provider, string apiKey) => provider.Kind switch
    {
        AiProviderKind.DeepSeek => new DeepSeekClient(http.CreateClient(HttpName), provider.BaseUrl, provider.Model, apiKey),
        _ => null, // OpenAiCompatible (OpenRouter …) comes later
    };
}

/// <summary>
/// DeepSeek: POST /chat/completions, OpenAI-style messages, DeepSeek's "thinking" switch, json mode. Pictures go inside
/// the user message as data: URLs. Copied from the old TransLog (Vision.cs) without the Files API.
/// </summary>
public sealed class DeepSeekClient(HttpClient http, string baseUrl, string model, string apiKey) : IAiClient
{
    private readonly string _base = baseUrl.TrimEnd('/');

    public async Task<AiAnswer> AskAsync(AiRequest request, CancellationToken ct = default)
    {
        var watch = Stopwatch.StartNew();
        try
        {
            using var message = Request(HttpMethod.Post, "/chat/completions");
            message.Content = new StringContent(ChatBody(model, request), Encoding.UTF8, "application/json");
            using var response = await http.SendAsync(message, ct);
            var body = await response.Content.ReadAsStringAsync(ct);
            if (!response.IsSuccessStatusCode)
                return new(null, null, default, null, watch.Elapsed, FailureFor(response.StatusCode), HttpError("Call", response.StatusCode, body));
            return ReadChat(body, watch.Elapsed);
        }
        catch (Exception ex) when ((ex is TaskCanceledException or HttpRequestException) && !ct.IsCancellationRequested)
        {
            return new(null, null, default, null, watch.Elapsed, AiFailure.Provider, NoAnswer(ex));
        }
    }

    public async Task<WebAnswer> AskWebAsync(string prompt, WebTool tool, int maxTokens, CancellationToken ct = default)
    {
        var watch = Stopwatch.StartNew();
        try
        {
            using var message = Request(HttpMethod.Post, "/chat/completions");
            message.Content = new StringContent(WebBody(model, prompt, tool, maxTokens), Encoding.UTF8, "application/json");
            using var response = await http.SendAsync(message, ct);
            var body = await response.Content.ReadAsStringAsync(ct);
            if (!response.IsSuccessStatusCode)
                return new(new(null, null, default, null, watch.Elapsed, FailureFor(response.StatusCode), HttpError("Call", response.StatusCode, body)), []);
            return new(ReadChat(body, watch.Elapsed), ReadPages(body));
        }
        catch (Exception ex) when ((ex is TaskCanceledException or HttpRequestException) && !ct.IsCancellationRequested)
        {
            return new(new(null, null, default, null, watch.Elapsed, AiFailure.Provider, NoAnswer(ex)), []);
        }
    }

    /// <summary>The chat request: system text, then the user text, then the pictures.</summary>
    public static string ChatBody(string model, AiRequest r)
    {
        JsonNode userContent;
        if (r.Images is { Count: > 0 } images)
        {
            var parts = new JsonArray { new JsonObject { ["type"] = "text", ["text"] = r.User } };
            foreach (var img in images)
            {
                parts.Add(new JsonObject
                {
                    ["type"] = "image_url",
                    ["image_url"] = new JsonObject { ["url"] = $"data:{img.Mime};base64,{Convert.ToBase64String(img.Bytes)}" },
                });
            }
            userContent = parts;
        }
        else
            userContent = JsonValue.Create(r.User)!;

        var body = new JsonObject
        {
            ["model"] = model,
            ["messages"] = new JsonArray
            {
                new JsonObject { ["role"] = "system", ["content"] = r.System },
                new JsonObject { ["role"] = "user", ["content"] = userContent },
            },
            ["thinking"] = new JsonObject { ["type"] = r.Think ? "enabled" : "disabled" },
            ["response_format"] = new JsonObject { ["type"] = "json_object" },
            ["max_tokens"] = r.MaxTokens,
            ["stream"] = false,
        };
        // Thinking mode ignores or refuses temperature; without thinking, 0 keeps answers steady.
        if (!r.Think)
            body["temperature"] = 0;
        return body.ToJsonString();
    }

    /// <summary>One user message, one web tool, thinking off, temperature 0, no response_format (DeepSeek refuses json mode with web tools).</summary>
    public static string WebBody(string model, string prompt, WebTool tool, int maxTokens)
    {
        var body = new JsonObject
        {
            ["model"] = model,
            ["messages"] = new JsonArray { new JsonObject { ["role"] = "user", ["content"] = prompt } },
            ["tools"] = new JsonArray
            {
                new JsonObject { ["type"] = tool == WebTool.Search ? "deepseek_web_search" : "deepseek_read_url" },
            },
            ["thinking"] = new JsonObject { ["type"] = "disabled" },
            ["temperature"] = 0,
            ["max_tokens"] = maxTokens,
            ["stream"] = false,
        };
        return body.ToJsonString();
    }

    /// <summary>Every page address in the tool calls and citations of an answer (message.server_tool_calls, message.annotations).</summary>
    public static List<string> ReadPages(string body)
    {
        var pages = new List<string>();
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("choices", out var choices) && choices.ValueKind == JsonValueKind.Array && choices.GetArrayLength() > 0
                && choices[0].TryGetProperty("message", out var msg) && msg.ValueKind == JsonValueKind.Object)
            {
                foreach (var name in new[] { "server_tool_calls", "annotations" })
                    if (msg.TryGetProperty(name, out var part))
                        Collect(part, pages);
            }
        }
        catch (JsonException)
        {
        }
        return pages.Distinct(StringComparer.Ordinal).ToList();
    }

    private static void Collect(JsonElement e, List<string> pages)
    {
        if (e.ValueKind == JsonValueKind.Array)
        {
            foreach (var x in e.EnumerateArray())
                Collect(x, pages);
        }
        else if (e.ValueKind == JsonValueKind.Object)
        {
            foreach (var p in e.EnumerateObject())
            {
                if (p.Value.ValueKind == JsonValueKind.String && p.Name is ("url" or "page" or "source_url")
                    && p.Value.GetString() is string u && u.StartsWith("http", StringComparison.OrdinalIgnoreCase))
                    pages.Add(u);
                else
                    Collect(p.Value, pages);
            }
        }
    }

    private HttpRequestMessage Request(HttpMethod method, string path)
    {
        var r = new HttpRequestMessage(method, _base + path);
        r.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        return r;
    }

    /// <summary>Reads a chat answer. Empty content, "length" or text that is not a json object is a bad answer, never a result.</summary>
    public static AiAnswer ReadChat(string body, TimeSpan duration)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            var tokens = ReadUsage(root);
            var usedModel = root.TryGetProperty("model", out var m) ? m.GetString() : null;
            string? content = null, finish = null;
            if (root.TryGetProperty("choices", out var choices) && choices.ValueKind == JsonValueKind.Array && choices.GetArrayLength() > 0)
            {
                var c = choices[0];
                if (c.TryGetProperty("finish_reason", out var f) && f.ValueKind == JsonValueKind.String)
                    finish = f.GetString();
                if (c.TryGetProperty("message", out var msg) && msg.TryGetProperty("content", out var text) && text.ValueKind == JsonValueKind.String)
                    content = text.GetString();
            }

            if (finish == "length")
                return new(null, usedModel, tokens, finish, duration, AiFailure.BadAnswer, "The answer was cut off (token limit).");
            var json = CleanJson(content);
            if (json is null)
                return new(null, usedModel, tokens, finish, duration, AiFailure.BadAnswer,
                    string.IsNullOrWhiteSpace(content) ? "The answer was empty." : "The answer was not a json object: " + Short(content));
            return new(json, usedModel, tokens, finish, duration);
        }
        catch (JsonException)
        {
            return new(null, null, default, null, duration, AiFailure.BadAnswer, "The provider's answer was not understood.");
        }
    }

    /// <summary>Tokens: DeepSeek gives prompt_cache_hit_tokens; OpenAI-style answers give prompt_tokens_details.cached_tokens.</summary>
    public static AiTokens ReadUsage(JsonElement root)
    {
        if (!root.TryGetProperty("usage", out var u) || u.ValueKind != JsonValueKind.Object)
            return default;
        var input = Int(u, "prompt_tokens");
        var output = Int(u, "completion_tokens");
        var cached = Int(u, "prompt_cache_hit_tokens");
        if (cached == 0 && u.TryGetProperty("prompt_tokens_details", out var d) && d.ValueKind == JsonValueKind.Object)
            cached = Int(d, "cached_tokens");
        return new AiTokens(input, cached, output);
    }

    private static int Int(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n) ? n : 0;

    /// <summary>The json object in the answer (a ```json fence is removed), or null when there is none.</summary>
    public static string? CleanJson(string? content)
    {
        if (string.IsNullOrWhiteSpace(content))
            return null;
        var text = content.Trim();
        var start = text.IndexOf('{');
        var end = text.LastIndexOf('}');
        if (start < 0 || end <= start)
            return null;
        text = text[start..(end + 1)];
        try
        {
            using var doc = JsonDocument.Parse(text);
            return doc.RootElement.ValueKind == JsonValueKind.Object ? text : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static AiFailure FailureFor(HttpStatusCode status) => (int)status switch
    {
        400 or 404 or 413 or 415 or 422 => AiFailure.Refused,
        _ => AiFailure.Provider, // 401, 402 (no balance), 403, 429, 5xx …
    };

    /// <summary>JPEG, PNG or WebP from the first bytes.</summary>
    public static string PhotoMime(byte[] b)
    {
        if (b.Length > 3 && b[0] == 0x89 && b[1] == 0x50 && b[2] == 0x4E && b[3] == 0x47)
            return "image/png";
        if (b.Length > 11 && b[0] == 'R' && b[1] == 'I' && b[2] == 'F' && b[3] == 'F' && b[8] == 'W' && b[9] == 'E' && b[10] == 'B' && b[11] == 'P')
            return "image/webp";
        return "image/jpeg";
    }

    private static string HttpError(string what, HttpStatusCode status, string body)
    {
        var code = ((int)status).ToString(CultureInfo.InvariantCulture);
        return status switch
        {
            HttpStatusCode.Unauthorized => $"{what}: the API key was refused (401).",
            HttpStatusCode.PaymentRequired => $"{what}: the provider says the account has no balance (402).",
            HttpStatusCode.TooManyRequests => $"{what}: too many requests (429), try again later.",
            _ => $"{what}: the provider answered {code}: {Short(body)}",
        };
    }

    private static string Short(string text) => text.Length <= 200 ? text : text[..200] + "…";

    private static string NoAnswer(Exception ex) =>
        ex is TaskCanceledException ? "no answer in time." : "could not reach the provider (" + ex.Message + ").";
}
