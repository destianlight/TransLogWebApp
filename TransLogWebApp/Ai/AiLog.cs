using TransLogWebApp.Data;

namespace TransLogWebApp.Ai;

/// <summary>
/// Part 7a1: writes one AiCall row per AI call, with tokens and the cost worked out from the price row of that moment
/// and the rand rate. Saved at once in its own database context, so a log row never depends on the caller's save.
/// </summary>
public class AiLog(IServiceScopeFactory scopes)
{
    /// <summary>Largest raw answer kept (characters).</summary>
    public const int MaxRaw = 200_000;

    /// <summary>Logs a call that was made with a provider, working out the cost.</summary>
    public async Task<AiCall> AddAsync(AiProvider provider, string promptKey, int? promptVersion, bool think, AiAnswer answer,
        DateTime startedUtc, int? companyId = null, long? mediaId = null, int? userId = null, string? rawOverride = null,
        CancellationToken ct = default)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var call = new AiCall
        {
            At = startedUtc,
            PromptKey = promptKey,
            PromptVersion = promptVersion,
            AiProviderId = provider.Id,
            Model = answer.Model ?? provider.Model,
            Think = think,
            CompanyId = companyId,
            MediaId = mediaId,
            InputTokens = answer.Tokens.Input,
            CachedTokens = answer.Tokens.Cached,
            OutputTokens = answer.Tokens.Output,
            DurationMs = (int)answer.Duration.TotalMilliseconds,
            Ok = answer.Ok,
            Error = Cut(answer.Error, 1000),
            RawAnswer = Cut(rawOverride ?? answer.Json, MaxRaw),
            UserId = userId,
        };

        // Cost: the price row of the model the provider says it used (a prompt may choose its own model, part 7a3), else
        // the provider's configured model, at the time of the call.
        AiPrice? price = null;
        if (!string.IsNullOrWhiteSpace(answer.Model) && !string.Equals(answer.Model, provider.Model, StringComparison.Ordinal))
            price = await AiPricing.FindAsync(db, provider.Id, answer.Model, startedUtc);
        price ??= await AiPricing.FindAsync(db, provider.Id, provider.Model, startedUtc);
        if (price is not null)
        {
            var rate = await AiPricing.UsdToZarAsync(db);
            var cost = AiPricing.Cost(price, answer.Tokens, startedUtc, rate);
            call.AiPriceId = price.Id;
            call.Peak = cost.Peak;
            call.CostUsd = cost.Usd;
            call.UsdToZar = rate;
            call.CostZar = cost.Zar;
        }

        db.AiCalls.Add(call);
        await db.SaveChangesAsync(ct);
        return call;
    }

    /// <summary>Logs a row that is already filled in (for example a Test with no tokens).</summary>
    public async Task<AiCall> AddAsync(AiCall call, CancellationToken ct = default)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        if (call.At == default)
            call.At = DateTime.UtcNow;
        call.Error = Cut(call.Error, 1000);
        call.RawAnswer = Cut(call.RawAnswer, MaxRaw);
        db.AiCalls.Add(call);
        await db.SaveChangesAsync(ct);
        return call;
    }

    private static string? Cut(string? text, int max) => text is null || text.Length <= max ? text : text[..max];
}
