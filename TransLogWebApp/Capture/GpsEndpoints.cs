using Microsoft.EntityFrameworkCore;
using TransLogWebApp.Data;

namespace TransLogWebApp.Capture;

/// <summary>
/// GPS upgrade (gps2): the driver app's own position log.
/// <c>POST /api/driver/gps</c> (upload key, JSON): a batch of positions the phone polled while the app was open.
/// The phone keeps them while it has no signal and sends them later. Each position has an id made by the phone, so a
/// batch sent twice is stored once. Positions are stored as Source = Poll.
/// This is not the ingest endpoint for other apps (that comes with the Android app and its device keys).
/// </summary>
public static class GpsEndpoints
{
    /// <summary>Most positions in one call.</summary>
    public const int MaxBatch = 500;

    /// <summary>Positions older than this are refused (a phone left in a drawer for months).</summary>
    public static readonly TimeSpan MaxAge = TimeSpan.FromDays(30);

    public sealed record FixIn(Guid Id, DateTimeOffset? At, double? Lat, double? Lng, double? Accuracy, double? Altitude,
        double? AltitudeAccuracy, double? Speed, double? Heading);

    public sealed record BatchIn(List<FixIn>? Fixes);

    public static void Map(IEndpointRouteBuilder app)
    {
        app.MapPost("/api/driver/gps", async (HttpContext ctx, UploadKeys keys, AppDbContext db) =>
        {
            ctx.Response.Headers.CacheControl = "no-store";
            if (await keys.CheckAsync(ctx.Request) is not { } owner)
                return Results.Unauthorized();

            BatchIn? body;
            try
            {
                body = await ctx.Request.ReadFromJsonAsync<BatchIn>();
            }
            catch (System.Text.Json.JsonException)
            {
                return Results.BadRequest(new { error = "The positions could not be read." });
            }
            var list = body?.Fixes ?? [];
            if (list.Count > MaxBatch)
                return Results.BadRequest(new { error = $"At most {MaxBatch} positions per call." });

            var now = DateTime.UtcNow;
            var valid = new List<GpsFix>();
            var invalid = 0;
            foreach (var f in list.DistinctBy(x => x.Id))
            {
                var at = f.At?.UtcDateTime;
                if (f.Id == Guid.Empty || at is null || at > now.AddMinutes(10) || at < now - MaxAge
                    || f.Lat is not double lat || lat is < -90 or > 90 || !double.IsFinite(lat)
                    || f.Lng is not double lng || lng is < -180 or > 180 || !double.IsFinite(lng))
                {
                    invalid++;
                    continue;
                }
                valid.Add(new GpsFix
                {
                    CompanyId = owner.CompanyId,
                    DriverId = owner.UserId,
                    Source = GpsSource.Poll,
                    RecordedAt = at.Value,
                    ReceivedAt = now,
                    Lat = lat,
                    Lng = lng,
                    Accuracy = Clean(f.Accuracy),
                    Altitude = Clean(f.Altitude),
                    AltitudeAccuracy = Clean(f.AltitudeAccuracy),
                    Speed = Clean(f.Speed),
                    Heading = Clean(f.Heading),
                    ClientFixId = f.Id,
                });
            }

            var duplicates = 0;
            if (valid.Count > 0)
            {
                // Already stored (the phone lost the answer last time): skip those.
                var ids = valid.Select(v => v.ClientFixId).ToList();
                var have = (await db.GpsFixes.AsNoTracking()
                    .Where(g => g.DriverId == owner.UserId && ids.Contains(g.ClientFixId))
                    .Select(g => g.ClientFixId)
                    .ToListAsync()).ToHashSet();
                duplicates = valid.RemoveAll(v => have.Contains(v.ClientFixId));

                if (valid.Count > 0)
                {
                    // The vehicle the driver had at each moment, from the link history (one read for the batch).
                    var from = valid.Min(v => v.RecordedAt);
                    var to = valid.Max(v => v.RecordedAt);
                    var links = await db.DriverVehicleLinks.AsNoTracking()
                        .Where(l => l.DriverId == owner.UserId && l.LinkedAt <= to && (l.UnlinkedAt == null || l.UnlinkedAt > from))
                        .Select(l => new { l.VehicleId, l.LinkedAt, l.UnlinkedAt })
                        .ToListAsync();
                    foreach (var v in valid)
                    {
                        v.VehicleId = links
                            .Where(l => l.LinkedAt <= v.RecordedAt && (l.UnlinkedAt == null || l.UnlinkedAt > v.RecordedAt))
                            .OrderByDescending(l => l.LinkedAt)
                            .Select(l => (int?)l.VehicleId)
                            .FirstOrDefault();
                    }

                    db.GpsFixes.AddRange(valid);
                    try
                    {
                        await db.SaveChangesAsync();
                    }
                    catch (DbUpdateException)
                    {
                        // The same batch arrived twice at the same moment: the other request stored it. The phone sends again if anything is missing.
                        db.ChangeTracker.Clear();
                        return Results.Json(new { accepted = 0, duplicates = duplicates + valid.Count, invalid, retry = true }, statusCode: StatusCodes.Status409Conflict);
                    }
                }
            }

            return Results.Json(new { accepted = valid.Count, duplicates, invalid });
        }).AllowAnonymous();
    }

    private static double? Clean(double? d) => d is double x && double.IsFinite(x) ? x : null;
}
