using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using TransLogWebApp.Data;
using TransLogWebApp.Places;

namespace TransLogWebApp.Pages.SysAdmin;

public partial class AddressesModel(AppDbContext db, AddressResolver resolver, AddressFiller filler, AddressSkipper skipper, GeoNearbyLookup nearby, GeoapifyNearbyLookup geoapify, AddressOptionsStore options) : PageModel
{
    public record TestResult(string Name, string Result, string? Address, long Ms);
    public record NearbyResult(string Name, NearbyAnswer Answer, string? Credit);
    [BindProperty] public string? Point { get; set; }
    [BindProperty] public string Kind { get; set; } = "fuel";
    [BindProperty] public int Radius { get; set; } = 2000;
    public string? Error { get; private set; }
    public string? SavedNear { get; private set; }
    public List<TestResult> Results { get; private set; } = [];
    public List<NearbyResult> NearbyResults { get; private set; } = [];
    public int Saved { get; private set; }
    public int Waiting { get; private set; }
    public int Failed { get; private set; }
    public AddressOptions Settings => options.CurrentValue;
    public async Task OnGetAsync() => await LoadAsync();
    public async Task<IActionResult> OnPostTryAsync(CancellationToken ct)
    {
        if (!TryParse(Point, out var lat, out var lon)) { Error = "Enter latitude, longitude, or paste a Google Maps URL."; await LoadAsync(); return Page(); }
        Point = AddressText.Number(lat) + ", " + AddressText.Number(lon);
        SavedNear = (await resolver.NearestSavedAsync(lat, lon, ct))?.Address;
        foreach (var lookup in resolver.Lookups)
        {
            var sw = Stopwatch.StartNew(); var a = await lookup.FindAsync(lat, lon, ct); sw.Stop();
            if (a.Status is LookupStatus.Found or LookupStatus.NothingHere) skipper.Worked(lookup.Source);
            Results.Add(new TestResult(lookup.Name, a.Status switch { LookupStatus.Found => a.Approximate ? "Found (approximate)" : "Found", LookupStatus.NothingHere => "No address there", LookupStatus.Off => "Not configured / switched off", _ => "Failed: " + a.Error }, a.Status == LookupStatus.Found ? a.Address : null, sw.ElapsedMilliseconds));
        }
        Kind = GeoNearbyLookup.Kinds.Contains(Kind) ? Kind : "fuel"; Radius = Math.Clamp(Radius, 1, 50000);
        NearbyResults.Add(new NearbyResult("TransLog Geo", await nearby.FindAsync(lat, lon, Kind, Radius, 5, ct), AddressText.Osm));
        NearbyResults.Add(new NearbyResult("Geoapify", await geoapify.FindAsync(lat, lon, Kind, Radius, 5, ct), GeoapifyNearbyLookup.Credit));
        await LoadAsync(); return Page();
    }
    public async Task<IActionResult> OnPostRetryAsync(CancellationToken ct)
    { var n = await filler.RetryAllAsync(ct); TempData["Message"] = $"{n} failed locations reset for retry."; return RedirectToPage(); }
    private async Task LoadAsync()
    {
        Saved = await db.KnownPlaces.CountAsync();
        Waiting = await db.GpsFixes.CountAsync(g => (g.Source == GpsSource.Capture || g.Source == GpsSource.Exif) && g.MediaId != null && !db.GpsFixAddresses.Any(a => a.GpsFixId == g.Id));
        Failed = await db.GpsFixAddresses.CountAsync(a => a.Status == GpsAddressStatus.Failed);
    }
    public static bool TryParse(string? text, out decimal lat, out decimal lon)
    { lat = lon = 0; if (string.IsNullOrWhiteSpace(text)) return false; var m = PointRegex().Match(text); return m.Success && decimal.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out lat) && decimal.TryParse(m.Groups[2].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out lon) && lat is >= -90 and <= 90 && lon is >= -180 and <= 180; }
    [GeneratedRegex(@"(-?\d{1,3}\.\d+)\s*,\s*(-?\d{1,3}\.\d+)")] private static partial Regex PointRegex();
}
