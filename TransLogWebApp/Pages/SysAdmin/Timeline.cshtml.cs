using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using TransLogWebApp.Ai;
using TransLogWebApp.Data;
using TransLogWebApp.Timeline;

namespace TransLogWebApp.Pages.SysAdmin;

/// <summary>
/// Part 8a: a plain check of the event timeline, for TransLog only, until the real timeline screens come (8c).
/// Pick a company and a vehicle to see its events (newest first), their items and the timeline's decisions.
/// "Rebuild timeline" throws away the vehicle's unlocked events and places all its items again.
/// Part 8b: "Ask AI" on a Review event runs event.match on its item and only shows the answer (nothing is changed).
/// </summary>
public class TimelineModel(AppDbContext db, TimelineBuilder builder, TimelineState state, EventMatcher matcher) : PageModel
{
    public const int EventLimit = 100;
    public const int LogLimit = 60;

    public record ItemRow(long MediaId, MediaKind Kind, string? What, string? Text, MatchMethod Method, DateTime CapturedAt);

    public record EventRow(
        long Id, string Type, bool IsMoment, EventStatus Status, DateTime? StartAt, TimeSource StartSource,
        DateTime? EndAt, TimeSource EndSource, DateTime FirstAt, DateTime LastAt, string? Place, double? Lat, double? Lng,
        string? ReviewReason, bool IsLocked, string Driver, List<ItemRow> Items);

    public record LogRow(DateTime At, EventLogAction Action, long? EventId, long? MediaId, string? Note, long? AiCallId);

    /// <summary>Part 8b: the answer of "Ask AI", for the event it was asked for.</summary>
    public MatchResult? Asked { get; private set; }

    public long? AskedEventId { get; private set; }

    /// <summary>Part 8b: the minimum confidence the timeline needs to use the AI's answer.</summary>
    public double MinConfidence { get; private set; } = SettingKeys.DefaultMatchMinConfidence;

    [BindProperty(SupportsGet = true)]
    public int? CompanyId { get; set; }

    [BindProperty(SupportsGet = true)]
    public int? VehicleId { get; set; }

    public TimelineState State => state;

    public int WaitingItems { get; private set; }

    public int OpenEvents { get; private set; }

    public int ReviewEvents { get; private set; }

    public int TotalEvents { get; private set; }

    public List<(int Id, string Name)> Companies { get; private set; } = [];

    public List<(int Id, string Name, int Events)> Vehicles { get; private set; } = [];

    public string? VehicleName { get; private set; }

    public List<EventRow> Events { get; private set; } = [];

    public List<LogRow> Log { get; private set; } = [];

    public async Task OnGetAsync()
    {
        WaitingItems = await db.Media.AsNoTracking().CountAsync(m => m.VehicleId != null && m.Status == MediaStatus.Analysed &&
                                                                     (m.Kind == MediaKind.Photo || m.Kind == MediaKind.Marker));
        OpenEvents = await db.Events.AsNoTracking().CountAsync(e => e.Status == EventStatus.Open);
        ReviewEvents = await db.Events.AsNoTracking().CountAsync(e => e.Status == EventStatus.Review);
        TotalEvents = await db.Events.AsNoTracking().CountAsync();

        Companies = (await db.Companies.AsNoTracking().OrderBy(c => c.Name).Select(c => new { c.Id, c.Name }).ToListAsync())
            .Select(c => (c.Id, c.Name)).ToList();
        if (CompanyId is not int companyId)
            return;

        Vehicles = (await db.Vehicles.AsNoTracking()
                .Where(v => v.CompanyId == companyId)
                .OrderBy(v => v.RegistrationNo)
                .Select(v => new { v.Id, v.RegistrationNo, Count = db.Events.Count(e => e.VehicleId == v.Id) })
                .ToListAsync())
            .Select(v => (v.Id, v.RegistrationNo, v.Count)).ToList();
        if (VehicleId is not int vehicleId || Vehicles.All(v => v.Id != vehicleId))
            return;
        VehicleName = Vehicles.First(v => v.Id == vehicleId).Name;

        var rows = await db.Events.AsNoTracking()
            .Where(e => e.VehicleId == vehicleId)
            .OrderByDescending(e => e.FirstAt).ThenByDescending(e => e.Id)
            .Take(EventLimit)
            .Select(e => new
            {
                e.Id,
                Type = e.EventType!.Name,
                e.EventType!.IsMoment,
                e.Status,
                e.StartAt,
                e.StartSource,
                e.EndAt,
                e.EndSource,
                e.FirstAt,
                e.LastAt,
                e.PlaceText,
                e.CentreLat,
                e.CentreLng,
                e.ReviewReason,
                e.IsLocked,
                Driver = e.Driver!.FullName,
                Items = e.Media
                    .OrderBy(l => l.Media!.CapturedAt)
                    .Select(l => new
                    {
                        l.MediaId,
                        l.Media!.Kind,
                        What = db.MediaAnalyses.Where(a => a.MediaId == l.MediaId && a.IsCurrent)
                            .Select(a => (a.DocType ?? a.Kind) + (a.TopEventHint != null ? " → " + a.TopEventHint : ""))
                            .FirstOrDefault(),
                        l.Media!.ContextText,
                        l.Method,
                        l.Media!.CapturedAt,
                    })
                    .ToList(),
            })
            .ToListAsync();

        Events = rows.Select(r => new EventRow(
            r.Id, r.Type, r.IsMoment, r.Status, r.StartAt, r.StartSource, r.EndAt, r.EndSource, r.FirstAt, r.LastAt,
            r.PlaceText, r.CentreLat, r.CentreLng, r.ReviewReason, r.IsLocked, r.Driver,
            r.Items.Select(i => new ItemRow(i.MediaId, i.Kind, i.What, i.ContextText, i.Method, i.CapturedAt)).ToList()))
            .ToList();

        Log = (await db.EventLogs.AsNoTracking()
                .Where(l => l.VehicleId == vehicleId)
                .OrderByDescending(l => l.Id)
                .Take(LogLimit)
                .Select(l => new { l.CreatedAt, l.Action, l.EventId, l.MediaId, l.Note, l.AiCallId })
                .ToListAsync())
            .Select(l => new LogRow(l.CreatedAt, l.Action, l.EventId, l.MediaId, l.Note, l.AiCallId)).ToList();
    }

