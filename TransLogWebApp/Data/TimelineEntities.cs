using System.ComponentModel.DataAnnotations;

namespace TransLogWebApp.Data;

/// <summary>Part 8a: where an event stands. Stored as a number; never reorder.</summary>
public enum EventStatus
{
    /// <summary>Still going on: new media nearby can join it. At most one open event per vehicle.</summary>
    Open = 0,

    Closed = 1,

    /// <summary>The timeline could not place it with confidence; the office looks at it. Never open.</summary>
    Review = 2,
}

/// <summary>Part 8a: where an event's start or end time came from. Stored as a number; never reorder.</summary>
public enum TimeSource
{
    None = 0,

    /// <summary>The time of the first (start) or last (end) media item.</summary>
    Media = 1,

    /// <summary>The GPS log: when the truck arrived within range, or the last position before it left.</summary>
    Gps = 2,

    /// <summary>A marker: Stop, On my way, a vehicle or trailer change.</summary>
    Marker = 3,

    /// <summary>The next event started at the same place.</summary>
    NextEvent = 4,

    /// <summary>Set by the office (8c).</summary>
    Office = 5,
}

/// <summary>Part 8a: how a media item was put into its event. Stored as a number; never reorder.</summary>
public enum MatchMethod
{
    Rule = 0,
    Ai = 1,
    Office = 2,
}

/// <summary>Part 8a: what the timeline did. Stored as a number; only add new values at the end.</summary>
public enum EventLogAction
{
    New = 0,
    Attach = 1,
    Upgrade = 2,
    Close = 3,
    Review = 4,
    Rebuild = 5,

    /// <summary>A marker that ends something but belongs to no event (a driver leaving the vehicle, On my way with nothing open).</summary>
    MarkerOnly = 6,

    /// <summary>The item was left alone (it is in an event the office locked).</summary>
    Skip = 7,

    /// <summary>Part 8c: an office correction (confirm, type, times, move an item, unlock).</summary>
    Office = 8,
}

/// <summary>
/// Part 8a: one event on a vehicle's timeline (a Refuel, a Sleep, a Load …). Derived from the media: unlocked events can
/// be thrown away and rebuilt from the media at any time. An event the office corrected (IsLocked, part 8c) is never
/// changed or rebuilt by the timeline.
/// Start and end are the real times (they may stay empty); FirstAt and LastAt are the times of its first and last media
/// item, always set, and used to sort and to rebuild.
/// </summary>
public class Event
{
    public long Id { get; set; }

    public int CompanyId { get; set; }

    public int VehicleId { get; set; }

    public Vehicle? Vehicle { get; set; }

    /// <summary>The driver of the item that started the event.</summary>
    public int DriverId { get; set; }

    public AppUser? Driver { get; set; }

    public int EventTypeId { get; set; }

    public EventType? EventType { get; set; }

    public EventStatus Status { get; set; }

    /// <summary>UTC. Empty = not known.</summary>
    public DateTime? StartAt { get; set; }

    public TimeSource StartSource { get; set; }

    /// <summary>UTC. Empty while open, or when not known.</summary>
    public DateTime? EndAt { get; set; }

    public TimeSource EndSource { get; set; }

    /// <summary>UTC, the time of its first media item.</summary>
    public DateTime FirstAt { get; set; }

    /// <summary>UTC, the time of its last media item.</summary>
    public DateTime LastAt { get; set; }

    /// <summary>The position of its first media item that had one. Empty = no GPS.</summary>
    public double? CentreLat { get; set; }

    public double? CentreLng { get; set; }

    [MaxLength(300)]
    public string? PlaceText { get; set; }

    /// <summary>Why the office should look at it, one reason per line.</summary>
    [MaxLength(1000)]
    public string? ReviewReason { get; set; }

    /// <summary>Corrected by the office: the timeline leaves it alone, also on a rebuild.</summary>
    public bool IsLocked { get; set; }

    /// <summary>UTC, when the office confirmed it (8c).</summary>
    public DateTime? ConfirmedAt { get; set; }

    public int? ConfirmedByUserId { get; set; }

    /// <summary>UTC.</summary>
    public DateTime CreatedAt { get; set; }

    /// <summary>UTC.</summary>
    public DateTime UpdatedAt { get; set; }

    public List<EventMedia> Media { get; set; } = [];
}

/// <summary>Part 8a: a media item in an event. A media item is in at most one event (unique). Documents and readings
/// belong to the event of their media item.</summary>
public class EventMedia
{
    public long Id { get; set; }

    public long EventId { get; set; }

    public Event? Event { get; set; }

    public long MediaId { get; set; }

    public Media? Media { get; set; }

    public MatchMethod Method { get; set; }

    /// <summary>0 to 1; empty for a plain rule.</summary>
    public double? Confidence { get; set; }

    /// <summary>UTC.</summary>
    public DateTime LinkedAt { get; set; }
}

/// <summary>
/// Part 8a: every decision the timeline made, so a timeline can be checked and replayed. EventId is cleared when the
/// event is thrown away by a rebuild (the row stays).
/// </summary>
public class EventLog
{
    public const int MaxNote = 500;

    public long Id { get; set; }

    public int CompanyId { get; set; }

    public int VehicleId { get; set; }

    public long? EventId { get; set; }

    public Event? Event { get; set; }

    public long? MediaId { get; set; }

    public EventLogAction Action { get; set; }

    [MaxLength(MaxNote)]
    public string? Note { get; set; }

    /// <summary>The AI call behind the decision (8b).</summary>
    public long? AiCallId { get; set; }

    /// <summary>UTC.</summary>
    public DateTime CreatedAt { get; set; }
}
