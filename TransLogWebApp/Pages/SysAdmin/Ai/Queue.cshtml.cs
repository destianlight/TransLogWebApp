using System.Globalization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using TransLogWebApp.Ai;
using TransLogWebApp.Data;

namespace TransLogWebApp.Pages.SysAdmin.Ai;

/// <summary>
/// Part 7a3: the AI queue. The "AI on" switch, what the worker is doing (paused, busy), the photos waiting and failed
/// (with Run again), the latest results and what the AI costs per photo, per day and per company. TransLog only:
/// costs are never shown to a company.
/// </summary>
public class QueueModel(AppDbContext db, AiQueue queue, AiQueueState state) : PageModel
{
    public const int ListSize = 50;

    public record JobRow(MediaJob Job, string? Company);

    public record DoneRow(MediaAnalysis Analysis, string? Company, bool HasDocument);

    /// <summary>Photos and cost over a period (only analyses that are counted: every run costs, so all runs count).</summary>
    public record CostLine(string Label, int Photos, decimal Zar)
    {
        public decimal PerPhoto => Photos == 0 ? 0 : Zar / Photos;
    }

    public bool On { get; private set; }

    public DateTime? StartAt { get; private set; }

    public AiQueueState State => state;

    public int Waiting { get; private set; }

    public int WaitingLater { get; private set; }

    public int Running { get; private set; }

    public int Failed { get; private set; }

    public int DoneToday { get; private set; }

    public List<JobRow> FailedJobs { get; private set; } = [];

    public List<JobRow> WaitingJobs { get; private set; } = [];

    public List<DoneRow> Recent { get; private set; } = [];

    public CostLine Today { get; private set; } = new("Today", 0, 0);

    public CostLine Month { get; private set; } = new("This month", 0, 0);

    public List<CostLine> Days { get; private set; } = [];

    public List<CostLine> Companies { get; private set; } = [];

    public List<(int Id, string Name)> CompanyList { get; private set; } = [];

    /// <summary>For the "Queue older photos" date box.</summary>
    public string DefaultFrom { get; private set; } = "";

    public async Task OnGetAsync()
    {
        On = await queue.IsOnAsync();
        StartAt = await queue.StartAtAsync();
        var now = DateTime.UtcNow;
        var today = Sast.Today();
        DefaultFrom = today.AddDays(-7).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        var jobs = db.MediaJobs.AsNoTracking().Where(j => j.JobType == MediaJobType.Analyse);
        Waiting = await jobs.CountAsync(j => j.State == MediaJobState.Waiting && (j.NextTryAt == null || j.NextTryAt <= now));
        WaitingLater = await jobs.CountAsync(j => j.State == MediaJobState.Waiting && j.NextTryAt > now);
        Running = await jobs.CountAsync(j => j.State == MediaJobState.Running);
        Failed = await jobs.CountAsync(j => j.State == MediaJobState.Failed);
        var dayStart = Sast.DayStartUtc(today);
        DoneToday = await jobs.CountAsync(j => j.State == MediaJobState.Done && j.FinishedAt >= dayStart);

        var companies = await db.Companies.AsNoTracking().OrderBy(c => c.Name).Select(c => new { c.Id, c.Name }).ToListAsync();
        var names = companies.ToDictionary(c => c.Id, c => c.Name);
        CompanyList = companies.Select(c => (c.Id, c.Name)).ToList();

        FailedJobs = (await jobs.Where(j => j.State == MediaJobState.Failed || j.State == MediaJobState.Skipped)
                .OrderByDescending(j => j.FinishedAt).Take(ListSize).ToListAsync())
            .Select(j => new JobRow(j, names.GetValueOrDefault(j.CompanyId))).ToList();
        WaitingJobs = (await jobs.Where(j => j.State == MediaJobState.Waiting || j.State == MediaJobState.Running)
                .OrderBy(j => j.CapturedAt).ThenBy(j => j.Id).Take(ListSize).ToListAsync())
            .Select(j => new JobRow(j, names.GetValueOrDefault(j.CompanyId))).ToList();
        var recentAnalyses = await db.MediaAnalyses.AsNoTracking()
            .OrderByDescending(a => a.Id).Take(20).ToListAsync();
        var recentIds = recentAnalyses.Select(a => a.Id).ToList();
        var documentAnalysisIds = (await db.Documents.AsNoTracking()
            .Where(d => recentIds.Contains(d.MediaAnalysisId))
            .Select(d => d.MediaAnalysisId).Distinct().ToListAsync()).ToHashSet();
        Recent = recentAnalyses
            .Select(a => new DoneRow(a, names.GetValueOrDefault(a.CompanyId), documentAnalysisIds.Contains(a.Id))).ToList();

        // Costs: the analyses of the last 31 days (and this month), added up here.
        var monthStart = Sast.DayStartUtc(new DateOnly(today.Year, today.Month, 1));
        var since = Sast.DayStartUtc(today.AddDays(-30));
        var from = since < monthStart ? since : monthStart;
        var runs = await db.MediaAnalyses.AsNoTracking().Where(a => a.CreatedAt >= from)
            .Select(a => new { a.CreatedAt, a.CompanyId, Zar = a.CostZar ?? 0m })
            .ToListAsync();

        var todayRuns = runs.Where(r => r.CreatedAt >= dayStart).ToList();
        Today = new("Today", todayRuns.Count, todayRuns.Sum(r => r.Zar));
        var monthRuns = runs.Where(r => r.CreatedAt >= monthStart).ToList();
        Month = new("This month", monthRuns.Count, monthRuns.Sum(r => r.Zar));
        Days = runs.Where(r => r.CreatedAt >= since)
            .GroupBy(r => DateOnly.FromDateTime(Sast.FromUtc(r.CreatedAt)))
            .OrderByDescending(g => g.Key)
            .Select(g => new CostLine(g.Key.ToString("yyyy-MM-dd ddd", CultureInfo.InvariantCulture), g.Count(), g.Sum(r => r.Zar)))
            .ToList();
        Companies = monthRuns.GroupBy(r => r.CompanyId)
            .Select(g => new CostLine(names.GetValueOrDefault(g.Key) ?? $"Company {g.Key}", g.Count(), g.Sum(r => r.Zar)))
            .OrderByDescending(c => c.Zar)
            .ToList();
    }

