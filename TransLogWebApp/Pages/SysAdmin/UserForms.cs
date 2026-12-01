using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using TransLogWebApp.Data;
using TransLogWebApp.Security;

namespace TransLogWebApp.Pages.SysAdmin;

/// <summary>An office user of a company: what the admin can change on the Edit page.</summary>
public class UserDetailsForm
{
    [Required(ErrorMessage = "Enter the full name."), StringLength(150)]
    public string FullName { get; set; } = "";

    [Required(ErrorMessage = "Enter the email."), EmailAddress(ErrorMessage = "Enter a valid email."), StringLength(256)]
    public string Email { get; set; } = "";

    /// <summary>Unique on the whole platform; also works as the login.</summary>
    [Required(ErrorMessage = "Enter the cell number."), StringLength(25)]
    public string Cell { get; set; } = "";

    [Required(ErrorMessage = "Choose a role.")]
    public string Role { get; set; } = "";
}

/// <summary>A new office user: the details plus the first password.</summary>
public class NewUserForm : UserDetailsForm
{
    [Required(ErrorMessage = "Enter a password."), StringLength(100, MinimumLength = 6, ErrorMessage = "Use at least 6 characters.")]
    public string Password { get; set; } = "";
}

internal static class UserFormHelpers
{
    /// <summary>Puts Identity's errors next to the box they belong to (cell, email, password); the rest go to the top.</summary>
    public static void AddErrors(ModelStateDictionary state, IdentityResult result, string prefix)
    {
        foreach (var error in result.Errors)
        {
            var key = error.Code switch
            {
                "DuplicateCell" or "InvalidCell" => $"{prefix}.Cell",
                "DuplicateEmail" or "InvalidEmail" => $"{prefix}.Email",
                "DuplicateUserName" or "InvalidUserName" => $"{prefix}.Email",
                _ when error.Code.StartsWith("Password", StringComparison.Ordinal) => $"{prefix}.Password",
                _ => string.Empty,
            };
            state.AddModelError(key, error.Description);
        }
    }

    /// <summary>The text for the "Copy details" box that the admin sends to the user.</summary>
    public static string LoginText(string companyName, string site, AppUser user, string password) =>
        $"TransLog login for {user.FullName}\nCompany: {companyName}\nWebsite: {site}/company/login\nLogin: {Logins.Describe(user)}\nPassword: {password}";
}
