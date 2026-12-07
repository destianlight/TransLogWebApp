using System.Globalization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.DataProtection;
using TransLogWebApp.Places;
using TransLogWebApp.Ai;
using TransLogWebApp.Data;

namespace TransLogWebApp.Pages.SysAdmin;

/// <summary>
/// Settings that apply to all of TransLog. Only TransLog (system admin) sees them. A setting that has its own part on this
/// page (HasOwnScreen) is shown there with its own checks; every other setting shows in the plain "Other settings" section.
/// </summary>
public class SettingsModel(AppDbContext db, ExchangeRates rates, AddressOptionsStore addressStore, IDataProtectionProvider protection) : PageModel
{
    public const int MaxValue = 1000;

    /// <summary>The global distance cut-off in metres.</summary>
    public int Cutoff { get; private set; }

    /// <summary>UTC. Null until the cut-off has been saved on this page or seeded.</summary>
    public DateTime? CutoffChangedAt { get; private set; }

    /// <summary>The settings that have no screen of their own.</summary>
    public List<SystemSetting> Generic { get; private set; } = [];

    /// <summary>Part 7a1: rand per US dollar, as shown in the box.</summary>
    public string UsdToZar { get; private set; } = "";

    /// <summary>Part 7a1: fetch the rate once a day in the background.</summary>
    public bool DailyRate { get; private set; }

    /// <summary>UTC. When the rate was last saved or confirmed.</summary>
    public DateTime? RateUpdatedAt { get; private set; }

    /// <summary>What Get rate found (or why not).</summary>
    public string? RateFound { get; private set; }

    public bool RateFoundOk { get; private set; }

    public string GeoUrl { get; private set; } = "https://trans-log-geo.duckdns.org";
    public bool GeoKeyConfigured { get; private set; }
    public bool GeoapifyKeyConfigured { get; private set; }
    public bool Nominatim { get; private set; } = true;

    public async Task OnGetAsync() => await LoadAsync();

    /// <summary>Part 7a1: Get rate fills the box (nothing is saved until Save).</summary>
    public async Task<IActionResult> OnPostGetRateAsync(CancellationToken ct)
    {
        await LoadAsync();
        var found = await rates.GetAsync(ct);
        RateFoundOk = found.Ok;
        if (found.Ok)
        {
            UsdToZar = AiPricing.Show(found.Rate);
            RateFound = found.Describe() + ". Tap Save to use it.";
        }
        else
            RateFound = found.Error;
        return Page();
    }

