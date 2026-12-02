using Microsoft.EntityFrameworkCore;
using TransLogWebApp.Data;
using TransLogWebApp.Security;

namespace TransLogWebApp.Capture;

/// <summary>
/// Part 6d: quick picks for the phone.
/// <list type="bullet">
/// <item><c>GET /api/driver/quickpicks</c> (logged in as a driver): the company's active picks per kind, the driver's
/// most used first, then the company's most used, then by name. The phone keeps a copy for offline use.</item>
/// </list>
/// Use is counted when a media item with a pick arrives (MediaEndpoints), never twice for the same item.
/// </summary>
public static class QuickPicks
{
    public static void Map(IEndpointRouteBuilder app)
    {
        app.MapGet("/api/driver/quickpicks", async (HttpContext ctx, AppDbContext db) =>
        {
            ctx.Response.Headers.CacheControl = "no-store";
            if (ctx.User.GetUserId() is not int userId || ctx.User.GetCompanyId() is not int companyId)
                return Results.Unauthorized();

            var picks = await db.QuickPicks.AsNoTracking()
                .Where(q => q.CompanyId == companyId && q.IsActive)
                .Select(q => new
                {
                    q.Id,
                    q.Kind,
                    q.Text,
                    Mine = db.QuickPickUsages.Where(u => u.QuickPickId == q.Id && u.DriverId == userId).Sum(u => (int?)u.Count) ?? 0,
                    All = db.QuickPickUsages.Where(u => u.QuickPickId == q.Id).Sum(u => (int?)u.Count) ?? 0,
                })
                .ToListAsync();

            object List(MediaKind kind) => picks
                .Where(p => p.Kind == kind)
                .OrderByDescending(p => p.Mine).ThenByDescending(p => p.All).ThenBy(p => p.Text, StringComparer.OrdinalIgnoreCase)
                .Select(p => new { id = p.Id, text = p.Text })
                .ToList();

            return Results.Json(new { photo = List(MediaKind.Photo), video = List(MediaKind.Video), text = List(MediaKind.Text) });
        }).RequireAuthorization(Policies.DriverMember);
    }

    /// <summary>
    /// The pick the phone sent, if it belongs to this company and kind. A retired pick is still taken: the phone may
    /// have saved the item before the office retired it.
    /// </summary>
    public static async Task<(int Id, string Text)?> ResolveAsync(AppDbContext db, int companyId, MediaKind kind, string? raw)
    {
        if (!int.TryParse(raw, out var id) || id <= 0)
            return null;
        var pick = await db.QuickPicks.AsNoTracking()
            .Where(q => q.Id == id && q.CompanyId == companyId && q.Kind == kind)
            .Select(q => new { q.Id, q.Text })
            .FirstOrDefaultAsync();
        return pick is null ? null : (pick.Id, pick.Text);
    }

    /// <summary>Counts one use of a pick by a driver. A failure here never loses the media item.</summary>
    public static async Task RecordUseAsync(AppDbContext db, int quickPickId, int driverId, DateTime now)
    {
        var updated = await db.QuickPickUsages
            .Where(u => u.QuickPickId == quickPickId && u.DriverId == driverId)
            .ExecuteUpdateAsync(s => s.SetProperty(u => u.Count, u => u.Count + 1).SetProperty(u => u.LastUsedAt, now));
        if (updated > 0)
            return;

        db.QuickPickUsages.Add(new QuickPickUsage { QuickPickId = quickPickId, DriverId = driverId, Count = 1, LastUsedAt = now });
        try
        {
            await db.SaveChangesAsync();
        }
        catch (DbUpdateException)
        {
            // Two items with the same pick arrived together: the other request made the row, so count on it.
            db.ChangeTracker.Clear();
            await db.QuickPickUsages
                .Where(u => u.QuickPickId == quickPickId && u.DriverId == driverId)
                .ExecuteUpdateAsync(s => s.SetProperty(u => u.Count, u => u.Count + 1).SetProperty(u => u.LastUsedAt, now));
        }
    }
}
