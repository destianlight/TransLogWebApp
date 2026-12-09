using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.EntityFrameworkCore;
using TransLogWebApp.Ai;
using TransLogWebApp.Data;
using TransLogWebApp.Security;
using TransLogWebApp.Timeline;

namespace TransLogWebApp.Pages.Company;

/// <summary>
/// Part 8c: the office timeline. One feed, newest event at the top, for the whole company, one vehicle or one driver,
/// loaded 20 events at a time as you scroll, with a jump to a day. Between two events of the same truck a card shows
/// time, distance and average speed. Every office role can look; Owner, Admin and Manager can correct (confirm, type,
/// times, move an item, unlock). Every correction locks the event.
/// Part 8d: a Map tab (view=map) shows the same filter on a map: one day of the picked vehicle or driver with its GPS
/// line, or, with nothing picked, the latest event of every vehicle.
/// Part 9a: each event shows its company checks; "Missing checks" filters to events with one missing or unclear, and
/// Owner, Admin and Manager can mark a check done or not needed (that locks the event, like any correction).
/// </summary>
public class TimelineModel(AppDbContext db, TimelineFeed feed, TimelineEditor editor, TimelineMap maps) : PageModel
{
    [BindProperty(SupportsGet = true)]
    public int? VehicleId { get; set; }

    [BindProperty(SupportsGet = true)]
    public int? DriverId { get; set; }

    /// <summary>Only events that need review.</summary>
    [BindProperty(SupportsGet = true)]
    public bool Review { get; set; }

    /// <summary>Part 9a: only events with a company check missing or unclear (not sorted out by the office).</summary>
    [BindProperty(SupportsGet = true)]
    public bool Missing { get; set; }

    /// <summary>Jump to a day (South African time): the feed starts at the end of that day.</summary>
    [BindProperty(SupportsGet = true)]
    public DateOnly? Day { get; set; }

    /// <summary>Part 8d: "map" shows the map tab; anything else the feed.</summary>
    [BindProperty(SupportsGet = true, Name = "view")]
    public string? Tab { get; set; }

    public bool IsMap => string.Equals(Tab, "map", StringComparison.OrdinalIgnoreCase);

    public TimelineBatchView Batch { get; private set; } = null!;

    /// <summary>Part 8d: the map tab.</summary>
    public TimelineMapView? Map { get; private set; }

    /// <summary>Part 8d: the day the map shows (today when none was picked).</summary>
    public DateOnly MapDay => Day ?? Sast.Today();

    public List<SelectListItem> Vehicles { get; private set; } = [];

    public List<SelectListItem> Drivers { get; private set; } = [];

    public int ReviewCount { get; private set; }

    /// <summary>Part 9a: events with a missing or unclear check.</summary>
    public int MissingCount { get; private set; }

    public string? Who { get; private set; }

    public bool CanEdit => User.IsInRole(Roles.Owner) || User.IsInRole(Roles.Admin) || User.IsInRole(Roles.Manager);

    public async Task<IActionResult> OnGetAsync(CancellationToken ct)
    {
        if (User.GetCompanyId() is not int companyId)
            return NotFound();
        if (VehicleId is not null)
            DriverId = null; // one at a time

        Vehicles = await db.Vehicles.AsNoTracking()
            .Where(v => v.CompanyId == companyId)
            .OrderBy(v => v.RegistrationNo)
            .Select(v => new SelectListItem(v.RegistrationNo, v.Id.ToString()))
            .ToListAsync(ct);
        Drivers = await db.Events.AsNoTracking()
            .Where(e => e.CompanyId == companyId)
            .Select(e => new { e.DriverId, e.Driver!.FullName })
            .Distinct()
            .OrderBy(d => d.FullName)
            .Select(d => new SelectListItem(d.FullName, d.DriverId.ToString()))
            .ToListAsync(ct);
        Who = VehicleId is int v ? Vehicles.FirstOrDefault(x => x.Value == v.ToString())?.Text
            : DriverId is int d ? Drivers.FirstOrDefault(x => x.Value == d.ToString())?.Text
            : null;

        ReviewCount = await db.Events.AsNoTracking().CountAsync(e => e.CompanyId == companyId && e.Status == EventStatus.Review, ct);
        MissingCount = await db.Events.AsNoTracking().CountAsync(e => e.CompanyId == companyId && e.ChecksMissing > 0, ct);

        if (IsMap)
        {
            var q = ReturnQuery();
            string Link(long id, DateOnly day) => $"/company/timeline?{(q.Length > 0 ? q + "&" : "")}day={day:yyyy-MM-dd}#ev-{id}";
            Map = VehicleId is null && DriverId is null && !Review
                ? await maps.LatestAsync(companyId, Link, ct)
                : await maps.DayAsync(companyId, VehicleId, DriverId, Review, MapDay, office: true, Link, ct);
            return Page();
        }

        var batch = await feed.LoadAsync(new FeedQuery(companyId, VehicleId, DriverId, Review, null, Day, MissingOnly: Missing), ct);
        Batch = MakeView(batch, null);
        return Page();
    }

