using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using TransLogWebApp.Ai;
using TransLogWebApp.Data;

namespace TransLogWebApp.Timeline;

/// <summary>Part 8d: one event on the map (or in the "no position" list under it).</summary>
public sealed record MapPin(
    long Id, int No, int VehicleId, string Vehicle, string Driver, string Type, string Group, string Colour,
    DateTime From, DateTime? EndAt, bool IsMoment, EventStatus Status, string? Place, double? Lat, double? Lng,
    long? ThumbMediaId, bool ThumbIsSmall, string Link);

/// <summary>
/// Part 8d: what the map tab shows. Latest = each vehicle's latest event (whole company, nothing picked); otherwise the
/// events of one day (South African time), numbered from the first of the day, with the GPS track of the picked vehicle
/// or driver as a line.
/// </summary>
public sealed record TimelineMapView(bool Latest, DateOnly Day, bool Office, List<MapPin> Pins, List<double[]> Track, bool Capped)
{
    public IEnumerable<MapPin> WithPosition => Pins.Where(p => p.Lat is not null && p.Lng is not null);

    public IEnumerable<MapPin> NoPosition => Pins.Where(p => p.Lat is null || p.Lng is null);

    /// <summary>The pins and the track for timeline-map.js.</summary>
    public string Json()
    {
        var data = new
        {
            latest = Latest,
            office = Office,
            pins = WithPosition.Select(p => new
            {
                id = p.Id,
                no = p.No,
                lat = p.Lat,
                lng = p.Lng,
                c = p.Colour,
                type = p.Type,
                group = p.Group,
                veh = p.Vehicle,
                drv = Office ? p.Driver : null,
                time = TimelineMap.TimeText(p, Latest),
                place = p.Place,
                thumb = p.ThumbMediaId is long t ? $"/files/media/{t}{(p.ThumbIsSmall ? "?thumb=1" : "")}" : null,
                link = p.Link,
                review = Office && p.Status == EventStatus.Review,
                open = p.Status == EventStatus.Open,
            }),
            track = Track,
        };
        // Safe inside a <script type="application/json"> block.
        return JsonSerializer.Serialize(data).Replace("</", "<\\/");
    }
}

/// <summary>Part 8d: loads the map tab of the timeline (office and driver).</summary>
public class TimelineMap(AppDbContext db)
{
    /// <summary>Most events on one map.</summary>
    public const int MaxPins = 300;

    /// <summary>Most GPS-log positions read for the line.</summary>
    private const int MaxFixes = 6000;

    /// <summary>Metres. Less accurate positions are left off the line.</summary>
    private const double MaxFixAccuracy = 200;

    /// <summary>Metres. Smaller steps are GPS drift while standing and are skipped.</summary>
    private const double MinStep = 30;

    /// <summary>
    /// The events of one day. <paramref name="link"/> makes the "Show in feed" address of an event (its id and the day of
    /// its start). For the driver only his own photos are used as thumbnails.
    /// </summary>
    public async Task<TimelineMapView> DayAsync(int companyId, int? vehicleId, int? driverId, bool reviewOnly, DateOnly day,
        bool office, Func<long, DateOnly, string> link, CancellationToken ct)
    {
        var start = Sast.DayStartUtc(day);
        var end = Sast.DayStartUtc(day.AddDays(1));

        var events = db.Events.AsNoTracking().Where(e => e.CompanyId == companyId);
        if (vehicleId is int v)
            events = events.Where(e => e.VehicleId == v);
        if (driverId is int d)
            events = events.Where(e => e.DriverId == d);
        if (reviewOnly)
            events = events.Where(e => e.Status == EventStatus.Review);
        // Every event that touches the day: started before its end, and ended (or still going) after its start.
        events = events.Where(e => (e.StartAt ?? e.FirstAt) < end &&
                                   ((e.EndAt ?? e.LastAt) >= start || e.Status == EventStatus.Open));

        var rows = await LoadAsync(events.OrderBy(e => e.StartAt ?? e.FirstAt).ThenBy(e => e.Id).Take(MaxPins + 1),
            office ? null : driverId, ct);
        var capped = rows.Count > MaxPins;
        var pins = rows.Take(MaxPins).Select((r, i) => ToPin(r, i + 1, link)).ToList();

        // The line: only for one vehicle or one driver (a mixed line would jump between trucks).
        var track = new List<double[]>();
        if (vehicleId is not null || driverId is not null)
        {
            var fixes = db.GpsFixes.AsNoTracking().Where(f => f.CompanyId == companyId && f.RecordedAt >= start && f.RecordedAt < end);
            fixes = vehicleId is int vv ? fixes.Where(f => f.VehicleId == vv) : fixes.Where(f => f.DriverId == driverId);
            var list = await fixes
                .Where(f => f.Accuracy == null || f.Accuracy <= MaxFixAccuracy)
                .OrderBy(f => f.RecordedAt)
                .Take(MaxFixes)
                .Select(f => new { f.Lat, f.Lng, f.Accuracy })
                .ToListAsync(ct);
            double[]? last = null;
            foreach (var f in list)
            {
                if (last is not null && Geo.Metres(last[0], last[1], f.Lat, f.Lng) < Math.Max(MinStep, f.Accuracy ?? 0))
                    continue;
                last = [Math.Round(f.Lat, 6), Math.Round(f.Lng, 6)];
                track.Add(last);
            }
        }

        return new TimelineMapView(false, day, office, pins, track, capped);
    }

