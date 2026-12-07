using System.Diagnostics;
using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using TransLogWebApp.Data;

namespace TransLogWebApp.Places;

public sealed record ResolvedAddress(LookupStatus Status, string Address = "", AddressSource Source = AddressSource.None,
    bool Approximate = false, bool FromSaved = false)
{
    /// <summary>Part 9g fix 1: the steps on the way, for the SysAdmin log ("Geo: failed (…) 3012 ms; Nominatim: found 420 ms").</summary>
    public string Trail { get; init; } = "";

    /// <summary>Milliseconds the whole lookup took.</summary>
    public int Ms { get; init; }

    public AddressOutcome? Outcome => Status switch
    {
        LookupStatus.Found when FromSaved => AddressOutcome.SavedReused,
        LookupStatus.Found => Source switch
        {
            AddressSource.Geo => AddressOutcome.Geo,
            AddressSource.Nominatim => AddressOutcome.Nominatim,
            _ => AddressOutcome.Geoapify,
        },
        LookupStatus.NothingHere => AddressOutcome.NothingHere,
        LookupStatus.Failed => AddressOutcome.Failed,
        _ => null,
    };
}

/// <summary>
/// Part 9g: finds the address of a point. First a saved address within 50 m and under 6 months old (no call);
/// else TransLog Geo, then Nominatim, then Geoapify; the first address found is saved for the next point nearby.
/// </summary>
public class AddressResolver(AppDbContext db, IEnumerable<IAddressLookup> lookups, IOptionsMonitor<AddressOptions> options, AddressSkipper skipper)
{
    public IReadOnlyList<IAddressLookup> Lookups { get; } = lookups.ToList();

    /// <summary>False when no service is set up (no Geo key, Nominatim off, no Geoapify key): nothing is tried.</summary>
    public bool AnyOn => Lookups.Any(l => l.IsOn);

    public async Task<ResolvedAddress> ResolveAsync(decimal latitude, decimal longitude, CancellationToken ct = default)
    {
        var total = Stopwatch.StartNew();
        if (await NearestSavedAsync(latitude, longitude, ct) is KnownPlace saved)
            return new ResolvedAddress(LookupStatus.Found, saved.Address, saved.Source, saved.Approximate, FromSaved: true)
            {
                Trail = "Saved address within " + options.CurrentValue.SameWithinMetres + " m (found by " + saved.Source + " on "
                    + saved.FoundAt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + ")",
                Ms = (int)total.ElapsedMilliseconds,
            };

        var failed = false;
        var anyOn = false;
        var steps = new List<string>();
        foreach (var lookup in Lookups)
        {
            if (!lookup.IsOn)
            {
                steps.Add(lookup.Source + ": off");
                continue;
            }
            anyOn = true;
            if (skipper.ShouldSkip(lookup.Source))
            {
                // failed a moment ago: not asked now. Counts as a failure so a "no address" from a later service is not final.
                steps.Add(lookup.Source + ": skipped (failed recently)");
                failed = true;
                continue;
            }
            var watch = Stopwatch.StartNew();
            var answer = await lookup.FindAsync(latitude, longitude, ct);
            var what = answer.Status switch
            {
                LookupStatus.Found => answer.Approximate ? "found (approximate)" : "found",
                LookupStatus.NothingHere => "no address there",
                _ => "failed (" + (answer.Error ?? "no answer") + ")",
            };
            steps.Add(lookup.Source + ": " + what + " " + watch.ElapsedMilliseconds + " ms");
            if (answer.Status == LookupStatus.Failed)
                skipper.Failed(lookup.Source, options.CurrentValue.SkipAfterFailure);
            else
                skipper.Worked(lookup.Source);
            if (answer.Status == LookupStatus.Found)
            {
                db.KnownPlaces.Add(new KnownPlace
                {
                    Latitude = Math.Round(latitude, 6),
                    Longitude = Math.Round(longitude, 6),
                    Address = answer.Address,
                    Source = lookup.Source,
                    Approximate = answer.Approximate,
                    FoundAt = DateTime.UtcNow,
                });
                await db.SaveChangesAsync(ct);
                return new ResolvedAddress(LookupStatus.Found, answer.Address, lookup.Source, answer.Approximate)
                {
                    Trail = Join(steps),
                    Ms = (int)total.ElapsedMilliseconds,
                };
            }
            if (answer.Status == LookupStatus.Failed)
                failed = true;
        }
        if (!anyOn)
            return new ResolvedAddress(LookupStatus.Off) { Trail = Join(steps) };
        return new ResolvedAddress(failed ? LookupStatus.Failed : LookupStatus.NothingHere)
        {
            Trail = Join(steps),
            Ms = (int)total.ElapsedMilliseconds,
        };
    }

    private static string Join(List<string> steps)
    {
        var text = string.Join("; ", steps);
        return text.Length <= 600 ? text : text[..600];
    }

    /// <summary>The closest saved address within <see cref="AddressOptions.SameWithinMetres"/> that is not too old.</summary>
    public async Task<KnownPlace?> NearestSavedAsync(decimal latitude, decimal longitude, CancellationToken ct = default)
    {
        var o = options.CurrentValue;
        var metres = Math.Clamp(o.SameWithinMetres, 1, 1000);
        var since = DateTime.UtcNow.AddDays(-Math.Max(1, o.KeepDays));
        var dLat = (decimal)(metres / MetresPerDegree);
        var dLon = (decimal)(metres / (MetresPerDegree * Math.Max(0.1, Math.Cos((double)latitude * Math.PI / 180))));
        decimal minLat = latitude - dLat, maxLat = latitude + dLat, minLon = longitude - dLon, maxLon = longitude + dLon;
        var near = await db.KnownPlaces.AsNoTracking()
            .Where(p => p.Latitude >= minLat && p.Latitude <= maxLat && p.Longitude >= minLon && p.Longitude <= maxLon && p.FoundAt >= since)
            .OrderByDescending(p => p.FoundAt)
            .Take(50)
            .ToListAsync(ct);
        return near
            .Select(p => (Place: p, Distance: Metres(latitude, longitude, p.Latitude, p.Longitude)))
            .Where(x => x.Distance <= metres)
            .OrderBy(x => x.Distance)
            .Select(x => x.Place)
            .FirstOrDefault();
    }

    public const double MetresPerDegree = 111_320.0;

    /// <summary>Distance in metres between two points (haversine).</summary>
    public static double Metres(decimal lat1, decimal lon1, decimal lat2, decimal lon2)
    {
        const double r = 6_371_000;
        double ToRad(decimal d) => (double)d * Math.PI / 180;
        var dLat = ToRad(lat2 - lat1);
        var dLon = ToRad(lon2 - lon1);
        var a = Math.Sin(dLat / 2) * Math.Sin(dLat / 2)
            + Math.Cos(ToRad(lat1)) * Math.Cos(ToRad(lat2)) * Math.Sin(dLon / 2) * Math.Sin(dLon / 2);
        return 2 * r * Math.Asin(Math.Min(1, Math.Sqrt(a)));
    }
}

