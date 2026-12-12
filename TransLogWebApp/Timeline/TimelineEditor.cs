using Microsoft.EntityFrameworkCore;
using TransLogWebApp.Ai;
using TransLogWebApp.Data;

namespace TransLogWebApp.Timeline;

/// <summary>Part 8c: a target event offered when moving an item.</summary>
public sealed record MoveTarget(long Id, string Text);

/// <summary>
/// Part 8c: office corrections on the timeline. Every correction locks the event (the timeline leaves it alone, also on a
/// rebuild). Correcting an open event closes it; correcting a Review event resolves it. Unlock gives the event back to the
/// timeline: its part of the vehicle's timeline is rebuilt from the event's start.
/// Only Owner, Admin and Manager may correct (checked by the page).
/// </summary>
public class TimelineEditor(AppDbContext db, TimelineBuilder builder, TimelineState state, EventChecker checker)
{
    /// <summary>How far from the item's time other events are offered as a target for "Move item".</summary>
    public static readonly TimeSpan MoveWindow = TimeSpan.FromHours(48);

    public const int MaxTargets = 30;

    public async Task<Event?> FindAsync(int companyId, long eventId, CancellationToken ct) =>
        await db.Events.FirstOrDefaultAsync(e => e.Id == eventId && e.CompanyId == companyId, ct);

    /// <summary>Event types the company may use, for the type pickers.</summary>
    public Task<List<EventType>> TypesAsync(int companyId) => AiPromptText.EventTypesForAsync(db, companyId);

    public async Task<string?> ConfirmAsync(int companyId, long eventId, int userId, string userName, CancellationToken ct)
    {
        if (await FindAsync(companyId, eventId, ct) is not Event e)
            return "That event was not found.";
        var now = DateTime.UtcNow;
        Lock(e, userId, userName, "Confirmed.");
        e.ConfirmedAt = now;
        e.ConfirmedByUserId = userId;
        await db.SaveChangesAsync(ct);

        // Part 11a1: if the office is happy, the office is happy: every check not met is marked done by the confirm.
        // The checks are worked out first (closing an open event turns "waiting" into "missing"), then marked.
        await checker.CheckAsync(new[] { e.Id }, ct);
        var open = await db.EventChecks
            .Where(r => r.EventId == e.Id && r.Office == EventCheckOffice.None && r.Status != EventCheckStatus.Met)
            .ToListAsync(ct);
        foreach (var row in open)
        {
            row.Office = EventCheckOffice.Done;
            row.OfficeNote = "Confirmed";
            row.OfficeByUserId = userId;
            row.OfficeAt = now;
        }
        if (open.Count > 0)
            Log(e, $"{open.Count} open {(open.Count == 1 ? "check" : "checks")} marked done by the confirm. By {userName}.");
        await SaveAsync(ct, e.Id);
        return null;
    }

    public async Task<string?> ChangeTypeAsync(int companyId, long eventId, int typeId, int userId, string userName, CancellationToken ct)
    {
        if (await FindAsync(companyId, eventId, ct) is not Event e)
            return "That event was not found.";
        var types = await TypesAsync(companyId);
        if (types.FirstOrDefault(t => t.Id == typeId) is not EventType type)
            return "Pick an event type from the list.";
        var old = await db.EventTypes.AsNoTracking().Where(t => t.Id == e.EventTypeId).Select(t => t.Name).FirstOrDefaultAsync(ct);
        if (e.EventTypeId != typeId)
        {
            e.EventTypeId = typeId;
            // A moment has one time.
            if (type.IsMoment && e.StartAt is DateTime start)
            {
                e.EndAt = start;
                e.EndSource = e.StartSource;
            }
        }
        Lock(e, userId, userName, $"Type {old} changed to {type.Name}.");
        await SaveAsync(ct, e.Id);
        return null;
    }

