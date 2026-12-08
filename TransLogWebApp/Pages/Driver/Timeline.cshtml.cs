using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using TransLogWebApp.Ai;
using TransLogWebApp.Security;
using TransLogWebApp.Timeline;

namespace TransLogWebApp.Pages.Driver;

/// <summary>
/// Part 8c: the driver's own timeline, read-only and online only (not part of the offline app). Only the events he
/// started, with his own photos, the documents read from them, and the time and distance between stops. No AI
/// confidence, review flags or checks.
/// </summary>
public class TimelineModel(TimelineFeed feed) : PageModel
{
    [BindProperty(SupportsGet = true)]
    public DateOnly? Day { get; set; }

    public TimelineBatchView Batch { get; private set; } = null!;

    public async Task<IActionResult> OnGetAsync(CancellationToken ct)
    {
        if (User.GetCompanyId() is not int companyId || User.GetUserId() is not int me)
            return NotFound();
        Response.Headers.CacheControl = "no-store";
        var batch = await feed.LoadAsync(new FeedQuery(companyId, null, me, false, null, Day, ForDriver: true), ct);
        Batch = MakeView(batch, null);
        return Page();
    }

    public async Task<IActionResult> OnGetMoreAsync(string? cursor, string? prev, CancellationToken ct)
    {
        if (User.GetCompanyId() is not int companyId || User.GetUserId() is not int me)
            return NotFound();
        Response.Headers.CacheControl = "no-store";
        var batch = await feed.LoadAsync(new FeedQuery(companyId, null, me, false, cursor, null, ForDriver: true), ct);
        return Partial("_TimelineBatch", MakeView(batch, Sast.ParseDay(prev)));
    }

    private static TimelineBatchView MakeView(FeedBatch batch, DateOnly? prevDay) =>
        new(batch, Office: false, CanEdit: false, "/driver/timeline?handler=More", "", prevDay);
}