    /// <summary>The next batch, as HTML for the scrolling feed.</summary>
    public async Task<IActionResult> OnGetMoreAsync(string? cursor, string? prev, CancellationToken ct)
    {
        if (User.GetCompanyId() is not int companyId)
            return NotFound();
        if (VehicleId is not null)
            DriverId = null;
        Response.Headers.CacheControl = "no-store";
        var batch = await feed.LoadAsync(new FeedQuery(companyId, VehicleId, DriverId, Review, cursor, null, MissingOnly: Missing), ct);
        return Partial("_TimelineBatch", MakeView(batch, Sast.ParseDay(prev)));
    }

    /// <summary>The correction panel of one event, as HTML.</summary>
    public async Task<IActionResult> OnGetEditAsync(long id, CancellationToken ct)
    {
        if (User.GetCompanyId() is not int companyId)
            return NotFound();
        if (!CanEdit)
            return Forbid();
        Response.Headers.CacheControl = "no-store";

        var e = await db.Events.AsNoTracking()
            .Where(x => x.Id == id && x.CompanyId == companyId)
            .Select(x => new
            {
                x.Id,
                x.EventTypeId,
                x.EventType!.IsMoment,
                x.StartAt,
                x.EndAt,
                x.FirstAt,
                x.IsLocked,
                x.ConfirmedAt,
                Items = x.Media
                    .Where(l => l.Media!.Kind != MediaKind.Marker)
                    .Select(l => new
                    {
                        l.MediaId,
                        At = l.Media!.TimelineAt ?? l.Media!.CapturedAt,
                        What = db.MediaAnalyses.Where(a => a.MediaId == l.MediaId && a.IsCurrent)
                            .Select(a => a.DocType ?? a.Summary).FirstOrDefault(),
                    })
                    .ToList(),
            })
            .FirstOrDefaultAsync(ct);
        if (e is null)
            return NotFound();

        var items = e.Items.OrderBy(i => i.At)
            .Select(i => (i.MediaId, $"{TimelineText.Time(i.At)} · {Short(i.What ?? $"item {i.MediaId}", 40)}"))
            .ToList();
        var view = new TimelineEditView(
            e.Id, e.EventTypeId, e.IsMoment, e.StartAt ?? e.FirstAt, e.EndAt, e.IsLocked, e.ConfirmedAt is not null,
            await editor.TypesAsync(companyId), await editor.TargetsAsync(companyId, e.Id, ct), items, ReturnQuery());
        return Partial("_TimelineEdit", view);
    }

    public Task<IActionResult> OnPostConfirmAsync(long eventId, CancellationToken ct) =>
        EditAsync(eventId, (companyId, userId, name) => editor.ConfirmAsync(companyId, eventId, userId, name, ct), "Confirmed.");

    public Task<IActionResult> OnPostTypeAsync(long eventId, int typeId, CancellationToken ct) =>
        EditAsync(eventId, (companyId, userId, name) => editor.ChangeTypeAsync(companyId, eventId, typeId, userId, name, ct), "Type saved.");

    public Task<IActionResult> OnPostTimesAsync(long eventId, DateTime? start, DateTime? end, CancellationToken ct) =>
        EditAsync(eventId, (companyId, userId, name) => editor.SetTimesAsync(companyId, eventId, start, end, userId, name, ct), "Times saved.");

