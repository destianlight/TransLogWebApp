using System.ComponentModel.DataAnnotations;

namespace TransLogWebApp.Data;

/// <summary>How TransLog talks to a provider. Stored as a number; only add new values at the end.</summary>
public enum AiProviderKind
{
    /// <summary>DeepSeek's own API (OpenAI-style chat, plus DeepSeek's thinking switch and web tools). Photos are sent inside the request.</summary>
    DeepSeek = 0,

    /// <summary>Reserved for later (OpenRouter and other OpenAI-style APIs). Not built yet.</summary>
    OpenAiCompatible = 1,
}

/// <summary>
/// Part 7a1: an AI provider managed by TransLog (system admin). Everything about the provider lives on this row, not in
/// the settings. Never deleted, only switched off. The API key is stored encrypted (ASP.NET Data Protection, the same
/// keys folder as the login) and never shown again. Exactly one provider is the global one (IsGlobal); a choice per
/// company comes later.
/// </summary>
public class AiProvider
{
    public int Id { get; set; }

    /// <summary>Lower case, unique, fixed after creation ("deepseek").</summary>
    [MaxLength(40)]
    public string Key { get; set; } = "";

    [MaxLength(100)]
    public string Name { get; set; } = "";

    public AiProviderKind Kind { get; set; }

    /// <summary>"https://api.deepseek.com".</summary>
    [MaxLength(200)]
    public string BaseUrl { get; set; } = "";

    /// <summary>The model name sent with each call ("deepseek-flash").</summary>
    [MaxLength(100)]
    public string Model { get; set; } = "";

    /// <summary>Encrypted key; empty when none was typed.</summary>
    [MaxLength(2000)]
    public string? ApiKeyProtected { get; set; }

    /// <summary>The last 4 characters of the typed key, for "set ••••abcd".</summary>
    [MaxLength(4)]
    public string? ApiKeyHint { get; set; }

    /// <summary>The provider's own web domain ("deepseek.com"). The price check only trusts prices found there.</summary>
    [MaxLength(100)]
    public string? OfficialDomain { get; set; }

    [MaxLength(300)]
    public string? PricingUrl { get; set; }

    public bool IsActive { get; set; } = true;

    /// <summary>The provider all companies use. Exactly one.</summary>
    public bool IsGlobal { get; set; }

    /// <summary>UTC.</summary>
    public DateTime UpdatedAt { get; set; }

    public int? UpdatedById { get; set; }
}

/// <summary>Where a price row came from. Stored as a number; never reorder.</summary>
public enum AiPriceSource
{
    Manual = 0,

    /// <summary>Found by "Check provider" and approved by a system admin.</summary>
    PriceCheck = 1,

    /// <summary>Added by TransLog at start-up.</summary>
    BuiltIn = 2,
}

/// <summary>
/// A provider's price for one model from a date. Rows are never changed: a new price is a new row, and the row with the
/// latest EffectiveFrom on or before the time of a call counts. US dollars per 1 million tokens.
/// </summary>
public class AiPrice
{
    public int Id { get; set; }

    public int AiProviderId { get; set; }

    public AiProvider? AiProvider { get; set; }

    [MaxLength(100)]
    public string Model { get; set; } = "";

    /// <summary>UTC.</summary>
    public DateTime EffectiveFrom { get; set; }

    /// <summary>Input not from the cache (the peak price, or the only price when there is no off-peak price).</summary>
    public decimal InputPerM { get; set; }

    public decimal CachedInputPerM { get; set; }

    public decimal OutputPerM { get; set; }

    /// <summary>Off-peak prices; all three empty = one price all day.</summary>
    public decimal? OffPeakInputPerM { get; set; }

    public decimal? OffPeakCachedPerM { get; set; }

    public decimal? OffPeakOutputPerM { get; set; }

    /// <summary>Peak hours in UTC, "01:00-04:00,06:00-10:00".</summary>
    [MaxLength(100)]
    public string? PeakHoursUtc { get; set; }

    /// <summary>Peak days, "Mon-Fri".</summary>
    [MaxLength(50)]
    public string? PeakDays { get; set; }

    public AiPriceSource Source { get; set; }

    /// <summary>UTC.</summary>
    public DateTime CreatedAt { get; set; }

    public int? CreatedById { get; set; }
}

/// <summary>
/// Part 7a1: one row per AI call (and per Test). The raw answer is kept here; parsed results go to their own tables
/// later (7b, 7c). Costs are estimates from the tokens the provider reports and are shown on system admin pages only.
/// </summary>
public class AiCall
{
    public long Id { get; set; }

    /// <summary>UTC, when the call started.</summary>
    public DateTime At { get; set; }

    /// <summary>What the call was for: a prompt key ("media.photo", "note.text") or a built-in task ("provider.test", "provider.try", "provider.pricecheck").</summary>
    [MaxLength(60)]
    public string PromptKey { get; set; } = "";

    /// <summary>The prompt version used (from 7a2); empty for built-in tasks.</summary>
    public int? PromptVersion { get; set; }

    public int? AiProviderId { get; set; }

    [MaxLength(100)]
    public string? Model { get; set; }

    /// <summary>DeepSeek's thinking mode was on.</summary>
    public bool Think { get; set; }

    public int? CompanyId { get; set; }

    public long? MediaId { get; set; }

    public int InputTokens { get; set; }

    /// <summary>Part of InputTokens that came from the provider's cache.</summary>
    public int CachedTokens { get; set; }

    public int OutputTokens { get; set; }

    /// <summary>The price row used; empty when the model had no price.</summary>
    public int? AiPriceId { get; set; }

    public bool Peak { get; set; }

    public decimal? CostUsd { get; set; }

    public decimal? UsdToZar { get; set; }

    public decimal? CostZar { get; set; }

    public int DurationMs { get; set; }

    public bool Ok { get; set; }

    [MaxLength(1000)]
    public string? Error { get; set; }

    /// <summary>The answer as the AI gave it (the json text), or the provider's reply for a Test.</summary>
    public string? RawAnswer { get; set; }

    /// <summary>The system admin who started it (Test, Try, price check); empty for background work.</summary>
    public int? UserId { get; set; }
}
