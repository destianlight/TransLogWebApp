using System.Diagnostics;
using System.Globalization;
using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using TransLogWebApp.Data;

namespace TransLogWebApp.Ai;

/// <summary>Where a provider's key comes from.</summary>
public enum AiKeySource
{
    None = 0,

    /// <summary>Typed on the provider page (stored encrypted on the provider row).</summary>
    Console = 1,

    /// <summary>Ai:Providers:&lt;key&gt;:ApiKey in the server settings; it wins over the typed key.</summary>
    ServerSettings = 2,
}

/// <summary>
/// API keys for AI providers: typed on the provider page and stored encrypted on the provider row with ASP.NET Data
/// Protection (the same keys folder as the login, App_Data/keys, purpose TransLog.AiKeys). Never shown again, never logged.
/// </summary>
public class AiKeys(IDataProtectionProvider protection, IConfiguration config)
{
    private readonly IDataProtector _protector = protection.CreateProtector("TransLog.AiKeys");

    public void Set(AiProvider provider, string apiKey)
    {
        apiKey = apiKey.Trim();
        provider.ApiKeyProtected = _protector.Protect(apiKey);
        provider.ApiKeyHint = apiKey.Length >= 4 ? apiKey[^4..] : apiKey;
    }

    public static void Clear(AiProvider provider)
    {
        provider.ApiKeyProtected = null;
        provider.ApiKeyHint = null;
    }

    public string? ServerKey(AiProvider provider)
    {
        var key = config[$"Ai:Providers:{provider.Key}:ApiKey"];
        return string.IsNullOrWhiteSpace(key) ? null : key.Trim();
    }

    public AiKeySource SourceOf(AiProvider provider) =>
        ServerKey(provider) is not null ? AiKeySource.ServerSettings
        : provider.ApiKeyProtected is not null ? AiKeySource.Console
        : AiKeySource.None;

    /// <summary>The key to call the provider with, or null. A key that cannot be decrypted (keys folder lost) counts as none.</summary>
    public string? KeyFor(AiProvider provider)
    {
        if (ServerKey(provider) is string server)
            return server;
        if (provider.ApiKeyProtected is null)
            return null;
        try
        {
            return _protector.Unprotect(provider.ApiKeyProtected);
        }
        catch (System.Security.Cryptography.CryptographicException)
        {
            return null;
        }
    }

    /// <summary>"set ••••abcd", "from server settings" or "no key".</summary>
    public string Describe(AiProvider provider) => SourceOf(provider) switch
    {
        AiKeySource.ServerSettings => "from server settings",
        AiKeySource.Console => "set ••••" + provider.ApiKeyHint,
        _ => "no key",
    };
}

/// <summary>The result of the Test or Try button.</summary>
public sealed record AiProviderTest(bool Ok, string Message);

/// <summary>Which provider does the work, plus the Test and Try buttons.</summary>
public class AiProviders(AppDbContext db, AiKeys keys, IHttpClientFactory http, IAiClientFactory clients, AiLog log)
{
    /// <summary>Named HttpClient for the Test button (short timeout).</summary>
    public const string HttpName = "ai";

    /// <summary>Starting provider, added at start-up when missing.</summary>
    public const string DefaultKey = "deepseek";

    public bool IsUsable(AiProvider p) => p.IsActive && keys.SourceOf(p) != AiKeySource.None;

    /// <summary>The global provider, or null when there is none, it is off, or it has no key (work then waits).</summary>
    public async Task<AiProvider?> GlobalAsync(CancellationToken ct = default)
    {
        var p = await db.AiProviders.AsNoTracking().FirstOrDefaultAsync(x => x.IsGlobal, ct);
        return p is not null && IsUsable(p) ? p : null;
    }

    /// <summary>A ready client for the provider, or null with the reason.</summary>
    public (IAiClient? Client, string? Problem) ClientFor(AiProvider provider)
    {
        var apiKey = keys.KeyFor(provider);
        if (apiKey is null)
            return (null, provider.ApiKeyProtected is null ? "No API key set." : "The stored key cannot be read (the keys folder changed). Type the key again.");
        var client = clients.Create(provider, apiKey);
        return client is null ? (null, "This kind of provider is not built yet.") : (client, null);
    }

