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

    /// <summary>UTC.</summary>
    public DateTime CreatedAt { get; set; }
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
