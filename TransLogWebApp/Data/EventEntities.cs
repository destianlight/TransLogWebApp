using System.ComponentModel.DataAnnotations;

namespace TransLogWebApp.Data;

/// <summary>
/// A heading that event types are listed under (Driver &amp; Travel, Cargo, ...). Kept by TransLog (system admin) only.
/// Never deleted, only switched off.
/// </summary>
public class EventGroup
{
    public int Id { get; set; }

    [MaxLength(60)]
    public string Name { get; set; } = "";

    /// <summary>Lowest first.</summary>
    public int SortOrder { get; set; }

    public bool IsActive { get; set; } = true;

    /// <summary>UTC.</summary>
    public DateTime CreatedAt { get; set; }
}

/// <summary>
/// One kind of event on the timeline (Rest, Load, Weighbridge, ...). One global list for all companies, kept by TransLog
/// (system admin) only. A type belongs to exactly one group. Never deleted, only switched off: it stays on what already
/// has it.
/// </summary>
public class EventType
{
    public int Id { get; set; }

    public int GroupId { get; set; }

    public EventGroup? Group { get; set; }

    /// <summary>Short fixed code the analysis refers to, for example "TrafficDelay". Letters and digits only. Never changes.</summary>
    [MaxLength(30)]
    public string Code { get; set; } = "";

    /// <summary>What people see, for example "Traffic Delay".</summary>
    [MaxLength(60)]
    public string Name { get; set; } = "";

    /// <summary>One line on what the type is, for example "Queue or gate, nothing else visible".</summary>
    [MaxLength(200)]
    public string? Description { get; set; }

    /// <summary>True = a Moment (one point in time, no length, for example Toll Gate). False = a Span (has a start and an end). Never changes.</summary>
    public bool IsMoment { get; set; }

    /// <summary>Metres. Wider than the global distance cut-off for this type only. Empty = use the global cut-off. Spans only.</summary>
    public int? DistanceMetres { get; set; }

    public bool IsActive { get; set; } = true;

    /// <summary>A locked type (Unknown) cannot be switched off or limited to certain companies: the analysis needs it as a fallback.</summary>
    public bool IsLocked { get; set; }

    /// <summary>Lowest first, inside the group.</summary>
    public int SortOrder { get; set; }

    /// <summary>UTC.</summary>
    public DateTime CreatedAt { get; set; }
}

/// <summary>
/// "This type is only for this company". A type with no rows here is available to every company; a type with rows is
/// available only to the companies listed.
/// </summary>
public class EventTypeCompany
{
    public int EventTypeId { get; set; }

    public EventType? EventType { get; set; }

    public int CompanyId { get; set; }

    public Company? Company { get; set; }
}
