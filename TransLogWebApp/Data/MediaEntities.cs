namespace TransLogWebApp.Data;

/// <summary>What a media item is. Stored as a number; never reorder.</summary>
public enum MediaKind
{
    Photo = 0,
    Video = 1,
    Voice = 2,
    Text = 3,

    /// <summary>Part 8a: a system item, no file: a Stop or On my way swipe, or a vehicle or trailer change (see MarkerType).</summary>
    Marker = 4,
}

/// <summary>Part 8a: what a Marker media item says. Stored as a number; never reorder.</summary>
public enum MarkerType
{
    /// <summary>The driver swiped Stop (8d).</summary>
    Stop = 0,

    /// <summary>The driver swiped On my way (8d).</summary>
    OnMyWay = 1,

    /// <summary>A driver was linked to this vehicle: starts a Vehicle Change event.</summary>
    VehicleOn = 2,

    /// <summary>The driver left this vehicle (linked to another one, or unlinked): ends the open event.</summary>
    VehicleOff = 3,

    /// <summary>A trailer was hitched, unhitched or swapped on this vehicle: starts a Trailer Change event.</summary>
    TrailerChange = 4,
}

/// <summary>Where the driver got the media. Stored as a number; never reorder.</summary>
public enum MediaSource
{
    /// <summary>Taken in the TransLog app.</summary>
    Camera = 0,

    /// <summary>Picked from the phone's gallery or files.</summary>
    Gallery = 1,
}

/// <summary>How far the server got with a media item. Stored as a number; never reorder.</summary>
public enum MediaStatus
{
    /// <summary>Stored, not looked at yet (the AI parts come later).</summary>
    New = 0,

    Analysed = 1,

    Matched = 2,

    Failed = 9,
}

/// <summary>
/// One photo, text note (part 6c), or later video or voice note, sent by a driver. Media are the facts of the timeline:
/// a row and its file never change after upload. Points, segments and documents are built from them later and can
/// be rebuilt at any time. The file lives on disk (MediaStorage), never in the database.
/// </summary>
public class Media
{
    public long Id { get; set; }

    public int CompanyId { get; set; }

    /// <summary>The driver who sent it.</summary>
    public int DriverId { get; set; }

    public AppUser? Driver { get; set; }

    /// <summary>The vehicle the driver was linked to at CapturedAt (from the link history). Empty when he had none.</summary>
    public int? VehicleId { get; set; }

    public Vehicle? Vehicle { get; set; }

    /// <summary>Made by the phone. Sending the same item twice keeps one row (unique per driver).</summary>
    public Guid ClientId { get; set; }

    public MediaKind Kind { get; set; }

    public MediaSource Source { get; set; }

    /// <summary>Relative path of the file in the files folder. Empty for a text note (part 6c: the text is in ContextText).</summary>
    public string? FilePath { get; set; }

    /// <summary>Relative path of the small preview the phone made. Empty when it sent none.</summary>
    public string? ThumbPath { get; set; }

    public string ContentType { get; set; } = "";

    public long Bytes { get; set; }

    public int? Width { get; set; }

    public int? Height { get; set; }

    /// <summary>Part 10d: SHA-256 (hex) of the photo as the server got it. The same picture is not accepted twice.</summary>
    public string? FileHash { get; set; }

    /// <summary>Part 10d: SHA-256 (hex) of the file the driver picked (gallery or phone camera), before the phone made it smaller.</summary>
    public string? SourceHash { get; set; }

    /// <summary>UTC. When the driver took or picked it, by the phone's clock.</summary>
    public DateTime CapturedAt { get; set; }

    public double? CapturedLat { get; set; }

    public double? CapturedLng { get; set; }

    /// <summary>Metres.</summary>
    public double? GpsAccuracy { get; set; }

    /// <summary>Metres above sea level.</summary>
    public double? GpsAltitude { get; set; }

    public double? GpsAltitudeAccuracy { get; set; }

    /// <summary>Degrees from north.</summary>
    public double? GpsHeading { get; set; }

    /// <summary>Metres per second.</summary>
    public double? GpsSpeed { get; set; }

    /// <summary>UTC. When the phone got the GPS fix (may be a little before CapturedAt).</summary>
    public DateTime? GpsAt { get; set; }

    /// <summary>The date and time written inside the photo (gallery photos), as written: phone's local time, no zone.</summary>
    public DateTime? ExifTime { get; set; }

    public double? ExifLat { get; set; }

    public double? ExifLng { get; set; }

    /// <summary>UTC. When the server got it.</summary>
    public DateTime UploadedAt { get; set; }

    /// <summary>Text the driver typed with it. For a text note (Kind = Text) this is the note itself.</summary>
    public string? ContextText { get; set; }

    /// <summary>Part 6d: the quick pick the driver tapped (optional). Empty when he picked none.</summary>
    public int? QuickPickId { get; set; }

    public QuickPick? QuickPick { get; set; }

    /// <summary>Part 6d: the pick's text as it was when the driver tapped it (a later rename never changes this item).</summary>
    public string? QuickPickText { get; set; }

    /// <summary>Part 6c, for voice notes and videos later: length in seconds.</summary>
    public double? DurationSec { get; set; }

    public MediaStatus Status { get; set; }

    public string? AppVersion { get; set; }

    /// <summary>The upload key the phone used (no database link, so removing keys leaves media alone).</summary>
    public int? UploadKeyId { get; set; }

    /// <summary>GPS upgrade: the fix the TransLog app took with this item, in the GPS log. Empty when it had none (and for items from before the GPS log).</summary>
    public long? CaptureGpsFixId { get; set; }

    /// <summary>GPS upgrade: the position written inside a gallery photo, in the GPS log. Empty when the photo had none (or no date with it).</summary>
    public long? ExifGpsFixId { get; set; }

    /// <summary>Part 8a: what a Marker says. Empty for every other kind.</summary>
    public MarkerType? MarkerType { get; set; }

    /// <summary>Part 8a: a Marker's details as json (from and to vehicle, trailer or driver, made by driver or office).</summary>
    public string? MarkerJson { get; set; }

    /// <summary>
    /// Part 8a: UTC, the time the timeline placed the item at (the photo's own time for a gallery photo, else CapturedAt).
    /// Set when the item is put on the timeline; a rebuild uses it to find what to redo.
    /// </summary>
    public DateTime? TimelineAt { get; set; }
}

/// <summary>
/// A per-phone key for sending media, apart from the login. A phone logged out by a login elsewhere can still send
/// what it has waiting. The key works for 90 days after its last use; disabling the user stops all his keys.
/// Only a hash of the key is stored.
/// </summary>
public class UploadKey
{
    public int Id { get; set; }

    public int UserId { get; set; }

    public AppUser? User { get; set; }

    public int CompanyId { get; set; }

    /// <summary>SHA-256 of the key, hex.</summary>
    public string KeyHash { get; set; } = "";

    /// <summary>UTC.</summary>
    public DateTime CreatedAt { get; set; }

    /// <summary>UTC. Moves to 90 days after each use.</summary>
    public DateTime ExpiresAt { get; set; }

    /// <summary>UTC.</summary>
    public DateTime? LastUsedAt { get; set; }

    /// <summary>Phone model and app version, for later analytics.</summary>
    public string? DeviceInfo { get; set; }
}
