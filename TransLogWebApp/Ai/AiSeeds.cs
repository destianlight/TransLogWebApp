using Microsoft.EntityFrameworkCore;
using TransLogWebApp.Data;

namespace TransLogWebApp.Ai;

/// <summary>
/// Part 7a1: the DeepSeek provider (the global one, no key yet), its starting price row and the two rate settings,
/// added at start-up only when missing. A change made by a system admin is never undone.
/// </summary>
public static class AiSeeds
{
    public static async Task RunAsync(AppDbContext db)
    {
        var now = DateTime.UtcNow;
        var deepseek = await db.AiProviders.FirstOrDefaultAsync(p => p.Key == AiProviders.DefaultKey);
        if (deepseek is null)
        {
            deepseek = new AiProvider
            {
                Key = AiProviders.DefaultKey,
                Name = "DeepSeek",
                Kind = AiProviderKind.DeepSeek,
                BaseUrl = "https://api.deepseek.com",
                Model = "deepseek-flash",
                OfficialDomain = "deepseek.com",
                PricingUrl = "https://api-docs.deepseek.com/quick_start/pricing",
                IsActive = true,
                IsGlobal = !await db.AiProviders.AnyAsync(p => p.IsGlobal),
                UpdatedAt = now,
            };
            db.AiProviders.Add(deepseek);
            await db.SaveChangesAsync();
        }

        if (!await db.AiPrices.AnyAsync(p => p.AiProviderId == deepseek.Id))
        {
            // DeepSeek's prices since 10 Sep 2026 (checked 28 Nov 2026 in the old TransLog), US dollars per 1M tokens.
            // Use Check provider to confirm they are still current.
            db.AiPrices.Add(new AiPrice
            {
                AiProviderId = deepseek.Id,
                Model = deepseek.Model,
                EffectiveFrom = new DateTime(2026, 9, 10, 0, 0, 0, DateTimeKind.Utc),
                InputPerM = 0.30m, CachedInputPerM = 0.006m, OutputPerM = 1.20m,
                OffPeakInputPerM = 0.15m, OffPeakCachedPerM = 0.003m, OffPeakOutputPerM = 0.60m,
                PeakHoursUtc = "01:00-04:00,06:00-10:00",
                PeakDays = "Mon-Fri",
                Source = AiPriceSource.BuiltIn,
                CreatedAt = now,
            });
            await db.SaveChangesAsync();
        }

        if (!await db.SystemSettings.AnyAsync(s => s.Key == SettingKeys.UsdToZar))
        {
            db.SystemSettings.Add(new SystemSetting
            {
                Key = SettingKeys.UsdToZar,
                Value = AiPricing.Show(SettingKeys.DefaultUsdToZar),
                HasOwnScreen = true,
                Description = SettingKeys.UsdToZarDescription,
                // Old date, so the daily update fetches a real rate on its first run.
                UpdatedAt = now.AddDays(-2),
            });
        }
        if (!await db.SystemSettings.AnyAsync(s => s.Key == SettingKeys.UsdToZarDaily))
        {
            db.SystemSettings.Add(new SystemSetting
            {
                Key = SettingKeys.UsdToZarDaily,
                Value = "true",
                HasOwnScreen = true,
                Description = SettingKeys.UsdToZarDailyDescription,
                UpdatedAt = now,
            });
        }
        await db.SaveChangesAsync();
    }
}