    /// <summary>
    /// Test: one free call (GET /models; no tokens used). Checks the key works, the model exists and, when the provider
    /// says so, that it reads images. Logged as provider.test.
    /// </summary>
    public async Task<AiProviderTest> TestAsync(AiProvider provider, int? userId, CancellationToken ct = default)
    {
        var watch = Stopwatch.StartNew();
        var result = await TestCoreAsync(provider, ct);
        await log.AddAsync(new AiCall
        {
            PromptKey = "provider.test",
            AiProviderId = provider.Id,
            Model = provider.Model,
            Ok = result.Ok,
            Error = result.Ok ? null : result.Message,
            RawAnswer = result.Ok ? result.Message : null,
            DurationMs = (int)watch.ElapsedMilliseconds,
            UserId = userId,
        }, ct);
        return result;
    }

    private async Task<AiProviderTest> TestCoreAsync(AiProvider provider, CancellationToken ct)
    {
        var apiKey = keys.KeyFor(provider);
        if (apiKey is null)
            return new(false, provider.ApiKeyProtected is null ? "No API key set." : "The stored key cannot be read (the keys folder changed). Type the key again.");
        if (provider.Kind != AiProviderKind.DeepSeek)
            return new(false, "This kind of provider is not built yet.");

        try
        {
            var client = http.CreateClient(HttpName);
            using var request = new HttpRequestMessage(HttpMethod.Get, provider.BaseUrl.TrimEnd('/') + "/models");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
            using var response = await client.SendAsync(request, ct);
            var body = await response.Content.ReadAsStringAsync(ct);
            if (!response.IsSuccessStatusCode)
            {
                var code = ((int)response.StatusCode).ToString(CultureInfo.InvariantCulture);
                return new(false, response.StatusCode == System.Net.HttpStatusCode.Unauthorized
                    ? "The key was refused (401). Check it on the provider's site and type it again."
                    : $"The provider answered {code}: {Short(body)}");
            }
            return ReadModels(body, provider.Model);
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            return new(false, "No answer within 20 seconds.");
        }
        catch (HttpRequestException ex)
        {
            return new(false, "Could not reach the provider: " + Short(ex.Message));
        }
    }

    /// <summary>
    /// Try: one tiny real chat call (a few hundred tokens, a fraction of a cent) that proves the whole path works:
    /// the call, json mode, tokens and the cost in the AI log. Logged as provider.try.
    /// </summary>
    public async Task<AiProviderTest> TryAsync(AiProvider provider, int? userId, CancellationToken ct = default)
    {
        var (client, problem) = ClientFor(provider);
        if (client is null)
            return new(false, problem!);

        var request = new AiRequest(
            "You are a connection test for TransLog, a fleet app in South Africa. Answer with one json object only.",
            "Reply with {\"ok\": true, \"reply\": \"<one short friendly sentence>\"}.",
            MaxTokens: 200);
        var started = DateTime.UtcNow;
        var answer = await client.AskAsync(request, ct);
        var call = await log.AddAsync(provider, "provider.try", null, false, answer, started, userId: userId, ct: ct);
        if (!answer.Ok)
            return new(false, answer.Error ?? "No usable answer.");
        var cost = call.CostZar is decimal zar ? $" Cost about {AiPricing.Rand(zar)}." : " No price for this model, so no cost.";
        return new(true, $"{provider.Model} answered in {answer.Duration.TotalSeconds:0.0} s: {Short(answer.Json!)}"
            + $" Tokens {answer.Tokens.Input} in ({answer.Tokens.Cached} cached), {answer.Tokens.Output} out.{cost}");
    }

    /// <summary>Reads a /models answer ({"data":[{"id":…,"input_modalities":[…]}]}) and checks the model.</summary>
    public static AiProviderTest ReadModels(string json, string model)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array)
                return new(false, "The key works, but the model list was not understood.");

            var ids = new List<string>();
            foreach (var m in data.EnumerateArray())
            {
                if (!m.TryGetProperty("id", out var idEl) || idEl.GetString() is not string id)
                    continue;
                ids.Add(id);
                if (!string.Equals(id, model, StringComparison.Ordinal))
                    continue;
                if (m.TryGetProperty("input_modalities", out var mods) && mods.ValueKind == JsonValueKind.Array
                    && !mods.EnumerateArray().Any(x => x.GetString() == "image"))
                    return new(false, $"The key works and {model} exists, but the provider says it does not read images.");
                return new(true, $"The key works and {model} is available.");
            }
            return new(false, $"The key works, but {model} is not in the provider's list ({string.Join(", ", ids.Take(8))}).");
        }
        catch (JsonException)
        {
            return new(false, "The key works, but the model list was not understood.");
        }
    }

    private static string Short(string text) => text.Length <= 150 ? text : text[..150] + "…";
}
