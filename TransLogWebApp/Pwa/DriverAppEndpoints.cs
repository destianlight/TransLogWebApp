using System.Globalization;
using Microsoft.EntityFrameworkCore;
using TransLogWebApp.Data;
using TransLogWebApp.Security;
using TransLogWebApp.Storage;
using TransLogWebApp.Timeline;

namespace TransLogWebApp.Pwa;

/// <summary>
/// The driver app as an installable web app: the manifest, and the one small JSON answer the static home page shows.
/// The home page itself is a plain file (wwwroot/driver-app/home.html) that the phone keeps for offline use.
/// </summary>
public static class DriverAppEndpoints
{
    private const string Manifest = """
        {
          "id": "/driver",
          "name": "TransLog",
          "short_name": "TransLog",
          "description": "Photograph fuel slips, weighbridge tickets and notes.",
          "lang": "en-ZA",
          "start_url": "/driver",
          "scope": "/",
          "display": "standalone",
          "background_color": "#0B1F3A",
          "theme_color": "#0B1F3A",
          "icons": [
            { "src": "/images/icon-192.png", "sizes": "192x192", "type": "image/png", "purpose": "any" },
            { "src": "/images/icon-512.png", "sizes": "512x512", "type": "image/png", "purpose": "any" },
            { "src": "/images/icon-maskable-512.png", "sizes": "512x512", "type": "image/png", "purpose": "maskable" }
          ]
        }
        """;

    public static void Map(IEndpointRouteBuilder app)
    {
        // The phone fetches the manifest without the login cookie, so it must be open to everybody.
        app.MapGet("/driver.webmanifest", (HttpContext context) =>
        {
            context.Response.Headers.CacheControl = "no-cache";
            return Results.Content(Manifest, "application/manifest+json");
        }).AllowAnonymous();

        app.MapGet("/api/driver/me", async (HttpContext context, AppDbContext db) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            var userId = context.User.GetUserId() ?? 0;
            var companyId = context.User.GetCompanyId() ?? 0;
            var name = context.User.GetFullName();

            var photoPath = await db.Users.AsNoTracking().Where(u => u.Id == userId).Select(u => u.PhotoPath).FirstOrDefaultAsync();
            var open = await db.DriverVehicleLinks.AsNoTracking()
                .Where(l => l.DriverId == userId && l.UnlinkedAt == null)
                .Select(l => new { l.Vehicle!.RegistrationNo, l.LinkedAt })
                .FirstOrDefaultAsync();
            var linking = await db.Companies.AsNoTracking().Where(c => c.Id == companyId).Select(c => c.DriverLinking).FirstOrDefaultAsync();
            // Part 8d: his last Stop or On my way swipe (last 3 days), so the slide bar shows it on a new phone too.
            var since = DateTime.UtcNow.AddDays(-3);
            var swipe = await db.Media.AsNoTracking()
                .Where(m => m.DriverId == userId && m.Kind == MediaKind.Marker && m.CapturedAt >= since &&
                            (m.MarkerType == MarkerType.Stop || m.MarkerType == MarkerType.OnMyWay))
                .OrderByDescending(m => m.CapturedAt)
                .Select(m => new { m.MarkerType, m.CapturedAt, m.CapturedLat, m.CapturedLng, m.GpsAccuracy })
                .FirstOrDefaultAsync();

            // Part 8e: how far the truck must move from a Stop before the bar shows Stop again: the global distance
            // cut-off, or the Stop event type's own distance when that is wider (the same rule as the timeline).
            var moveMetres = await SwipeState.MoveMetresAsync(db);
            double? stopLat = null, stopLng = null;
            DateTime? movedAt = null;
            if (swipe?.MarkerType == MarkerType.Stop)
            {
                var stopAt = DateTime.SpecifyKind(swipe.CapturedAt, DateTimeKind.Utc);
                var fixes = await db.GpsFixes.AsNoTracking()
                    .Where(f => f.DriverId == userId && f.RecordedAt >= stopAt &&
                                (f.Accuracy == null || f.Accuracy <= SwipeState.WorstAccuracyMetres))
                    .OrderBy(f => f.RecordedAt)
                    .Select(f => new SwipeState.Fix(f.Lat, f.Lng, f.RecordedAt))
                    .ToListAsync();
                if (swipe.CapturedLat is double la && swipe.CapturedLng is double ln && (swipe.GpsAccuracy ?? 0) <= SwipeState.StopWorstAccuracyMetres)
                { stopLat = la; stopLng = ln; }
                else if (fixes.FirstOrDefault(f => (f.At - stopAt) <= SwipeState.StopFixWait) is { } first)
                { stopLat = first.Lat; stopLng = first.Lng; }
                if (stopLat is double sLat && stopLng is double sLng)
                    movedAt = SwipeState.MovedAt(sLat, sLng, moveMetres, fixes);
            }

            return Results.Json(new
            {
                id = userId,
                name,
                initials = Avatars.Initials(name),
                company = context.User.GetCompanyName(),
                photoUrl = photoPath is null ? null : Avatars.Url(userId, photoPath),
                vehicle = open?.RegistrationNo,
                // South Africa time is UTC+2.
                vehicleSince = open is null ? null : open.LinkedAt.AddHours(2).ToString("d MMM HH:mm", CultureInfo.GetCultureInfo("en-ZA")),
                canChoose = linking == DriverLinking.DriversAndCompany,
                lastSwipe = swipe is null ? null : new
                {
                    type = swipe.MarkerType == MarkerType.Stop ? "stop" : "onmyway",
                    at = DateTime.SpecifyKind(swipe.CapturedAt, DateTimeKind.Utc),
                    lat = stopLat,
                    lng = stopLng,
                    movedAt = movedAt is null ? (DateTime?)null : DateTime.SpecifyKind(movedAt.Value, DateTimeKind.Utc),
                },
                moveMetres,
            });
        }).RequireAuthorization(Policies.DriverMember);
    }
}
