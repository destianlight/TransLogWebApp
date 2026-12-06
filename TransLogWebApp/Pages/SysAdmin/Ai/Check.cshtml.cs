using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using TransLogWebApp.Ai;
using TransLogWebApp.Data;
using TransLogWebApp.Security;

namespace TransLogWebApp.Pages.SysAdmin.Ai;

/// <summary>
/// Part 7a1 (from the old TransLog 5d2): Check provider. The AI reads the provider's official pricing page; the SysAdmin compares "now / found"
/// and taps Apply, which adds a new price row from today (Source PriceCheck) and saves the page as the pricing URL hint.
/// Nothing is ever applied by itself.
/// </summary>
public class CheckModel(AppDbContext db, PriceCheck check) : PageModel
{
    [BindProperty]
    public PriceForm Apply { get; set; } = new();

    [BindProperty]
    public string? SourceUrl { get; set; }

    public AiProvider Provider { get; private set; } = new();

    public AiPrice? Now { get; private set; }

    public PriceCheckResult? Result { get; private set; }

    public async Task<IActionResult> OnGetAsync(int id) => await LoadAsync(id) ? Page() : NotFound();

    public async Task<IActionResult> OnPostRunAsync(int id, CancellationToken ct)
    {
        ModelState.Clear();
        if (!await LoadAsync(id))
            return NotFound();
        Result = await check.RunAsync(id, User.GetUserId(), ct);
        if (Result is null)
            return NotFound();
        if (Result.Found is PriceFound f)
        {
            SourceUrl = Result.SourceUrl;
            Apply = new PriceForm
            {
                Model = Provider.Model,
                Input = AiPricing.Show(f.Input), Cached = AiPricing.Show(f.Cached), Output = AiPricing.Show(f.Output),
                OffPeakInput = AiPricing.Show(f.OffInput), OffPeakCached = AiPricing.Show(f.OffCached), OffPeakOutput = AiPricing.Show(f.OffOutput),
                PeakHours = f.PeakHours, PeakDays = f.PeakDays,
            };
        }
        return Page();
    }

    public async Task<IActionResult> OnPostApplyAsync(int id)
    {
        ModelState.Clear();
        if (!await LoadAsync(id))
            return NotFound();

        var errors = new List<string>();
        if (!PriceCheck.OnDomain(SourceUrl, Provider.OfficialDomain))
            errors.Add($"The prices must come from a page on {Provider.OfficialDomain ?? "the official domain"}.");
        if (!string.Equals((Apply.Model ?? "").Trim(), Provider.Model, StringComparison.Ordinal))
            errors.Add($"The price check was for another model; run it again for {Provider.Model}.");
        Apply.From = Sast.Today().ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        var (price, formErrors) = PricesModel.Read(Apply, Provider.Id);
        errors.AddRange(formErrors);
        if (price is not null && errors.Count == 0 && Now is AiPrice now && Same(now, price))
            errors.Add("These prices are the same as the ones in use: nothing to add.");
        if (price is null || errors.Count > 0)
        {
            foreach (var e in errors)
                ModelState.AddModelError(string.Empty, e);
            return Page();
        }

        price.Source = AiPriceSource.PriceCheck;
        price.CreatedAt = DateTime.UtcNow;
        price.CreatedById = User.GetUserId();
        db.AiPrices.Add(price);

        var source = SourceUrl!.Trim();
        var tracked = await db.AiProviders.SingleAsync(p => p.Id == Provider.Id);
        var hintChanged = !string.Equals(tracked.PricingUrl, source, StringComparison.Ordinal);
        if (hintChanged)
        {
            tracked.PricingUrl = source;
            tracked.UpdatedAt = DateTime.UtcNow;
            tracked.UpdatedById = User.GetUserId();
        }
        await db.SaveChangesAsync();
        TempData["Message"] = "Price added from the price check. It counts from today.";
        return Redirect($"/sysadmin/ai/providers/{id}/prices");
    }

    /// <summary>True when a new row would change nothing (same prices, hours and days).</summary>
    public static bool Same(AiPrice a, AiPrice b) =>
        a.Model == b.Model && a.InputPerM == b.InputPerM && a.CachedInputPerM == b.CachedInputPerM && a.OutputPerM == b.OutputPerM
        && a.OffPeakInputPerM == b.OffPeakInputPerM && a.OffPeakCachedPerM == b.OffPeakCachedPerM && a.OffPeakOutputPerM == b.OffPeakOutputPerM
        && string.Equals(a.PeakHoursUtc?.Replace(" ", ""), b.PeakHoursUtc?.Replace(" ", ""), StringComparison.OrdinalIgnoreCase)
        && string.Equals(a.PeakDays?.Replace(" ", ""), b.PeakDays?.Replace(" ", ""), StringComparison.OrdinalIgnoreCase);

    private async Task<bool> LoadAsync(int id)
    {
        var provider = await db.AiProviders.AsNoTracking().FirstOrDefaultAsync(p => p.Id == id);
        if (provider is null)
            return false;
        Provider = provider;
        Now = await AiPricing.FindAsync(db, provider.Id, provider.Model, DateTime.UtcNow);
        return true;
    }
}