    public async Task<IActionResult> OnPostSwitchAsync(bool on)
    {
        await queue.SetOnAsync(on);
        TempData["Message"] = on
            ? "The AI is on: new photos are analysed from now."
            : "The AI is off: no new photos are queued. Photos already waiting stay in the queue until it is on again.";
        return RedirectToPage();
    }

    public IActionResult OnPostResume()
    {
        state.Resume();
        TempData["Message"] = "The queue carries on now.";
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostRunAgainAsync(long jobId)
    {
        var count = await queue.RunAgainAsync([jobId]);
        TempData["Message"] = count > 0 ? "Back in the queue." : "That photo is being analysed right now; try again in a moment.";
        return RedirectToPage();
    }

    /// <summary>Run again for a media number (from the Recent list: a new analysis replaces the current one).</summary>
    public async Task<IActionResult> OnPostRunMediaAgainAsync(long mediaId)
    {
        var ids = await db.MediaJobs.Where(j => j.MediaId == mediaId && j.JobType == MediaJobType.Analyse).Select(j => j.Id).ToListAsync();
        var count = await queue.RunAgainAsync(ids);
        TempData["Message"] = count > 0 ? $"Media {mediaId} is back in the queue." : $"Media {mediaId} could not be queued again.";
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostRunFailedAgainAsync()
    {
        var ids = await db.MediaJobs.Where(j => j.JobType == MediaJobType.Analyse && j.State == MediaJobState.Failed)
            .Select(j => j.Id).ToListAsync();
        var count = await queue.RunAgainAsync(ids);
        TempData["Message"] = $"{count} failed photo(s) back in the queue.";
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostQueueOlderAsync(string? from, int? companyId, CancellationToken ct)
    {
        if (Sast.ParseDay(from) is not DateOnly day)
        {
            TempData["Error"] = "Choose the date to start from.";
            return RedirectToPage();
        }
        var count = await queue.QueueOlderAsync(Sast.DayStartUtc(day), companyId, ct);
        TempData["Message"] = count == 0
            ? "No photos without a job from that date."
            : $"{count} photo(s) queued{(count == AiQueue.MaxQueueOlder ? " (the most at once; tap again for more)" : "")}.";
        return RedirectToPage();
    }
}