    /// <summary>Start and end in South African time as typed (empty = not known). A moment uses the start only.</summary>
    public async Task<string?> SetTimesAsync(int companyId, long eventId, DateTime? startSa, DateTime? endSa, int userId, string userName,
        CancellationToken ct)
    {
        if (await FindAsync(companyId, eventId, ct) is not Event e)
            return "That event was not found.";
        var moment = await db.EventTypes.AsNoTracking().Where(t => t.Id == e.EventTypeId).Select(t => t.IsMoment).FirstOrDefaultAsync(ct);

        DateTime? start = startSa is DateTime s ? Utc(s) : null;
        DateTime? end = moment ? start : endSa is DateTime x ? Utc(x) : null;
        if (start is DateTime a && end is DateTime b && b < a)
            return "The end cannot be before the start.";
        if (start > DateTime.UtcNow.AddMinutes(5) || end > DateTime.UtcNow.AddMinutes(5))
            return "A time cannot be in the future.";

        e.StartAt = start;
        e.StartSource = start is null ? TimeSource.None : TimeSource.Office;
        e.EndAt = end;
        e.EndSource = end is null ? TimeSource.None : TimeSource.Office;
        Lock(e, userId, userName, $"Times set: {Show(start)} to {Show(end)}.");
        await SaveAsync(ct, e.Id);
        return null;
    }

    /// <summary>Events an item of this event may be moved to: the same vehicle, within <see cref="MoveWindow"/> of the event, nearest first.</summary>
    public async Task<List<MoveTarget>> TargetsAsync(int companyId, long eventId, CancellationToken ct)
    {
        var e = await db.Events.AsNoTracking().FirstOrDefaultAsync(x => x.Id == eventId && x.CompanyId == companyId, ct);
        if (e is null)
            return [];
        var at = e.FirstAt;
        var from = e.FirstAt - MoveWindow;
        var to = e.LastAt + MoveWindow;
        var rows = await db.Events.AsNoTracking()
            .Where(x => x.VehicleId == e.VehicleId && x.Id != e.Id && x.LastAt >= from && x.FirstAt <= to)
            .Select(x => new { x.Id, x.FirstAt, x.StartAt, x.Status, Type = x.EventType!.Name, x.PlaceText })
            .ToListAsync(ct);
        return rows
            .OrderBy(x => Math.Abs((x.FirstAt - at).TotalMinutes))
            .Take(MaxTargets)
            .OrderByDescending(x => x.FirstAt)
            .Select(x => new MoveTarget(x.Id,
                $"{x.Type} · {Sast.FromUtc(x.StartAt ?? x.FirstAt):d MMM HH:mm}{(x.Status == EventStatus.Review ? " · review" : "")}" +
                (string.IsNullOrWhiteSpace(x.PlaceText) ? "" : $" · {Short(x.PlaceText, 40)}")))
            .ToList();
    }

    /// <summary>
    /// Moves one item from its event to another event of the same vehicle (targetId), or to a new event of the given type
    /// (targetId empty). The target is locked; the old event keeps its lock state and is removed when it is left empty.
    /// The item's documents and readings go with it (they hang on the item).
    /// </summary>
    public async Task<string?> MoveAsync(int companyId, long eventId, long mediaId, long? targetId, int? newTypeId, int userId,
        string userName, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);

        if (await FindAsync(companyId, eventId, ct) is not Event source)
            return "That event was not found.";
        var link = await db.EventMedia.FirstOrDefaultAsync(l => l.EventId == source.Id && l.MediaId == mediaId, ct);
        if (link is null)
            return "That item is no longer in this event.";

        var media = await db.Media.AsNoTracking().Where(m => m.Id == mediaId)
            .Select(m => new { m.Id, m.DriverId, At = m.TimelineAt ?? m.CapturedAt, m.CapturedLat, m.CapturedLng, m.GpsAccuracy, m.CaptureGpsFixId })
            .FirstAsync(ct);

        Event target;
        if (targetId is long tid)
        {
            if (tid == source.Id)
                return "Pick another event.";
            var t = await db.Events.FirstOrDefaultAsync(x => x.Id == tid && x.CompanyId == companyId && x.VehicleId == source.VehicleId, ct);
            if (t is null)
                return "The event to move to was not found (it must be on the same vehicle).";
            target = t;
        }
        else
        {
            var types = await TypesAsync(companyId);
            if (types.FirstOrDefault(x => x.Id == newTypeId) is not EventType type)
                return "Pick the type for the new event.";
            var now = DateTime.UtcNow;
            target = new Event
            {
                CompanyId = source.CompanyId,
                VehicleId = source.VehicleId,
                DriverId = media.DriverId,
                EventTypeId = type.Id,
                Status = EventStatus.Closed,
                StartAt = media.At,
                StartSource = TimeSource.Media,
                EndAt = media.At,
                EndSource = TimeSource.Media,
                FirstAt = media.At,
                LastAt = media.At,
                CreatedAt = now,
                UpdatedAt = now,
            };
            db.Events.Add(target);
        }

