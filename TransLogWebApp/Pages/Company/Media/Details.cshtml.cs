using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using TransLogWebApp.Capture;
using TransLogWebApp.Data;
using TransLogWebApp.Security;

namespace TransLogWebApp.Pages.Company.Media;

/// <summary>
/// One media item: the big photo and every detail the phone sent. Media never change; the only action is the
/// temporary hard delete for Owners and Admins (to be replaced later).
/// </summary>
public class DetailsModel(AppDbContext db, MediaStorage storage, ILogger<DetailsModel> log) : PageModel
{
    public record Info(
        long Id, string Driver, string? Vehicle, int? VehicleId, MediaKind Kind, MediaSource Source,
        long Bytes, int? Width, int? Height, DateTime CapturedAt, DateTime UploadedAt,
        double? Lat, double? Lng, double? Accuracy, double? Altitude, double? Heading, double? Speed, DateTime? GpsAt,
        DateTime? ExifTime, double? ExifLat, double? ExifLng, string? Text, string? Pick, string? AppVersion, MediaStatus Status, string ContentType, double? DurationSec, bool HasThumb,
        int DriverId, long? CaptureGpsFixId, long? ExifGpsFixId)
    {
        /// <summary>GPS upgrade: metres, from the GPS log.</summary>
        public double? AltitudeAccuracy { get; init; }

        /// <summary>Resolved address for the driver's capture GPS fix, when available.</summary>
        public string? CaptureAddress { get; init; }

        /// <summary>Resolved address for the photo's original EXIF GPS fix, when available.</summary>
        public string? ExifAddress { get; init; }
    }

    /// <summary>GPS upgrade: Owner and Admin may delete an item for good (temporary, to be replaced later).</summary>
    public bool CanDelete => User.IsInRole(Roles.Owner) || User.IsInRole(Roles.Admin);

    public Info Item { get; private set; } = null!;

    public long? NewerId { get; private set; }

    public long? OlderId { get; private set; }

    public async Task<IActionResult> OnGetAsync(long id)
    {
        if (User.GetCompanyId() is not int companyId)
            return NotFound();

        var item = await db.Media.AsNoTracking()
            .Where(m => m.Id == id && m.CompanyId == companyId)
            .Select(m => new Info(
                m.Id, m.Driver!.FullName, m.Vehicle != null ? m.Vehicle.RegistrationNo : null, m.VehicleId, m.Kind, m.Source,
                m.Bytes, m.Width, m.Height, m.CapturedAt, m.UploadedAt,
                m.CapturedLat, m.CapturedLng, m.GpsAccuracy, m.GpsAltitude, m.GpsHeading, m.GpsSpeed, m.GpsAt,
                m.ExifTime, m.ExifLat, m.ExifLng, m.ContextText, m.QuickPickText, m.AppVersion, m.Status, m.ContentType, m.DurationSec, m.ThumbPath != null,
                m.DriverId, m.CaptureGpsFixId, m.ExifGpsFixId))
            .FirstOrDefaultAsync();
        if (item is null)
            return NotFound();

        // GPS upgrade: the position comes from the GPS log when the item has a fix there (items from before keep their own).
        if (item.CaptureGpsFixId is long fixId && await db.GpsFixes.AsNoTracking().FirstOrDefaultAsync(g => g.Id == fixId) is { } fix)
        {
            item = item with
            {
                Lat = fix.Lat, Lng = fix.Lng, Accuracy = fix.Accuracy, Altitude = fix.Altitude, AltitudeAccuracy = fix.AltitudeAccuracy,
                Heading = fix.Heading, Speed = fix.Speed, GpsAt = fix.RecordedAt,
            };

            var captureAddress = await db.GpsFixAddresses.AsNoTracking()
                .Where(a => a.GpsFixId == fixId && a.Status == GpsAddressStatus.Found)
                .Select(a => a.Address)
                .FirstOrDefaultAsync();
            if (!string.IsNullOrWhiteSpace(captureAddress))
                item = item with { CaptureAddress = captureAddress };
        }
        if (item.ExifGpsFixId is long exifId && await db.GpsFixes.AsNoTracking().FirstOrDefaultAsync(g => g.Id == exifId) is { } exifFix)
        {
            item = item with { ExifLat = exifFix.Lat, ExifLng = exifFix.Lng };

            var exifAddress = await db.GpsFixAddresses.AsNoTracking()
                .Where(a => a.GpsFixId == exifId && a.Status == GpsAddressStatus.Found)
                .Select(a => a.Address)
                .FirstOrDefaultAsync();
            if (!string.IsNullOrWhiteSpace(exifAddress))
                item = item with { ExifAddress = exifAddress };
        }
        Item = item;

        // Next and previous in the same order as the list (newest first).
        var all = db.Media.AsNoTracking().Where(m => m.CompanyId == companyId);
        NewerId = await all
            .Where(m => m.CapturedAt > item.CapturedAt || (m.CapturedAt == item.CapturedAt && m.Id > item.Id))
            .OrderBy(m => m.CapturedAt).ThenBy(m => m.Id)
            .Select(m => (long?)m.Id).FirstOrDefaultAsync();
        OlderId = await all
            .Where(m => m.CapturedAt < item.CapturedAt || (m.CapturedAt == item.CapturedAt && m.Id < item.Id))
            .OrderByDescending(m => m.CapturedAt).ThenByDescending(m => m.Id)
            .Select(m => (long?)m.Id).FirstOrDefaultAsync();
        return Page();
    }

