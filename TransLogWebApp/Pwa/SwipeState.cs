using Microsoft.EntityFrameworkCore;
using TransLogWebApp.Data;
using TransLogWebApp.Timeline;

namespace TransLogWebApp.Pwa;

/// <summary>
/// Part 8e: the Stop / On my way bar shows one side at a time. After a Stop it shows only On my way, until the GPS shows
/// the truck has left: then it shows only Stop again. The driver app (swipe.js) uses the same rule with the phone's own
/// positions; this copy lets a reopened app or a new phone start right. Nothing is written: the timeline worker already
/// ends the Stop event from the GPS log.
/// </summary>
public static class SwipeState
{
    /// <summary>The truck must stay out of range this long (fixed for now).</summary>
    public static readonly TimeSpan OutFor = TimeSpan.FromMinutes(2);

    /// <summary>This many times the distance away = left at once (the app was closed while he drove off).</summary>
    public const double FarFactor = 3;

    /// <summary>Rougher positions are ignored, so GPS drift never flips the bar.</summary>
    public const double WorstAccuracyMetres = 50;

    /// <summary>The Stop swipe's own position is used when it is at least this good.</summary>
    public const double StopWorstAccuracyMetres = 100;

    /// <summary>A Stop with no position of its own takes the first good position within this time.</summary>
    public static readonly TimeSpan StopFixWait = TimeSpan.FromMinutes(10);

    public sealed record Fix(double Lat, double Lng, DateTime At);

    /// <summary>The global distance cut-off, or the Stop event type's own distance when that is wider.</summary>
    public static async Task<int> MoveMetresAsync(AppDbContext db)
    {
        var metres = await db.GetIntSettingAsync(SettingKeys.DistanceCutoffMetres, SettingKeys.DefaultDistanceCutoffMetres);
        var stop = await db.EventTypes.AsNoTracking()
            .Where(t => t.Code == "Stop" && t.IsActive)
            .Select(t => t.DistanceMetres)
            .FirstOrDefaultAsync();
        return stop is int s && s > metres ? s : metres;
    }

    /// <summary>When the truck left the stop (fixes in time order), or null while it is still there.</summary>
    public static DateTime? MovedAt(double stopLat, double stopLng, int metres, IEnumerable<Fix> fixes)
    {
        DateTime? outSince = null;
        foreach (var f in fixes)
        {
            var d = Geo.Metres(stopLat, stopLng, f.Lat, f.Lng);
            if (d <= metres) { outSince = null; continue; }
            if (d >= metres * FarFactor) return outSince ?? f.At;
            outSince ??= f.At;
            if (f.At - outSince.Value >= OutFor) return outSince;
        }
        return null;
    }
}