    /// <summary>Part 7a1: saves the rate and the daily switch.</summary>
    public async Task<IActionResult> OnPostSaveRateAsync(string? usdToZar, bool daily)
    {
        var rate = AiPricing.ParseNumber(usdToZar);
        if (rate is null || rate < 5 || rate > 100)
        {
            TempData["Error"] = "Enter the rand price of one US dollar, for example 16.50.";
            return RedirectToPage();
        }
        var changed = await db.SetSettingAsync(SettingKeys.UsdToZar, AiPricing.Show(rate), SettingKeys.UsdToZarDescription);
        changed |= await db.SetSettingAsync(SettingKeys.UsdToZarDaily, daily ? "true" : "false", SettingKeys.UsdToZarDailyDescription);
        await db.SaveChangesAsync();
        TempData["Message"] = changed ? "AI cost settings saved." : "Nothing changed.";
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostSaveCutoffAsync(int? metres)
    {
        if (metres is null || metres < SettingKeys.MinDistanceMetres || metres > SettingKeys.MaxDistanceMetres)
        {
            TempData["Error"] = $"The distance must be a whole number between {SettingKeys.MinDistanceMetres} and {SettingKeys.MaxDistanceMetres} metres.";
            return RedirectToPage();
        }

        var row = await db.SystemSettings.FirstOrDefaultAsync(s => s.Key == SettingKeys.DistanceCutoffMetres);
        if (row is null)
        {
            row = new SystemSetting
            {
                Key = SettingKeys.DistanceCutoffMetres,
                HasOwnScreen = true,
                Description = SettingKeys.DistanceCutoffDescription,
            };
            db.SystemSettings.Add(row);
        }
        row.Value = metres.Value.ToString(CultureInfo.InvariantCulture);
        row.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync();

        TempData["Message"] = "Distance cut-off saved.";
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostSaveAddressAsync(string? geoUrl, string? geoKey, string? geoapifyKey, bool nominatim, bool clearGeoKey, bool clearGeoapifyKey)
    {
        var url = (geoUrl ?? "").Trim().TrimEnd('/');
        if (!Uri.TryCreate(url, UriKind.Absolute, out var parsed) || (parsed.Scheme != Uri.UriSchemeHttps && parsed.Scheme != Uri.UriSchemeHttp))
        { TempData["Error"] = "Enter a valid http:// or https:// TransLog Geo base URL."; return RedirectToPage(); }
        var protector = protection.CreateProtector("TransLog.AddressSettings.v1");
        var oldGeo = await db.GetSettingAsync("Address.GeoKey");
        var oldGeoapify = await db.GetSettingAsync("Address.GeoapifyKey");
        var encryptedGeo = clearGeoKey ? "" : !string.IsNullOrWhiteSpace(geoKey) ? protector.Protect(geoKey.Trim()) : oldGeo ?? "";
        var encryptedGeoapify = clearGeoapifyKey ? "" : !string.IsNullOrWhiteSpace(geoapifyKey) ? protector.Protect(geoapifyKey.Trim()) : oldGeoapify ?? "";
        await db.SetSettingAsync("Address.GeoUrl", url, "Base URL for the TransLog Geo service.");
        await db.SetSettingAsync("Address.GeoKey", encryptedGeo, "Encrypted TransLog Geo API key.");
        await db.SetSettingAsync("Address.GeoapifyKey", encryptedGeoapify, "Encrypted Geoapify API key.");
        await db.SetSettingAsync("Address.Nominatim", nominatim ? "true" : "false", "Use OpenStreetMap Nominatim as a fallback.");
        await db.SaveChangesAsync();
        var current = addressStore.CurrentValue;
        current.GeoUrl = url; current.Nominatim = nominatim;
        current.GeoKey = UnprotectOrEmpty(protector, encryptedGeo); current.GeoapifyKey = UnprotectOrEmpty(protector, encryptedGeoapify);
        addressStore.Update(current);
        TempData["Message"] = "Address service settings saved. Changes apply immediately.";
        return RedirectToPage();
    }

    private static string UnprotectOrEmpty(IDataProtector protector, string value)
    { try { return string.IsNullOrWhiteSpace(value) ? "" : protector.Unprotect(value); } catch { return ""; } }

    public async Task<IActionResult> OnPostSaveGenericAsync(string? key, string? value)
    {
        var cleanValue = (value ?? "").Trim();
        if (cleanValue.Length > MaxValue)
        {
            TempData["Error"] = $"A value can be at most {MaxValue} characters.";
            return RedirectToPage();
        }

        // Only settings without a screen of their own can be changed here.
        var row = await db.SystemSettings.FirstOrDefaultAsync(s => s.Key == key && !s.HasOwnScreen);
        if (row is null)
            return NotFound();

        row.Value = cleanValue;
        row.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync();

        TempData["Message"] = $"{row.Key} saved.";
        return RedirectToPage();
    }

    private async Task LoadAsync()
    {
        var cutoffRow = await db.SystemSettings.AsNoTracking().FirstOrDefaultAsync(s => s.Key == SettingKeys.DistanceCutoffMetres);
        Cutoff = int.TryParse(cutoffRow?.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n)
            ? n
            : SettingKeys.DefaultDistanceCutoffMetres;
        CutoffChangedAt = cutoffRow?.UpdatedAt;

        UsdToZar = AiPricing.Show(await AiPricing.UsdToZarAsync(db));
        DailyRate = !string.Equals(await db.GetSettingAsync(SettingKeys.UsdToZarDaily), "false", StringComparison.OrdinalIgnoreCase);
        RateUpdatedAt = await db.SystemSettings.AsNoTracking().Where(s => s.Key == SettingKeys.UsdToZar)
            .Select(s => (DateTime?)s.UpdatedAt).FirstOrDefaultAsync();

        Generic = await db.SystemSettings.AsNoTracking().Where(s => !s.HasOwnScreen).OrderBy(s => s.Key).ToListAsync();
        var geoUrl = await db.GetSettingAsync("Address.GeoUrl");
        GeoUrl = string.IsNullOrWhiteSpace(geoUrl) ? addressStore.CurrentValue.GeoUrl : geoUrl;
        var protector = protection.CreateProtector("TransLog.AddressSettings.v1");
        var geoKey = await db.GetSettingAsync("Address.GeoKey");
        var geoapifyKey = await db.GetSettingAsync("Address.GeoapifyKey");
        GeoKeyConfigured = !string.IsNullOrWhiteSpace(UnprotectOrEmpty(protector, geoKey ?? ""));
        GeoapifyKeyConfigured = !string.IsNullOrWhiteSpace(UnprotectOrEmpty(protector, geoapifyKey ?? ""));
        var nominatim = await db.GetSettingAsync("Address.Nominatim");
        Nominatim = !string.Equals(nominatim, "false", StringComparison.OrdinalIgnoreCase);
    }
}
