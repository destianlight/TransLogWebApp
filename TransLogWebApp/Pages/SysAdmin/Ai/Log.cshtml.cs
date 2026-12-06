using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using TransLogWebApp.Ai;
using TransLogWebApp.Data;

namespace TransLogWebApp.Pages.SysAdmin.Ai;

/// <summary>
/// Part 7a1: the AI log. One row per AI call (and per Test), newest first, with tokens, time and the cost in rand.
/// TransLog only: costs are never shown to a company.
/// </summary>
public class LogModel(AppDbContext db) : PageModel
{
    public const int PageSize = 100;

    public record Row(AiCall Call, string? Provider, string? Company);

    public record Total(int Calls, decimal Zar);

    public List<Row> Rows { get; private set; } = [];

    /// <summary>Every key that has calls, for the filter.</summary>
    public List<string> Keys { get; private set; } = [];

    public string? Key { get; private set; }

    public bool FailedOnly { get; private set; }

    public Total Today { get; private set; } = new(0, 0);

    public Total Month { get; private set; } = new(0, 0);

    public async Task OnGetAsync(string? key, bool failed = false)
    {
        Key = string.IsNullOrWhiteSpace(key) ? null : key.Trim();
        FailedOnly = failed;

        var today = Sast.Today();
        var dayStart = Sast.DayStartUtc(today);
        var monthStart = Sast.DayStartUtc(new DateOnly(today.Year, today.Month, 1));
        Today = await TotalAsync(dayStart);
        Month = await TotalAsync(monthStart);

        Keys = await db.AiCalls.AsNoTracking().Select(c => c.PromptKey).Distinct().OrderBy(k => k).ToListAsync();

        var q = db.AiCalls.AsNoTracking().AsQueryable();
        if (Key is not null)
            q = q.Where(c => c.PromptKey == Key);
        if (FailedOnly)
            q = q.Where(c => !c.Ok);
        var calls = await q.OrderByDescending(c => c.Id).Take(PageSize).ToListAsync();

        var providerIds = calls.Where(c => c.AiProviderId != null).Select(c => c.AiProviderId!.Value).Distinct().ToList();
        var providers = await db.AiProviders.AsNoTracking().Where(p => providerIds.Contains(p.Id)).ToDictionaryAsync(p => p.Id, p => p.Name);
        var companyIds = calls.Where(c => c.CompanyId != null).Select(c => c.CompanyId!.Value).Distinct().ToList();
        var companies = await db.Companies.AsNoTracking().Where(c => companyIds.Contains(c.Id)).ToDictionaryAsync(c => c.Id, c => c.Name);

        Rows = calls.Select(c => new Row(c,
            c.AiProviderId is int p ? providers.GetValueOrDefault(p) : null,
            c.CompanyId is int co ? companies.GetValueOrDefault(co) : null)).ToList();
    }

    private async Task<Total> TotalAsync(DateTime fromUtc)
    {
        var q = db.AiCalls.AsNoTracking().Where(c => c.At >= fromUtc);
        var count = await q.CountAsync();
        var zar = await q.SumAsync(c => c.CostZar ?? 0m);
        return new Total(count, zar);
    }
}