    /// <summary>Office only: the latest event of every vehicle of the company (where the trucks are now).</summary>
    public async Task<TimelineMapView> LatestAsync(int companyId, Func<long, DateOnly, string> link, CancellationToken ct)
    {
        var latest = await db.Events.AsNoTracking()
            .Where(e => e.CompanyId == companyId)
            .GroupBy(e => e.VehicleId)
            .Select(g => new { VehicleId = g.Key, At = g.Max(e => e.StartAt ?? e.FirstAt) })
            .ToListAsync(ct);
        var times = latest.Select(x => x.At).Distinct().ToList();
        var vehicleIds = latest.Select(x => x.VehicleId).ToList();

        var candidates = await LoadAsync(db.Events.AsNoTracking()
            .Where(e => e.CompanyId == companyId && vehicleIds.Contains(e.VehicleId) && times.Contains(e.StartAt ?? e.FirstAt)), null, ct);
        var wanted = latest.ToDictionary(x => x.VehicleId, x => x.At);
        var rows = candidates
            .Where(r => wanted.TryGetValue(r.VehicleId, out var at) && (r.StartAt ?? r.FirstAt) == at)
            .GroupBy(r => r.VehicleId)
            .Select(g => g.OrderByDescending(r => r.Id).First())
            .OrderBy(r => r.Vehicle)
            .ToList();

        var pins = rows.Select((r, i) => ToPin(r, i + 1, link)).ToList();
        return new TimelineMapView(true, Sast.Today(), true, pins, [], false);
    }

    private sealed record Row(
        long Id, int VehicleId, string Vehicle, string Driver, string Type, string Group, int GroupId, bool IsMoment,
        EventStatus Status, DateTime? StartAt, DateTime FirstAt, DateTime? EndAt, string? Place, double? Lat, double? Lng,
        long? ThumbId, bool ThumbSmall);

    /// <summary>The events with their first photo. <paramref name="photosOf"/>: only that driver's photos (driver view).</summary>
    private async Task<List<Row>> LoadAsync(IQueryable<Event> events, int? photosOf, CancellationToken ct)
    {
        var rows = await events
            .Select(e => new
            {
                e.Id,
                e.VehicleId,
                Vehicle = e.Vehicle!.RegistrationNo,
                Driver = e.Driver!.FullName,
                Type = e.EventType!.Name,
                Group = e.EventType!.Group!.Name,
                e.EventType!.GroupId,
                e.EventType!.IsMoment,
                e.Status,
                e.StartAt,
                e.FirstAt,
                e.EndAt,
                e.PlaceText,
                e.CentreLat,
                e.CentreLng,
                Thumb = e.Media
                    .Where(l => l.Media!.Kind == MediaKind.Photo && l.Media!.FilePath != null &&
                                (photosOf == null || l.Media!.DriverId == photosOf))
                    .OrderBy(l => l.Media!.TimelineAt ?? l.Media!.CapturedAt)
                    .Select(l => new { l.MediaId, Small = l.Media!.ThumbPath != null })
                    .FirstOrDefault(),
            })
            .ToListAsync(ct);

        return rows.Select(r => new Row(
            r.Id, r.VehicleId, r.Vehicle, r.Driver, r.Type, r.Group, r.GroupId, r.IsMoment, r.Status, r.StartAt, r.FirstAt,
            r.EndAt, r.PlaceText, r.CentreLat, r.CentreLng, r.Thumb?.MediaId, r.Thumb?.Small ?? false)).ToList();
    }

    private static MapPin ToPin(Row r, int no, Func<long, DateOnly, string> link)
    {
        var from = r.StartAt ?? r.FirstAt;
        return new MapPin(r.Id, no, r.VehicleId, r.Vehicle, r.Driver, r.Type, r.Group, TimelineText.GroupColour(r.GroupId),
            from, r.EndAt, r.IsMoment, r.Status, r.Place, r.Lat, r.Lng, r.ThumbId, r.ThumbSmall, link(r.Id, TimelineText.Day(from)));
    }

    /// <summary>"14:05 – 15:20", "14:05 – now", "14:05"; with the day in front on the latest map or when it runs over a day.</summary>
    public static string TimeText(MapPin p, bool withDay)
    {
        var from = withDay ? TimelineText.DayTime(p.From) : TimelineText.Time(p.From);
        if (p.IsMoment || p.Status == EventStatus.Review)
            return from;
        if (p.EndAt is not DateTime end)
            return p.Status == EventStatus.Open ? $"{from} – now" : from;
        var to = TimelineText.Day(end) != TimelineText.Day(p.From) ? TimelineText.DayTime(end) : TimelineText.Time(end);
        return $"{from} – {to}";
    }
}