    public async Task<IActionResult> OnPostMoveAsync(long eventId, long mediaId, string? targetId, int? newTypeId, CancellationToken ct)
    {
        long? target = long.TryParse(targetId, out var t) ? t : null;
        var go = await EditAsync(target ?? eventId,
            (companyId, userId, name) => editor.MoveAsync(companyId, eventId, mediaId, target, newTypeId, userId, name, ct),
            target is null ? "Item moved to a new event." : "Item moved.");
        // A new event: find it to jump to it.
        if (target is null && User.GetCompanyId() is int cid && TempData.Peek("Error") is null)
        {
            var made = await db.EventMedia.AsNoTracking()
                .Where(l => l.MediaId == mediaId && l.Event!.CompanyId == cid)
                .Select(l => new { l.EventId, FirstAt = l.Event!.StartAt ?? l.Event!.FirstAt })
                .FirstOrDefaultAsync(ct);
            if (made is not null)
                return Redirect(ReturnUrl(made.EventId, made.FirstAt));
        }
        return go;
    }

    /// <summary>Part 9a: "Mark done", "Not needed" or "Undo" on one company check of an event.</summary>
    public Task<IActionResult> OnPostCheckAsync(long eventId, long eventCheckId, string? mark, string? note, CancellationToken ct) =>
        EditAsync(eventId, (companyId, userId, name) => editor.MarkCheckAsync(companyId, eventId, eventCheckId, mark, note, userId, name, ct),
            mark switch { "done" => "Marked done.", "notneeded" => "Marked not needed.", _ => "Mark taken off." });

    public Task<IActionResult> OnPostUnlockAsync(long eventId, CancellationToken ct) =>
        EditAsync(eventId, (companyId, userId, name) => editor.UnlockAsync(companyId, eventId, userId, name, ct),
            "Unlocked. The timeline places its items again in a moment.");

    // ---- Helpers ----

    private async Task<IActionResult> EditAsync(long jumpTo, Func<int, int, string, Task<string?>> action, string done)
    {
        if (User.GetCompanyId() is not int companyId || User.GetUserId() is not int userId)
            return NotFound();
        if (!CanEdit)
            return Forbid();
        if (VehicleId is not null)
            DriverId = null;

        var at = await db.Events.AsNoTracking().Where(e => e.Id == jumpTo && e.CompanyId == companyId)
            .Select(e => (DateTime?)(e.StartAt ?? e.FirstAt)).FirstOrDefaultAsync();
        var error = await action(companyId, userId, User.GetFullName());
        if (error is null)
            TempData["Message"] = done;
        else
            TempData["Error"] = error;

        // The event may have moved in time (times changed): look again.
        var after = await db.Events.AsNoTracking().Where(e => e.Id == jumpTo && e.CompanyId == companyId)
            .Select(e => (DateTime?)(e.StartAt ?? e.FirstAt)).FirstOrDefaultAsync();
        return Redirect(ReturnUrl(jumpTo, after ?? at));
    }

    private string ReturnUrl(long eventId, DateTime? at)
    {
        var url = $"/company/timeline?{ReturnQuery()}";
        if (at is DateTime t)
            url += $"&day={TimelineText.Day(t):yyyy-MM-dd}";
        return url + $"#ev-{eventId}";
    }

    /// <summary>The filters as a query string (no day, no view), for links back to this page.</summary>
    public string ReturnQuery()
    {
        var parts = new List<string>();
        if (VehicleId is int v)
            parts.Add($"vehicleId={v}");
        else if (DriverId is int d)
            parts.Add($"driverId={d}");
        if (Review)
            parts.Add("review=true");
        if (Missing)
            parts.Add("missing=true");
        return string.Join("&", parts);
    }

    private TimelineBatchView MakeView(FeedBatch batch, DateOnly? prevDay)
    {
        var q = ReturnQuery();
        return new TimelineBatchView(batch, Office: true, CanEdit, $"/company/timeline?handler=More{(q.Length > 0 ? "&" + q : "")}",
            $"/company/timeline?handler=Edit{(q.Length > 0 ? "&" + q : "")}", prevDay,
            $"/company/timeline?handler=Check{(q.Length > 0 ? "&" + q : "")}");
    }

    private static string Short(string text, int max) => text.Length <= max ? text : text[..max] + "…";
}
