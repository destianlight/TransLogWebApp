using System.ComponentModel.DataAnnotations;

namespace TransLogWebApp.Data;

/// <summary>Which reverse-geocoding service supplied an address. Numeric values are permanent.</summary>
public enum AddressSource { None = 0, Geo = 1, Nominatim = 2, Geoapify = 3 }

/// <summary>Result of trying to resolve a GPS fix.</summary>
public enum GpsAddressStatus { Pending = 0, Found = 1, NothingHere = 2, Failed = 3 }

/// <summary>How a GPS address was obtained. Numeric values are permanent.</summary>
public enum AddressOutcome
{
    SavedReused = 1,
    Geo = 2,
    Nominatim = 3,
    Geoapify = 4,
    NothingHere = 5,
    Failed = 6,
}

/// <summary>Derived address information for an immutable GPS fact. One row per GPS fix.</summary>
public sealed class GpsFixAddress
{
    public long GpsFixId { get; set; }
    public GpsFix? GpsFix { get; set; }
    public GpsAddressStatus Status { get; set; } = GpsAddressStatus.Pending;
    [MaxLength(300)] public string? Address { get; set; }
    public AddressSource Source { get; set; }
    public bool Approximate { get; set; }
    public int Tries { get; set; }
    public DateTime? LastAttemptAt { get; set; }
    public DateTime? NextAttemptAt { get; set; }
    [MaxLength(600)] public string? LastError { get; set; }
}

/// <summary>Platform-wide reverse-geocode cache. Contains no driver or company information.</summary>
public sealed class KnownPlace
{
    public int Id { get; set; }
    public decimal Latitude { get; set; }
    public decimal Longitude { get; set; }
    [MaxLength(300)] public string Address { get; set; } = "";
    public AddressSource Source { get; set; }
    public bool Approximate { get; set; }
    public DateTime FoundAt { get; set; }
}


/// <summary>Audit trail for automatic and manually tested address lookups.</summary>
public sealed class AddressLookupLog
{
    public long Id { get; set; }
    public DateTime At { get; set; }
    public long? GpsFixId { get; set; }
    public int? CompanyId { get; set; }
    public decimal Latitude { get; set; }
    public decimal Longitude { get; set; }
    public AddressOutcome Outcome { get; set; }
    [MaxLength(300)] public string Address { get; set; } = "";
    [MaxLength(600)] public string Trail { get; set; } = "";
    public int Ms { get; set; }
    public int Attempt { get; set; }
}
