using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace TransLogWebApp.Security;

/// <summary>What the three login pages (driver, company, system admin) have in common.</summary>
[AllowAnonymous]
public abstract class LoginPageBase(LoginService logins, LoginArea page) : PageModel
{
    /// <summary>An email or a cell number (an email only, for the system admin page).</summary>
    [BindProperty, Required(ErrorMessage = "Enter your login."), StringLength(256)]
    public string Login { get; set; } = "";

    [BindProperty, Required(ErrorMessage = "Enter your password."), DataType(DataType.Password)]
    public string Password { get; set; } = "";

    [BindProperty(SupportsGet = true)]
    public string? ReturnUrl { get; set; }

    public string? Error { get; private set; }

    /// <summary>Set with <see cref="Error"/> when the user belongs to another login page.</summary>
    public string? ErrorLinkUrl { get; private set; }

    public string? ErrorLinkText { get; private set; }

    /// <summary>One message for every failure, so nobody can find out which logins exist.</summary>
    protected abstract string FailedText { get; }

    public IActionResult OnGet() =>
        User.Identity?.IsAuthenticated == true ? LocalRedirect(User.HomePath()) : Page();

    public async Task<IActionResult> OnPostAsync()
    {
        if (!ModelState.IsValid)
            return Page();

        var result = await logins.SignInAsync(Login, Password, page);
        switch (result.Outcome)
        {
            case LoginOutcome.Ok:
                // Only an address inside the user's own area is a good place to return to.
                if (!string.IsNullOrEmpty(ReturnUrl) && Url.IsLocalUrl(ReturnUrl) && ReturnUrl.StartsWith(HomeOf(page), StringComparison.OrdinalIgnoreCase))
                    return LocalRedirect(ReturnUrl);
                return LocalRedirect(HomeOf(page));

            case LoginOutcome.LockedOut:
                Error = "Too many attempts. Try again in 10 minutes.";
                return Page();

            case LoginOutcome.WrongPage when result.UserArea == LoginArea.Driver && page == LoginArea.Company:
                Error = "Drivers log in on the driver login page.";
                ErrorLinkUrl = "/driver/login";
                ErrorLinkText = "Go to the driver login";
                return Page();

            case LoginOutcome.WrongPage when result.UserArea == LoginArea.Company && page == LoginArea.Driver:
                Error = "This is the office login page, not the driver one.";
                ErrorLinkUrl = "/company/login";
                ErrorLinkText = "Go to the office login";
                return Page();

            default:
                // Includes system admins on the wrong page: they are not told where their page is.
                Error = FailedText;
                return Page();
        }
    }

    private static string HomeOf(LoginArea area) => area switch
    {
        LoginArea.Driver => "/driver",
        LoginArea.SysAdmin => "/sysadmin",
        _ => "/company",
    };
}
