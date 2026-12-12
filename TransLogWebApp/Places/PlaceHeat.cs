using System.Globalization;
using Microsoft.EntityFrameworkCore;
using TransLogWebApp.Data;
using TransLogWebApp.Timeline;

namespace TransLogWebApp.Places;

/// <summary>Part 12a: one event type at a place: how many confirmed events of it there are.</summary>
public sealed record HeatType(int EventTypeId, string Code, string Name, int GroupId, int Count);

/// <summary>
/// Part 12a: what is known about a place from confirmed events within the radius (all companies together).
/// Types are busiest first. Enough = at least the minimum number of samples, so it is worth telling the AI or the office.
/// </summary>
public sealed record HeatAnswer(int Total, int RadiusMetres, List<HeatType> Types, bool Enough)
{
    public HeatType? Top => Types.FirstOrDefault();

    /// <summary>The top type's share, 0 to 1.</summary>
    public double TopShare => Total == 0 || Top is null ? 0 : (double)Top.Count / Total;

    public static HeatAnswer None(int radius) => new(0, radius, [], false);
}

/// <summary>Part 12a: one spot on the SysAdmin Places map (one grid cell of about 200 m).</summary>
public sealed record HeatSpot(double Lat, double Lng, int Total, List<HeatType> Types, DateTime LastAt);

/// <summary>
/// Part 12a: the POI heat map. Learns which event types happen at which places, so a bare Stop gets a "likely Refuel"
/// suggestion and event.match gets a "known place" line.
/// Kept simple on purpose: there is no table of its own. Every answer is counted straight from the events, so it never
/// drifts and needs no recount after a rebuild or an office correction.
/// Rules:
/// - Global: the events of all companies count together.
/// - Only confirmed evidence counts: an event the office confirmed, or one holding a verified document. AI guesses never
///   count (the heat map must not learn from its own suggestions).
/// - Stop, Unknown, Vehicle Change and Trailer Change never count: they say nothing about the place.
/// - The place of an event is its centre (the position of its first item with GPS).
/// </summary>
public static class PlaceHeat
{
    /// <summary>Event types that never count.</summary>
    public static readonly string[] Ignored = ["Stop", "Unknown", "VehicleChange", "TrailerChange"];

    /// <summary>The map's grid: about 220 m north to south.</summary>
    public const double CellDegrees = 0.002;

    /// <summary>Most events the map reads (the oldest are left out beyond this).</summary>
    public const int MaxMapEvents = 50_000;

    private const double MetresPerDegree = 111_320;

    /// <summary>The events that count, with a position.</summary>
    private static IQueryable<Event> Counted(AppDbContext db) =>
        db.Events.AsNoTracking().Where(e =>
            e.CentreLat != null && e.CentreLng != null &&
            !Ignored.Contains(e.EventType!.Code) &&
            (e.ConfirmedAt != null ||
             e.Media.Any(l => db.Documents.Any(d =>
                 d.MediaId == l.MediaId && d.Status == ExtractedStatus.Verified && d.MediaAnalysis!.IsCurrent))));

    /// <summary>The settings this needs: radius (the global distance cut-off), minimum samples, strong share.</summary>
    public static async Task<(int Radius, int MinSamples, double StrongShare)> SettingsAsync(AppDbContext db)
    {
        var radius = Math.Clamp(await db.GetIntSettingAsync(SettingKeys.DistanceCutoffMetres, SettingKeys.DefaultDistanceCutoffMetres),
            SettingKeys.MinDistanceMetres, SettingKeys.MaxDistanceMetres);
        var min = Math.Max(1, await db.GetIntSettingAsync(SettingKeys.PoiMinSamples, SettingKeys.DefaultPoiMinSamples));
        var share = Math.Clamp(await db.GetDoubleSettingAsync(SettingKeys.PoiStrongShare, SettingKeys.DefaultPoiStrongShare), 0.5, 1);
        return (radius, min, share);
    }

