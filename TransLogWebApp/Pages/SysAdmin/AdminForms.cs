using System.ComponentModel.DataAnnotations;
using TransLogWebApp.Data;
using TransLogWebApp.Security;

namespace TransLogWebApp.Pages.SysAdmin;

/// <summary>A TransLog admin: no company and only the SysAdmin role, so just a name and the email he logs in with.</summary>
public class AdminDetailsForm
{
    [Required(ErrorMessage = "Enter the full name."), StringLength(150)]
    public string FullName { get; set; } = "";

    [Required(ErrorMessage = "Enter the email."), EmailAddress(ErrorMessage = "Enter a valid email."), StringLength(256)]
    public string Email { get; set; } = "";
}

public class NewAdminForm : AdminDetailsForm
{
    [Required(ErrorMessage = "Enter a password."), StringLength(100, MinimumLength = 6, ErrorMessage = "Use at least 6 characters.")]
    public string Password { get; set; } = "";
}

internal static class AdminFormHelpers
{
    /// <summary>The text for the "Copy details" box for a TransLog admin (the SysAdmin login page, no company).</summary>
    public static string LoginText(string site, AppUser user, string password) =>
        $"TransLog system admin login for {user.FullName}\nWebsite: {site}/sysadmin/login\nLogin: {user.Email}\nPassword: {password}";
}
