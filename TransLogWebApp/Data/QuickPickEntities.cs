namespace TransLogWebApp.Data;

/// <summary>
/// Part 6d: a short label a driver can tap on the phone instead of typing ("Refuel", "Loading", "Tyre"), one list per
/// media kind (photo, video, text) and per company. Optional for the driver: he is never forced to pick one.
/// A pick is never deleted, only retired (IsActive = false), so old media keep pointing at it.
/// </summary>
public class QuickPick
{
    public const int MaxText = 40;

    /// <summary>Active picks per company and kind, so the phone's row stays usable.</summary>
    public const int MaxActivePerKind = 50;

    /// <summary>The kinds that have a quick-pick list. Voice notes have none.</summary>
    public static readonly MediaKind[] Kinds = [MediaKind.Photo, MediaKind.Video, MediaKind.Text];

    public int Id { get; set; }

    public int CompanyId { get; set; }

    public Company? Company { get; set; }

    /// <summary>Photo, Video or Text.</summary>
    public MediaKind Kind { get; set; }

    /// <summary>What the driver sees on the chip. Unique per company and kind.</summary>
    public string Text { get; set; } = "";

    /// <summary>False = retired: no longer offered on the phone, kept for history.</summary>
    public bool IsActive { get; set; } = true;

    /// <summary>UTC.</summary>
    public DateTime CreatedAt { get; set; }

    public int? CreatedById { get; set; }
}

/// <summary>
/// Part 6d: how often one driver used one quick pick. The phone's list is ordered by the driver's own use first,
/// then by the whole company's use (the sum of these rows), then by name.
/// </summary>
public class QuickPickUsage
{
    public int QuickPickId { get; set; }

    public QuickPick? QuickPick { get; set; }

    public int DriverId { get; set; }

    public int Count { get; set; }

    /// <summary>UTC.</summary>
    public DateTime LastUsedAt { get; set; }
}
