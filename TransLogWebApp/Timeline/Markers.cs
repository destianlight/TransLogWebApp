using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using TransLogWebApp.Data;

namespace TransLogWebApp.Timeline;

/// <summary>
/// Part 8a: writes Marker media items. A marker is a fact like a photo (it never changes), so the timeline can replay it.
/// Vehicle and trailer link changes write one, whether the driver or the office made the change.
/// Position: a change the driver made takes his nearest position in time from the GPS log (within 5 minutes); a change
/// the office made has no position.
/// The caller saves (inside its own transaction).
/// </summary>
public static class Markers
{
    /// <summary>How far from the change the driver's GPS-log position may be.</summary>
    public static readonly TimeSpan FixWindow = TimeSpan.FromMinutes(5);

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>
    /// Adds a marker for the vehicle. The marker's driver is <paramref name="driverId"/>, else the vehicle's driver now,
    /// else the person who made the change. Nothing is added when there is nobody to put it on.
    /// </summary>
    public static async Task AddAsync(AppDbContext db, int companyId, int vehicleId, int? driverId, MarkerType type,
        string text, object details, LinkSource by, int? actorId, DateTime at)
    {
        var who = driverId
                  ?? await db.DriverVehicleLinks.AsNoTracking()
                      .Where(l => l.VehicleId == vehicleId && l.UnlinkedAt == null)
                      .Select(l => (int?)l.DriverId)
                      .FirstOrDefaultAsync()
                  ?? actorId;
        if (who is not int whoId)
            return;

        // Only a change the driver made himself gets his position.
        GpsFix? fix = null;
        if (by == LinkSource.Driver && actorId == whoId)
        {
            var from = at - FixWindow;
            var to = at + FixWindow;
            var near = await db.GpsFixes.AsNoTracking()
                .Where(f => f.DriverId == whoId && f.RecordedAt >= from && f.RecordedAt <= to)
                .OrderBy(f => f.RecordedAt)
                .Take(200)
                .ToListAsync();
            fix = near.OrderBy(f => Math.Abs((f.RecordedAt - at).TotalSeconds)).FirstOrDefault();
        }

        db.Media.Add(new Media
        {
            CompanyId = companyId,
            DriverId = whoId,
            VehicleId = vehicleId,
            ClientId = Guid.NewGuid(),
            Kind = MediaKind.Marker,
            Source = MediaSource.Camera,
            ContentType = "",
            CapturedAt = at,
            UploadedAt = at,
            CapturedLat = fix?.Lat,
            CapturedLng = fix?.Lng,
            GpsAccuracy = fix?.Accuracy,
            GpsAt = fix?.RecordedAt,
            ContextText = text.Length > 2000 ? text[..2000] : text,
            Status = MediaStatus.Analysed,
            MarkerType = type,
            MarkerJson = JsonSerializer.Serialize(details, Json),
        });
    }

    /// <summary>"ND123456", or "vehicle 12" when it cannot be found.</summary>
    public static async Task<string> VehicleNameAsync(AppDbContext db, int? vehicleId) =>
        vehicleId is not int id
            ? "-"
            : await db.Vehicles.AsNoTracking().Where(v => v.Id == id).Select(v => v.RegistrationNo).FirstOrDefaultAsync() ?? $"vehicle {id}";

    /// <summary>"LLT587NW", or "trailer 3" when it cannot be found.</summary>
    public static async Task<string> TrailerNameAsync(AppDbContext db, int? trailerId) =>
        trailerId is not int id
            ? "-"
            : await db.Trailers.AsNoTracking().Where(t => t.Id == id).Select(t => t.RegistrationNo).FirstOrDefaultAsync() ?? $"trailer {id}";

    /// <summary>"by the driver" or "by the office".</summary>
    public static string By(LinkSource by) => by == LinkSource.Driver ? "by the driver" : "by the office";
}