    /// <summary>What is known about the place around a position. Pass the settings when asking about many places.</summary>
    public static async Task<HeatAnswer> LookupAsync(AppDbContext db, double lat, double lng,
        (int Radius, int MinSamples, double StrongShare)? settings = null, CancellationToken ct = default)
    {
        var (radius, min, _) = settings ?? await SettingsAsync(db);
        var dLat = radius / MetresPerDegree;
        var dLng = radius / (MetresPerDegree * Math.Max(0.1, Math.Cos(lat * Math.PI / 180)));
        double latLo = lat - dLat, latHi = lat + dLat, lngLo = lng - dLng, lngHi = lng + dLng;

        var rows = await Counted(db)
            .Where(e => e.CentreLat >= latLo && e.CentreLat <= latHi && e.CentreLng >= lngLo && e.CentreLng <= lngHi)
            .Select(e => new
            {
                e.EventTypeId,
                e.EventType!.Code,
                e.EventType!.Name,
                e.EventType!.GroupId,
                Lat = e.CentreLat!.Value,
                Lng = e.CentreLng!.Value,
            })
            .Take(5000)
            .ToListAsync(ct);

        var near = rows.Where(r => Geo.Metres(lat, lng, r.Lat, r.Lng) <= radius).ToList();
        if (near.Count == 0)
            return HeatAnswer.None(radius);
        var types = near.GroupBy(r => r.EventTypeId)
            .Select(g => new HeatType(g.Key, g.First().Code, g.First().Name, g.First().GroupId, g.Count()))
            .OrderByDescending(t => t.Count).ThenBy(t => t.Name)
            .ToList();
        return new HeatAnswer(near.Count, radius, types, near.Count >= min);
    }

    /// <summary>
    /// The suggestion for a bare Stop or Unknown event: the top type when there are enough samples and it has at least the
    /// strong share. Null otherwise. Only shown; it changes nothing on the event.
    /// </summary>
    public static HeatType? Suggest(HeatAnswer answer, double strongShare) =>
        answer.Enough && answer.Top is HeatType top && answer.TopShare >= strongShare ? top : null;

    /// <summary>"Refuel 46 of 50 (92%), Load 4 of 50 (8%)": at most three types.</summary>
    public static string Breakdown(HeatAnswer answer) =>
        string.Join(", ", answer.Types.Take(3).Select(t =>
            $"{t.Name} {t.Count} of {answer.Total} ({(100.0 * t.Count / answer.Total).ToString("0", CultureInfo.InvariantCulture)}%)"));

    /// <summary>The line for event.match, or null when not enough is known about the place.</summary>
    public static string? HintLine(HeatAnswer answer) =>
        !answer.Enough
            ? null
            : $"Known place (confirmed events of all fleets within {answer.RadiusMetres} m): {Breakdown(answer)}. " +
              "Context only: the item's own evidence counts more.";

    /// <summary>Every spot for the SysAdmin map: confirmed events grouped into grid cells, busiest first.</summary>
    public static async Task<(List<HeatSpot> Spots, int Events, bool Capped)> MapAsync(AppDbContext db, CancellationToken ct = default)
    {
        var rows = await Counted(db)
            .OrderByDescending(e => e.FirstAt)
            .Take(MaxMapEvents + 1)
            .Select(e => new
            {
                e.EventTypeId,
                e.EventType!.Code,
                e.EventType!.Name,
                e.EventType!.GroupId,
                Lat = e.CentreLat!.Value,
                Lng = e.CentreLng!.Value,
                At = e.StartAt ?? e.FirstAt,
            })
            .ToListAsync(ct);
        var capped = rows.Count > MaxMapEvents;
        if (capped)
            rows = rows.Take(MaxMapEvents).ToList();

        var spots = rows
            .GroupBy(r => (Math.Floor(r.Lat / CellDegrees), Math.Floor(r.Lng / CellDegrees)))
            .Select(cell => new HeatSpot(
                cell.Average(r => r.Lat),
                cell.Average(r => r.Lng),
                cell.Count(),
                cell.GroupBy(r => r.EventTypeId)
                    .Select(g => new HeatType(g.Key, g.First().Code, g.First().Name, g.First().GroupId, g.Count()))
                    .OrderByDescending(t => t.Count).ThenBy(t => t.Name)
                    .ToList(),
                cell.Max(r => r.At)))
            .OrderByDescending(s => s.Total)
            .ToList();
        return (spots, rows.Count, capped);
    }
}
