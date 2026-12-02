using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using TransLogWebApp.Data;
using TransLogWebApp.Security;

namespace TransLogWebApp.Pages.Company.Media;

/// <summary>One media item: the big photo and every detail the phone sent. Read only (media never change).</summary>
public class DetailsModel(AppDbContext db) : PageModel
{
    public record Info(
        long Id, string Driver, string? Vehicle, int? VehicleId, MediaKind Kind, MediaSource Source,
        long Bytes, int? Width, int? Height, DateTime CapturedAt, DateTime UploadedAt,
        double? Lat, double? Lng, double? Accuracy, double? Altitude, double? Heading, double? Speed, DateTime? GpsAt,
        DateTime? ExifTime, double? ExifLat, double? ExifLng, string? Text, string? Pick, string? AppVersion, MediaStatus Status, string ContentType, double? DurationSec, bool HasThumb);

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
                m.ExifTime, m.ExifLat, m.ExifLng, m.ContextText, m.QuickPickText, m.AppVersion, m.Status, m.ContentType, m.DurationSec, m.ThumbPath != null))
            .FirstOrDefaultAsync();
        if (item is null)
            return NotFound();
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

    /// <summary>A Google Maps link for a position (opens the Maps app on a phone).</summary>
    public static string MapUrl(double lat, double lng) =>
        string.Create(System.Globalization.CultureInfo.InvariantCulture, $"https://www.google.com/maps?q={lat:0.000000},{lng:0.000000}");

    /// <summary>South African time (always UTC+2).</summary>
    public static string Sa(DateTime? utc) => utc is DateTime t ? t.AddHours(2).ToString("yyyy-MM-dd HH:mm:ss") : "-";
}
