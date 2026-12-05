using System.Globalization;
using Microsoft.EntityFrameworkCore;
using TransLogWebApp.Data;
using TransLogWebApp.Security;
using TransLogWebApp.Storage;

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
            { "src": "/images/driver/icon-192.png", "sizes": "192x192", "type": "image/png", "purpose": "any" },
            { "src": "/images/driver/icon-512.png", "sizes": "512x512", "type": "image/png", "purpose": "any" },
            { "src": "/images/driver/icon-maskable-192.png", "sizes": "192x192", "type": "image/png", "purpose": "maskable" },
            { "src": "/images/driver/icon-maskable-512.png", "sizes": "512x512", "type": "image/png", "purpose": "maskable" }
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
            });
        }).RequireAuthorization(Policies.DriverMember);
    }
}
