using System.ComponentModel.DataAnnotations;
using TransLogWebApp.Data;
using TransLogWebApp.Security;

namespace TransLogWebApp.Pages.Company.Drivers;

/// <summary>A driver is a user with the Driver role: a name and a cell number (his login). The password is set separately.</summary>
public class DriverForm
{
    [Required(ErrorMessage = "Enter the full name."), StringLength(150)]
    public string FullName { get; set; } = "";

    /// <summary>Unique on the whole platform; the driver logs in with it.</summary>
    [Required(ErrorMessage = "Enter the cell number."), StringLength(25)]
    public string Cell { get; set; } = "";
}

/// <summary>A new driver: the details plus the first password.</summary>
public class NewDriverForm : DriverForm
{
    [Required(ErrorMessage = "Enter a password."), StringLength(100, MinimumLength = 6, ErrorMessage = "Use at least 6 characters.")]
    public string Password { get; set; } = "";
}

internal static class DriverHelpers
{
    /// <summary>The text for the "Copy details" box that the office sends to the driver.</summary>
    public static string LoginText(string companyName, string site, AppUser user, string password) =>
        $"TransLog login for {user.FullName}\nCompany: {companyName}\nWebsite: {site}/driver/login\nLogin: {user.PhoneNumber}\nPassword: {password}";
}
