using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Identity;

namespace TransLogWebApp.Data;

/// <summary>A transport company that uses TransLog. Created by TransLog system admins.</summary>
public class Company
{
    public int Id { get; set; }

    /// <summary>Unique across TransLog.</summary>
    [MaxLength(150)]
    public string Name { get; set; } = "";

    [MaxLength(30)]
    public string? RegistrationNo { get; set; }

    [MaxLength(30)]
    public string? VatNo { get; set; }

    /// <summary>The company's own email (optional). The Owner logs in with his own email.</summary>
    [MaxLength(256)]
    public string? Email { get; set; }

    [MaxLength(30)]
    public string? Phone { get; set; }

    [MaxLength(300)]
    public string? Address { get; set; }

    public bool IsActive { get; set; } = true;

    /// <summary>Who may choose a vehicle for a driver. Set by the Owner on the company settings page.</summary>
    public DriverLinking DriverLinking { get; set; } = DriverLinking.DriversAndCompany;

    /// <summary>UTC.</summary>
    public DateTime CreatedAt { get; set; }
}

/// <summary>Who may link a driver to a vehicle. Stored as a number; never reorder.</summary>
public enum DriverLinking
{
    /// <summary>The office, and the driver himself on his phone.</summary>
    DriversAndCompany = 0,

    /// <summary>Only the office.</summary>
    CompanyOnly = 1,
}

/// <summary>A login: TransLog staff (no company), or an office user or driver of a company.</summary>
public class AppUser : IdentityUser<int>
{
    [MaxLength(150)]
    public string FullName { get; set; } = "";

    /// <summary>Null for TransLog system admins.</summary>
    public int? CompanyId { get; set; }

    public Company? Company { get; set; }

    /// <summary>False = disabled: cannot log in, and is logged out within a minute.</summary>
    public bool IsActive { get; set; } = true;

    /// <summary>UTC.</summary>
    public DateTime CreatedAt { get; set; }

    /// <summary>UTC. Last successful login.</summary>
    public DateTime? LastLoginAt { get; set; }

    /// <summary>Profile photo (drivers for now): path of a small JPEG under the files folder, for example "photos/12/34/abc.jpg". Null = no photo.</summary>
    [MaxLength(200)]
    public string? PhotoPath { get; set; }
}

public class AppRole : IdentityRole<int>
{
    public AppRole() { }

    public AppRole(string name) : base(name) { }
}

/// <summary>One row for every login try, good or bad, with what we can learn about the device (for analytics later).</summary>
public class LoginLog
{
    public long Id { get; set; }

    /// <summary>UTC.</summary>
    public DateTime At { get; set; }

    /// <summary>Null when nobody has the typed email or cell number.</summary>
    public int? UserId { get; set; }

    /// <summary>What was typed in the login box (cut to 100 characters). Never the password.</summary>
    [MaxLength(100)]
    public string LoginText { get; set; } = "";

    /// <summary>Which login page was used: Driver, Company or SysAdmin.</summary>
    [MaxLength(20)]
    public string Page { get; set; } = "";

    public bool Success { get; set; }

    /// <summary>Ok, UnknownUser, Disabled, WrongPassword, LockedOut or WrongPage.</summary>
    [MaxLength(30)]
    public string Outcome { get; set; } = "";

    [MaxLength(45)]
    public string? Ip { get; set; }

    [MaxLength(100)]
    public string? PhoneModel { get; set; }

    /// <summary>Sent by the driver app later (header X-App-Version). Empty for the website.</summary>
    [MaxLength(30)]
    public string? AppVersion { get; set; }

    [MaxLength(400)]
    public string? UserAgent { get; set; }
}

/// <summary>A vehicle of a company. Never deleted, only switched off.</summary>
public class Vehicle
{
    public int Id { get; set; }

    public int CompanyId { get; set; }

    public Company? Company { get; set; }

    /// <summary>Upper case letters and digits only ("LLT587NW"). Unique within the company.</summary>
    [MaxLength(20)]
    public string RegistrationNo { get; set; } = "";

    /// <summary>The company's own number for the vehicle, for example "T12".</summary>
    [MaxLength(30)]
    public string? FleetNo { get; set; }

    /// <summary>The kind of vehicle, chosen from the list TransLog keeps. Empty = not chosen yet.</summary>
    public int? VehicleTypeId { get; set; }

    public VehicleType? VehicleType { get; set; }

    [MaxLength(50)]
    public string? Make { get; set; }

    /// <summary>The model family, for example "Actros".</summary>
    [MaxLength(50)]
    public string? Model { get; set; }

    /// <summary>The exact version, for example "2645 LS".</summary>
    [MaxLength(50)]
    public string? Variant { get; set; }

    public DateOnly? LicenceDiscExpiry { get; set; }

    public DateOnly? RoadworthyExpiry { get; set; }

    /// <summary>The office user (role Manager) who looks after this truck. At most one; null = no manager.</summary>
    public int? ManagerId { get; set; }

    public AppUser? Manager { get; set; }

    public bool IsActive { get; set; } = true;

    /// <summary>UTC.</summary>
    public DateTime CreatedAt { get; set; }

    /// <summary>"Mercedes-Benz Actros 2645 LS", or "" when nothing is set.</summary>
    public string MakeAndModel =>
        string.Join(" ", new[] { Make, Model, Variant }.Where(x => !string.IsNullOrWhiteSpace(x)));
}

/// <summary>Who made a link. Stored as a number; never reorder.</summary>
public enum LinkSource
{
    /// <summary>The driver picked the vehicle on his own phone.</summary>
    Driver = 0,

    /// <summary>The office did.</summary>
    Company = 1,
}

/// <summary>
/// One period during which a driver drove a vehicle. A link is open while UnlinkedAt is empty.
/// Rows are never deleted, so the history shows who drove which vehicle when. The database allows
/// one open link per driver and one per vehicle.
/// </summary>
public class DriverVehicleLink
{
    public int Id { get; set; }

    public int CompanyId { get; set; }

    /// <summary>The driver is a user with the Driver role.</summary>
    public int DriverId { get; set; }

    public AppUser? Driver { get; set; }

    public int VehicleId { get; set; }

    public Vehicle? Vehicle { get; set; }

    /// <summary>UTC.</summary>
    public DateTime LinkedAt { get; set; }

    /// <summary>UTC. Empty while the link is open.</summary>
    public DateTime? UnlinkedAt { get; set; }

    public LinkSource LinkedBy { get; set; }

    /// <summary>The user who made the link (no database link, so a deleted user leaves the history alone).</summary>
    public int? LinkedByUserId { get; set; }

    public int? UnlinkedByUserId { get; set; }
}
