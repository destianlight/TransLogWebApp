namespace TransLogWebApp.Data;

/// <summary>Where a GPS fix came from. Stored as a number; never reorder.</summary>
public enum GpsSource
{
    /// <summary>Polled by the phone on a timer (PWA while open, or the Android app in the background). Not sent yet.</summary>
    Poll = 0,

    /// <summary>Taken by the TransLog app with a media item (photo, video, voice, text).</summary>
    Capture = 1,

    /// <summary>Written inside a gallery photo by the phone's own camera.</summary>
    Exif = 2,

    /// <summary>Sent by another app or system (later, through the ingest endpoint).</summary>
    External = 3,

    /// <summary>Entered by hand in the office (later).</summary>
    Manual = 4,
}

/// <summary>
/// One GPS position, from any source. All GPS goes into this one log, so the event/point work later can read where a
/// truck was at any moment. Rows never change after they are written (immutable facts, like media).
/// A media item points at its fixes (<see cref="Media.CaptureGpsFixId"/>, <see cref="Media.ExifGpsFixId"/>); the fix
/// also holds <see cref="MediaId"/> so the log shows which fixes came with a media item.
/// Devices and keys (for the Android app) are added when that app is built.
/// </summary>
public class GpsFix
{
    public long Id { get; set; }

    public int CompanyId { get; set; }

    public int DriverId { get; set; }

    public AppUser? Driver { get; set; }

    /// <summary>The vehicle the driver was linked to at RecordedAt (from the link history). Empty when he had none.</summary>
    public int? VehicleId { get; set; }

    public Vehicle? Vehicle { get; set; }

    public GpsSource Source { get; set; }

    /// <summary>UTC. When the fix was taken, by the device (the GPS time when the phone gives it).</summary>
    public DateTime RecordedAt { get; set; }

    /// <summary>UTC. When the server got it.</summary>
    public DateTime ReceivedAt { get; set; }

    public double Lat { get; set; }

    public double Lng { get; set; }

    /// <summary>Metres.</summary>
    public double? Accuracy { get; set; }

    /// <summary>Metres above sea level.</summary>
    public double? Altitude { get; set; }

    /// <summary>Metres.</summary>
    public double? AltitudeAccuracy { get; set; }

    /// <summary>Metres per second.</summary>
    public double? Speed { get; set; }

    /// <summary>Degrees from north.</summary>
    public double? Heading { get; set; }

    /// <summary>The media item this fix came with (Capture and Exif). No database link, so the log stands on its own.</summary>
    public long? MediaId { get; set; }

    /// <summary>Made by the device for polled fixes, so a re-sent fix is stored once (unique per driver). Empty for media fixes.</summary>
    public Guid? ClientFixId { get; set; }
}
