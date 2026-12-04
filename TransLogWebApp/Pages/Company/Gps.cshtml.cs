using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.EntityFrameworkCore;
using TransLogWebApp.Data;
using TransLogWebApp.Security;

namespace TransLogWebApp.Pages.Company;

/// <summary>
/// GPS upgrade: the GPS log for one driver or one vehicle on one day (South African time), as a map and a list.
/// Without a driver or vehicle it lists who has positions that day. Every office role can look.
/// </summary>
public class GpsModel(AppDbContext db) : PageModel
{
    /// <summary>Most fixes shown for one day (continuous tracking later gives a few thousand at most).</summary>
    public const int MaxRows = 5000;

    public record Row(long Id, DateTime RecordedAt, DateTime ReceivedAt, GpsSource Source, double Lat, double Lng,
        double? Accuracy, double? Altitude, double? AltitudeAccuracy, double? Speed, double? Heading, long? MediaId, string Driver, string? Vehicle);

    public record DaySummary(int DriverId, string Driver, int Count, DateTime First, DateTime Last);

    [BindProperty(SupportsGet = true)]
    public int? DriverId { get; set; }

    [BindProperty(SupportsGet = true)]
    public int? VehicleId { get; set; }

    /// <summary>A day in South African time. Today when empty.</summary>
    [BindProperty(SupportsGet = true)]
    public DateOnly? Day { get; set; }

    /// <summary>A media item to mark on the map (from the media detail page).</summary>
    [BindProperty(SupportsGet = true)]
    public long? At { get; set; }

    public List<Row> Rows { get; private set; } = [];

    public bool Capped { get; private set; }

    public List<DaySummary> Summary { get; private set; } = [];

    public List<SelectListItem> Drivers { get; private set; } = [];

    public List<SelectListItem> Vehicles { get; private set; } = [];

    public string Who { get; private set; } = "";

    public async Task<IActionResult> OnGetAsync()
    {
        if (User.GetCompanyId() is not int companyId)
            return NotFound();

        // South Africa is always UTC+2: the day runs from 22:00 UTC the evening before.
        Day ??= DateOnly.FromDateTime(DateTime.UtcNow.AddHours(2));
        var from = Day.Value.ToDateTime(TimeOnly.MinValue).AddHours(-2);
        var to = from.AddDays(1);

        var all = db.GpsFixes.AsNoTracking().Where(g => g.CompanyId == companyId);

        Drivers = await all
            .Select(g => new { g.DriverId, g.Driver!.FullName })
            .Distinct()
            .OrderBy(x => x.FullName)
            .Select(x => new SelectListItem(x.FullName, x.DriverId.ToString()))
            .ToListAsync();
        Vehicles = await db.Vehicles.AsNoTracking()
            .Where(v => v.CompanyId == companyId)
            .OrderBy(v => v.RegistrationNo)
            .Select(v => new SelectListItem(v.RegistrationNo, v.Id.ToString()))
            .ToListAsync();

        var day = all.Where(g => g.RecordedAt >= from && g.RecordedAt < to);

        if (DriverId is null && VehicleId is null)
        {
            // Nobody picked: who has positions that day.
            // Grouped on the fix table alone (EF cannot group across the join to the driver), names added after.
            var groups = await day
                .GroupBy(g => g.DriverId)
                .Select(x => new { DriverId = x.Key, Count = x.Count(), First = x.Min(g => g.RecordedAt), Last = x.Max(g => g.RecordedAt) })
                .ToListAsync();
            var ids = groups.Select(x => x.DriverId).ToList();
            var names = await db.Users.AsNoTracking()
                .Where(u => ids.Contains(u.Id))
                .ToDictionaryAsync(u => u.Id, u => u.FullName);
            Summary = groups
                .Select(x => new DaySummary(x.DriverId, names.GetValueOrDefault(x.DriverId, "Driver " + x.DriverId), x.Count, x.First, x.Last))
                .OrderBy(x => x.Driver)
                .ToList();
            return Page();
        }

        // A driver wins over a vehicle when both are given.
        if (DriverId is int d)
        {
            day = day.Where(g => g.DriverId == d);
            VehicleId = null;
            Who = Drivers.FirstOrDefault(x => x.Value == d.ToString())?.Text ?? "Driver";
        }
        else if (VehicleId is int v)
        {
            day = day.Where(g => g.VehicleId == v);
            Who = Vehicles.FirstOrDefault(x => x.Value == v.ToString())?.Text ?? "Vehicle";
        }

        var rows = await day
            .OrderBy(g => g.RecordedAt).ThenBy(g => g.Id)
            .Take(MaxRows + 1)
            .Select(g => new Row(g.Id, g.RecordedAt, g.ReceivedAt, g.Source, g.Lat, g.Lng,
                g.Accuracy, g.Altitude, g.AltitudeAccuracy, g.Speed, g.Heading, g.MediaId,
                g.Driver!.FullName, g.Vehicle != null ? g.Vehicle.RegistrationNo : null))
            .ToListAsync();
        Capped = rows.Count > MaxRows;
        Rows = rows.Take(MaxRows).ToList();
        return Page();
    }

    /// <summary>The fixes for the map, as JSON (safe to put inside a script tag: &lt; and &gt; are escaped).</summary>
    public string MapJson() => JsonSerializer.Serialize(Rows.Select(r => new
    {
        id = r.Id,
        t = Sa(r.RecordedAt),
        src = SourceName(r.Source),
        lat = r.Lat,
        lng = r.Lng,
        acc = r.Accuracy,
        kmh = r.Speed is double s ? Math.Round(s * 3.6) : (double?)null,
        media = r.MediaId,
        mark = At is long at && r.MediaId == at,
    }));

    public static string SourceName(GpsSource s) => s switch
    {
        GpsSource.Capture => "Capture",
        GpsSource.Exif => "Photo's own",
        GpsSource.Poll => "Polled",
        GpsSource.External => "Other app",
        GpsSource.Manual => "Manual",
        _ => s.ToString(),
    };

    /// <summary>South African time (always UTC+2).</summary>
    public static string Sa(DateTime utc) => utc.AddHours(2).ToString("HH:mm:ss");

    public string DayUrl(int days)
    {
        var parts = new List<string> { $"day={Day!.Value.AddDays(days):yyyy-MM-dd}" };
        if (DriverId is int d) parts.Add($"driverId={d}");
        if (VehicleId is int v) parts.Add($"vehicleId={v}");
        return "/company/gps?" + string.Join("&", parts);
    }
}
