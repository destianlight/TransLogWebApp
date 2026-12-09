using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.EntityFrameworkCore;
using TransLogWebApp.Capture;
using TransLogWebApp.Data;
using TransLogWebApp.Security;

namespace TransLogWebApp.Pages.Company.Media;

/// <summary>Everything the drivers of the company sent, newest first, with simple filters. Every office role can look.</summary>
public class IndexModel(AppDbContext db, MediaStorage storage, ILogger<IndexModel> log) : PageModel
{
    public const int PageSize = 48;

    public record Row(long Id, MediaKind Kind, bool HasThumb, DateTime CapturedAt, string Driver, string? Vehicle, MediaSource Source, bool HasGps, string? Text, string? Pick, double? DurationSec);

    public List<Row> Rows { get; private set; } = [];

    public List<SelectListItem> Drivers { get; private set; } = [];

    public List<SelectListItem> Vehicles { get; private set; } = [];

    [BindProperty(SupportsGet = true)]
    public MediaKind? Kind { get; set; }

    /// <summary>TEMP (testing): bulk delete, Owner and Admin only.</summary>
    public bool CanDelete => User.IsInRole(Roles.Owner) || User.IsInRole(Roles.Admin);

    [BindProperty(SupportsGet = true)]
    public int? DriverId { get; set; }

    [BindProperty(SupportsGet = true)]
    public int? VehicleId { get; set; }

    /// <summary>A day in South African time.</summary>
    [BindProperty(SupportsGet = true)]
    public DateOnly? Day { get; set; }

    [BindProperty(SupportsGet = true, Name = "p")]
    public int PageNo { get; set; } = 1;

    public bool HasMore { get; private set; }

    public int Total { get; private set; }

    public async Task<IActionResult> OnGetAsync()
    {
        if (User.GetCompanyId() is not int companyId)
            return NotFound();
        if (PageNo < 1)
            PageNo = 1;

        // Part 8a: markers (vehicle and trailer changes, swipes) are timeline items, not media to look at.
        var q = db.Media.AsNoTracking().Where(m => m.CompanyId == companyId && m.Kind != MediaKind.Marker);
        if (Kind is MediaKind kind)
            q = q.Where(m => m.Kind == kind);
        if (DriverId is int d)
            q = q.Where(m => m.DriverId == d);
        if (VehicleId is int v)
            q = q.Where(m => m.VehicleId == v);
        if (Day is DateOnly day)
        {
            // South Africa is always UTC+2: the day runs from 22:00 UTC the evening before.
            var from = day.ToDateTime(TimeOnly.MinValue).AddHours(-2);
            var to = from.AddDays(1);
            q = q.Where(m => m.CapturedAt >= from && m.CapturedAt < to);
        }

        Total = await q.CountAsync();
        // After a delete the page asked for may no longer exist: show the last one.
        PageNo = Math.Min(PageNo, Math.Max(1, (Total + PageSize - 1) / PageSize));
        var rows = await q
            .OrderByDescending(m => m.CapturedAt).ThenByDescending(m => m.Id)
            .Skip((PageNo - 1) * PageSize)
            .Take(PageSize + 1)
            .Select(m => new Row(
                m.Id,
                m.Kind,
                m.ThumbPath != null,
                m.CapturedAt,
                m.Driver!.FullName,
                m.Vehicle != null ? m.Vehicle.RegistrationNo : null,
                m.Source,
                m.CapturedLat != null,
                m.ContextText,
                m.QuickPickText,
                m.DurationSec))
            .ToListAsync();
        HasMore = rows.Count > PageSize;
        Rows = rows.Take(PageSize).ToList();

        // Only drivers and vehicles that have sent something.
        Drivers = await db.Media.AsNoTracking()
            .Where(m => m.CompanyId == companyId && m.Kind != MediaKind.Marker)
            .Select(m => new { m.DriverId, m.Driver!.FullName })
            .Distinct()
            .OrderBy(x => x.FullName)
            .Select(x => new SelectListItem(x.FullName, x.DriverId.ToString()))
            .ToListAsync();
        Vehicles = await db.Media.AsNoTracking()
            .Where(m => m.CompanyId == companyId && m.VehicleId != null && m.Kind != MediaKind.Marker)
            .Select(m => new { Id = m.VehicleId!.Value, m.Vehicle!.RegistrationNo })
            .Distinct()
            .OrderBy(x => x.RegistrationNo)
            .Select(x => new SelectListItem(x.RegistrationNo, x.Id.ToString()))
            .ToListAsync();
        return Page();
    }

    /// <summary>TEMP (testing): deletes the ticked items for good, same steps as the single delete on the item page.</summary>
    public async Task<IActionResult> OnPostDeleteAsync(long[] ids)
    {
        if (User.GetCompanyId() is not int companyId)
            return NotFound();
        if (!CanDelete)
            return Forbid();

        var wanted = ids.Distinct().Take(PageSize).ToList();
        var items = await db.Media.Where(m => m.CompanyId == companyId && wanted.Contains(m.Id)).ToListAsync();
        if (items.Count > 0)
        {
            var found = items.Select(m => m.Id).ToList();

            // The rows first (they point at their fixes), then the fixes, in one go.
            await using (var tx = await db.Database.BeginTransactionAsync())
            {
                // Part 10a: out of any document first (a document whose cover this is goes with the photo's analysis).
                await db.DocumentMedia.Where(l => found.Contains(l.MediaId)).ExecuteDeleteAsync();
                db.Media.RemoveRange(items);
                await db.SaveChangesAsync();
                await db.GpsFixes
                    .Where(g => g.CompanyId == companyId && g.MediaId != null && found.Contains(g.MediaId.Value))
                    .ExecuteDeleteAsync();
                await tx.CommitAsync();
            }

            foreach (var m in items)
            {
                storage.DeleteAllFiles(m);
                if (m.Kind == MediaKind.Video)
                    VideoChunks.Remove(storage, m.DriverId, m.ClientId);
            }

            log.LogWarning("Media {Ids} deleted for good by user {User}.", string.Join(",", found), User.GetUserId());
            TempData["Message"] = $"{items.Count} item{(items.Count == 1 ? " was" : "s were")} deleted for good.";
        }
        return Redirect(PageUrl(Math.Max(1, PageNo)));
    }

    /// <summary>Part 6e: a voice note's length as m:ss ("-" when unknown).</summary>
    public static string Length(double? seconds)
    {
        if (seconds is not double sec || sec <= 0)
            return "-";
        var whole = (int)Math.Round(sec);
        return $"{whole / 60}:{whole % 60:00}";
    }

    /// <summary>The address of another page of results with the same filters.</summary>
    public string PageUrl(int page)
    {
        var parts = new List<string>();
        if (Kind is MediaKind kind) parts.Add($"kind={kind}");
        if (DriverId is int d) parts.Add($"driverId={d}");
        if (VehicleId is int v) parts.Add($"vehicleId={v}");
        if (Day is DateOnly day) parts.Add($"day={day:yyyy-MM-dd}");
        if (page > 1) parts.Add($"p={page}");
        return "/company/media" + (parts.Count > 0 ? "?" + string.Join("&", parts) : "");
    }
}