    /// <summary>
    /// For now (to be replaced later): deletes the item for good: its row, its fixes in the GPS log, its files and any
    /// video pieces left behind. Owner and Admin only. Cannot be undone.
    /// </summary>
    public async Task<IActionResult> OnPostDeleteAsync(long id)
    {
        if (User.GetCompanyId() is not int companyId)
            return NotFound();
        if (!CanDelete)
            return Forbid();

        var m = await db.Media.FirstOrDefaultAsync(x => x.Id == id && x.CompanyId == companyId);
        if (m is null)
            return NotFound();

        // Next item to show after the delete (the older one, else the newer one).
        var nextId = await db.Media.AsNoTracking()
            .Where(x => x.CompanyId == companyId && (x.CapturedAt < m.CapturedAt || (x.CapturedAt == m.CapturedAt && x.Id < m.Id)))
            .OrderByDescending(x => x.CapturedAt).ThenByDescending(x => x.Id)
            .Select(x => (long?)x.Id).FirstOrDefaultAsync();

        // The row first (it points at its fixes), then the fixes, in one go.
        await using (var tx = await db.Database.BeginTransactionAsync())
        {
            db.Media.Remove(m);
            await db.SaveChangesAsync();
            await db.GpsFixes.Where(g => g.MediaId == id && g.CompanyId == companyId).ExecuteDeleteAsync();
            await tx.CommitAsync();
        }

        // Files after the row is gone: a left-over file only wastes space, a row without its file would break pages.
        storage.DeleteAllFiles(m);
        if (m.Kind == MediaKind.Video)
            VideoChunks.Remove(storage, m.DriverId, m.ClientId);

        log.LogWarning("Media {Id} ({Kind}, driver {Driver}) deleted for good by user {User}.", id, m.Kind, m.DriverId, User.GetUserId());
        TempData["Message"] = $"Item {id} was deleted for good.";
        return Redirect(nextId is long next ? $"/company/media/{next}" : "/company/media");
    }

    /// <summary>A Google Maps link for a position (opens the Maps app on a phone).</summary>
    public static string MapUrl(double lat, double lng) =>
        string.Create(System.Globalization.CultureInfo.InvariantCulture, $"https://www.google.com/maps?q={lat:0.000000},{lng:0.000000}");

    /// <summary>South African time (always UTC+2).</summary>
    public static string Sa(DateTime? utc) => utc is DateTime t ? t.AddHours(2).ToString("yyyy-MM-dd HH:mm:ss") : "-";
}
