using System.ComponentModel.DataAnnotations;

namespace TransLogWebApp.Data;

/// <summary>
/// A kind of vehicle, for example "Truck tractor" or "Rigid truck". Made and changed by TransLog (system admin) only;
/// a company picks one for each of its vehicles. Never deleted, only switched off: a switched-off type stays on the
/// vehicles that have it but is not offered for new choices.
/// </summary>
public class VehicleType
{
    public int Id { get; set; }

    /// <summary>Unique across TransLog.</summary>
    [MaxLength(60)]
    public string Name { get; set; } = "";

    public bool IsActive { get; set; } = true;

    /// <summary>UTC.</summary>
    public DateTime CreatedAt { get; set; }
}

/// <summary>
/// A kind of trailer, for example "Side tipper" or "Flat deck". Made and changed by TransLog (system admin) only;
/// a company picks one for each of its trailers. Never deleted, only switched off.
/// Later this can say which vehicle types may pull which trailer types.
/// </summary>
public class TrailerType
{
    public int Id { get; set; }

    /// <summary>Unique across TransLog.</summary>
    [MaxLength(60)]
    public string Name { get; set; } = "";

    public bool IsActive { get; set; } = true;

    /// <summary>UTC.</summary>
    public DateTime CreatedAt { get; set; }
}

/// <summary>A trailer of a company. Never deleted, only switched off.</summary>
public class Trailer
{
    public int Id { get; set; }

    public int CompanyId { get; set; }

    public Company? Company { get; set; }

    /// <summary>Upper case letters and digits only ("LLT587NW"). Unique within the company.</summary>
    [MaxLength(20)]
    public string RegistrationNo { get; set; } = "";

    /// <summary>The company's own number for the trailer, for example "TR4".</summary>
    [MaxLength(30)]
    public string? FleetNo { get; set; }

    /// <summary>The kind of trailer, chosen from the list TransLog keeps. Empty = not chosen yet.</summary>
    public int? TrailerTypeId { get; set; }

    public TrailerType? TrailerType { get; set; }

    [MaxLength(50)]
    public string? Make { get; set; }

    [MaxLength(50)]
    public string? Model { get; set; }

    public DateOnly? LicenceDiscExpiry { get; set; }

    public DateOnly? RoadworthyExpiry { get; set; }

    public bool IsActive { get; set; } = true;

    /// <summary>UTC.</summary>
    public DateTime CreatedAt { get; set; }

    /// <summary>"Afrit Tri-axle", or "" when nothing is set.</summary>
    public string MakeAndModel =>
        string.Join(" ", new[] { Make, Model }.Where(x => !string.IsNullOrWhiteSpace(x)));
}

/// <summary>
/// One period during which a trailer was hitched to a vehicle. A link is open while UnlinkedAt is empty.
/// Rows are never deleted, so the history shows which trailer was behind which vehicle when. The database allows
/// one open link per vehicle (one trailer at a time) and one per trailer.
/// </summary>
public class VehicleTrailerLink
{
    public int Id { get; set; }

    public int CompanyId { get; set; }

    public int VehicleId { get; set; }

    public Vehicle? Vehicle { get; set; }

    public int TrailerId { get; set; }

    public Trailer? Trailer { get; set; }

    /// <summary>UTC.</summary>
    public DateTime LinkedAt { get; set; }

    /// <summary>UTC. Empty while the link is open.</summary>
    public DateTime? UnlinkedAt { get; set; }

    public LinkSource LinkedBy { get; set; }

    /// <summary>The user who made the link (no database link, so a deleted user leaves the history alone).</summary>
    public int? LinkedByUserId { get; set; }

    public int? UnlinkedByUserId { get; set; }
}