    /// <summary>
    /// Part 8b: runs event.match on the item of a Review event and shows the answer. Nothing on the timeline changes
    /// (the call is logged and costed like any other). A late slip is matched at its own time, without its GPS.
    /// </summary>
    public async Task<IActionResult> OnPostAskAiAsync(int companyId, int vehicleId, long eventId, CancellationToken ct)
    {
        CompanyId = companyId;
        VehicleId = vehicleId;

        var ev = await db.Events.AsNoTracking()
            .Where(e => e.Id == eventId && e.VehicleId == vehicleId && e.CompanyId == companyId)
            .Select(e => new
            {
                e.Id,
                e.FirstAt,
                e.CentreLat,
                e.CentreLng,
                e.PlaceText,
                e.ReviewReason,
                MediaId = e.Media.OrderBy(l => l.Id).Select(l => (long?)l.MediaId).FirstOrDefault(),
            })
            .FirstOrDefaultAsync(ct);
        if (ev?.MediaId is not long mediaId)
        {
            TempData["Error"] = "That event or its item was not found.";
            return RedirectToPage(new { companyId, vehicleId });
        }

        var media = await db.Media.AsNoTracking().Where(m => m.Id == mediaId)
            .Select(m => new
            {
                m.CapturedAt,
                Kind = db.MediaAnalyses.Where(a => a.MediaId == m.Id && a.IsCurrent).Select(a => a.Kind).FirstOrDefault(),
                Own = db.MediaAnalyses.Where(a => a.MediaId == m.Id && a.IsCurrent).Select(a => a.EventTime).FirstOrDefault(),
            })
            .FirstAsync(ct);

        // A document whose own time is far from when it was photographed: matched at its own time, GPS left out.
        DateTime? docAt = media.Kind == "document" && media.Own is DateTime own
            ? DateTime.SpecifyKind(own.AddHours(-2), DateTimeKind.Utc)
            : null;
        var late = docAt is DateTime d && Math.Abs((d - media.CapturedAt).TotalMinutes) > TimelineBuilder.DocTimeGap.TotalMinutes;

        var request = new MatchRequest(
            mediaId, companyId, vehicleId,
            late ? docAt!.Value : ev.FirstAt,
            media.CapturedAt,
            late ? null : ev.CentreLat,
            late ? null : ev.CentreLng,
            late ? null : ev.PlaceText,
            ev.ReviewReason ?? "Asked by TransLog from the Timeline check page.",
            ExcludeEventId: ev.Id);

        MatchResult result;
        try
        {
            result = await matcher.MatchAsync(request, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            result = new MatchResult(false, MatchDecision.Unsure, null, null, null, null, AiFailure.Provider, ex.Message);
        }

        await OnGetAsync();
        MinConfidence = Math.Clamp(await db.GetDoubleSettingAsync(SettingKeys.MatchMinConfidence, SettingKeys.DefaultMatchMinConfidence), 0, 1);
        Asked = result;
        AskedEventId = ev.Id;
        return Page();
    }

    public async Task<IActionResult> OnPostRebuildAsync(int companyId, int vehicleId, CancellationToken ct)
    {
        var known = await db.Vehicles.AsNoTracking().AnyAsync(v => v.Id == vehicleId && v.CompanyId == companyId, ct);
        if (!known)
        {
            TempData["Error"] = "Vehicle not found.";
            return RedirectToPage(new { companyId });
        }

        await builder.RebuildVehicleAsync(vehicleId, ct);
        state.Wake();
        TempData["Message"] = "The timeline is being rebuilt. Refresh in a minute to see it.";
        return RedirectToPage(new { companyId, vehicleId });
    }

    public IActionResult OnPostWake()
    {
        state.Wake();
        TempData["Message"] = "The timeline worker was woken.";
        return RedirectToPage(new { CompanyId, VehicleId });
    }
}