        // Removed first: a media item is in one event only (unique), so the new link waits for the old one to go.
        db.EventMedia.Remove(link);
        await db.SaveChangesAsync(ct);
        db.EventMedia.Add(new EventMedia { Event = target, MediaId = mediaId, Method = MatchMethod.Office, LinkedAt = DateTime.UtcNow });
        await db.SaveChangesAsync(ct);

        // The item's place on the timeline is its own time (a rebuild after an unlock starts from there).
        await db.Media.Where(m => m.Id == mediaId)
            .ExecuteUpdateAsync(s => s.SetProperty(m => m.TimelineAt, (DateTime?)media.At), ct);

        var left = await RefreshAsync(source, ct);
        await RefreshAsync(target, ct);
        Lock(target, userId, userName, $"Item {mediaId} moved here from event #{source.Id}.", mediaId);
        Log(source, $"Item {mediaId} moved to event #{target.Id} by {userName}." +
                    (left ? "" : " The event was left empty and removed."), mediaId, left);
        if (!left)
            db.Events.Remove(source);

        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        await checker.CheckAsync(left ? new[] { source.Id, target.Id } : new[] { target.Id }, ct);
        state.Wake();
        return null;
    }

    /// <summary>
    /// Part 9a: the office sorts out a company check on an event: "done" (it was met), "notneeded" (it does not apply here,
    /// a reason is required) or "undo" (back to what the photos show). Locks the event, so the mark survives rebuilds.
    /// </summary>
    public async Task<string?> MarkCheckAsync(int companyId, long eventId, long eventCheckId, string? mark, string? note, int userId,
        string userName, CancellationToken ct)
    {
        if (await FindAsync(companyId, eventId, ct) is not Event e)
            return "That event was not found.";
        var row = await db.EventChecks.Include(r => r.CompanyCheck)
            .FirstOrDefaultAsync(r => r.Id == eventCheckId && r.EventId == e.Id, ct);
        if (row is null)
            return "That check is no longer on this event.";
        var text = string.Join(' ', (note ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (text.Length > EventCheck.MaxNote)
            text = text[..EventCheck.MaxNote];
        var label = row.CompanyCheck?.Question ?? $"check {row.CompanyCheckId}";

        switch (mark)
        {
            case "done":
                row.Office = EventCheckOffice.Done;
                break;
            case "notneeded":
                if (text.Length == 0)
                    return "Type why it is not needed.";
                row.Office = EventCheckOffice.NotNeeded;
                break;
            case "undo":
                row.Office = EventCheckOffice.None;
                text = "";
                break;
            default:
                return "Pick Mark done or Not needed.";
        }
        row.OfficeNote = text.Length == 0 ? null : text;
        row.OfficeByUserId = row.Office == EventCheckOffice.None ? null : userId;
        row.OfficeAt = row.Office == EventCheckOffice.None ? null : DateTime.UtcNow;

        var what = row.Office switch
        {
            EventCheckOffice.Done => "marked done",
            EventCheckOffice.NotNeeded => $"marked not needed ({text})",
            _ => "mark taken off",
        };
        Lock(e, userId, userName, $"Check \"{label}\" {what}.");
        await SaveAsync(ct, e.Id);
        return null;
    }

    /// <summary>Gives the event back to the timeline: unlocked, and the vehicle's timeline rebuilt from its start.</summary>
    public async Task<string?> UnlockAsync(int companyId, long eventId, int userId, string userName, CancellationToken ct)
    {
        if (await FindAsync(companyId, eventId, ct) is not Event e)
            return "That event was not found.";
        if (!e.IsLocked)
            return null;
        e.IsLocked = false;
        e.ConfirmedAt = null;
        e.ConfirmedByUserId = null;
        e.UpdatedAt = DateTime.UtcNow;
        Log(e, $"Unlocked by {userName}: the timeline takes it back.");
        await db.SaveChangesAsync(ct);

        var from = e.StartAt is DateTime s && s < e.FirstAt ? s : e.FirstAt;
        await builder.RebuildVehicleFromAsync(e.VehicleId, from, $"Event #{e.Id} unlocked by the office.", ct);
        state.Wake();
        return null;
    }

    // ---- Helpers ----

    /// <summary>Locks the event: an open one is closed, a Review one resolved.</summary>
    private void Lock(Event e, int userId, string userName, string note, long? mediaId = null)
    {
        var extra = "";
        if (e.Status == EventStatus.Open)
        {
            e.Status = EventStatus.Closed;
            if (e.EndAt is null)
            {
                e.EndAt = e.LastAt;
                e.EndSource = TimeSource.Media;
            }
            extra = " Closed (it was open).";
        }
        else if (e.Status == EventStatus.Review)
        {
            e.Status = EventStatus.Closed;
            extra = string.IsNullOrWhiteSpace(e.ReviewReason) ? " Review done." : $" Review done (it said: {e.ReviewReason})";
            e.ReviewReason = null;
        }
        e.IsLocked = true;
        e.UpdatedAt = DateTime.UtcNow;
        Log(e, $"{note} By {userName}.{extra}", mediaId);
    }

    private void Log(Event e, string note, long? mediaId = null, bool linkEvent = true) =>
        db.EventLogs.Add(new EventLog
        {
            CompanyId = e.CompanyId,
            VehicleId = e.VehicleId,
            Event = linkEvent ? e : null,
            MediaId = mediaId,
            Action = EventLogAction.Office,
            Note = note.Length <= EventLog.MaxNote ? note : note[..EventLog.MaxNote],
            CreatedAt = DateTime.UtcNow,
        });

    /// <summary>
    /// Works out the event's first and last item time, centre and place again from its items. False = it has no items left.
    /// Start and end that came from its items follow; times from the GPS log, a marker or the office stay (but never cut an item off).
    /// </summary>
    private async Task<bool> RefreshAsync(Event e, CancellationToken ct)
    {
        var items = await db.EventMedia.AsNoTracking()
            .Where(l => l.EventId == e.Id)
            .Select(l => new
            {
                At = l.Media!.TimelineAt ?? l.Media!.CapturedAt,
                l.Media!.CapturedLat,
                l.Media!.CapturedLng,
                l.Media!.GpsAccuracy,
                Place = db.GpsFixAddresses
                    .Where(a => a.GpsFixId == l.Media!.CaptureGpsFixId && a.Status == GpsAddressStatus.Found)
                    .Select(a => a.Address).FirstOrDefault(),
            })
            .ToListAsync(ct);
        if (items.Count == 0)
            return false;

        e.FirstAt = items.Min(i => i.At);
        e.LastAt = items.Max(i => i.At);
        var withPos = items.OrderBy(i => i.At)
            .FirstOrDefault(i => i.CapturedLat is not null && i.CapturedLng is not null && i.GpsAccuracy is null or <= 500);
        if (withPos is not null)
        {
            e.CentreLat = withPos.CapturedLat;
            e.CentreLng = withPos.CapturedLng;
            e.PlaceText = withPos.Place is null ? e.PlaceText : Short(withPos.Place, 300);
        }

        if (e.StartSource is TimeSource.Media or TimeSource.None && e.StartAt is not null)
            e.StartAt = e.FirstAt;
        if (e.EndSource is TimeSource.Media or TimeSource.None && e.EndAt is not null)
            e.EndAt = e.LastAt;
        if (e.StartAt > e.FirstAt)
            e.StartAt = e.FirstAt;
        if (e.EndAt < e.LastAt)
            e.EndAt = e.LastAt;
        e.UpdatedAt = DateTime.UtcNow;
        return true;
    }

    private async Task SaveAsync(CancellationToken ct, long? recheck = null)
    {
        await db.SaveChangesAsync(ct);
        // Part 9a: the event's checks are worked out again at once (a type change brings other checks; a mark changes the count).
        if (recheck is long id)
            await checker.CheckAsync(new[] { id }, ct);
        state.Wake();
    }

    /// <summary>South African time as typed to UTC.</summary>
    private static DateTime Utc(DateTime sa) => DateTime.SpecifyKind(DateTime.SpecifyKind(sa, DateTimeKind.Unspecified).AddHours(-2), DateTimeKind.Utc);

    private static string Show(DateTime? utc) => utc is DateTime t ? Sast.FromUtc(t).ToString("yyyy-MM-dd HH:mm") : "not known";

    private static string Short(string text, int max) => text.Length <= max ? text : text[..max];
}
