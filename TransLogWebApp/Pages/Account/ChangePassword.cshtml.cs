using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using TransLogWebApp.Data;

namespace TransLogWebApp.Pages.Account;

/// <summary>Any logged-in user changes his own password whenever he likes (no forced change).</summary>
public class ChangePasswordModel(UserManager<AppUser> users, SignInManager<AppUser> signIn) : PageModel
{
    [BindProperty, Required(ErrorMessage = "Enter your current password."), DataType(DataType.Password)]
    public string Current { get; set; } = "";

    [BindProperty, Required(ErrorMessage = "Enter a new password."), DataType(DataType.Password)]
    public string NewPassword { get; set; } = "";

    [BindProperty, Required(ErrorMessage = "Type the new password again."), DataType(DataType.Password)]
    public string Confirm { get; set; } = "";

    public bool Done { get; private set; }

    public List<string> Errors { get; } = [];

    public void OnGet() { }

    public async Task<IActionResult> OnPostAsync()
    {
        if (!ModelState.IsValid)
            return Page();
        if (NewPassword != Confirm)
        {
            Errors.Add("The two new passwords are not the same.");
            return Page();
        }

        var user = await users.GetUserAsync(User);
        if (user is null)
            return Challenge();

        var result = await users.ChangePasswordAsync(user, Current, NewPassword);
        if (!result.Succeeded)
        {
            Errors.AddRange(result.Errors.Select(e => e.Code == "PasswordMismatch" ? "Your current password is not right." : e.Description));
            return Page();
        }

        // The change gave the user a new security stamp (other devices are logged out); sign this one in again with it.
        await signIn.RefreshSignInAsync(user);
        Done = true;
        ModelState.Clear();
        return Page();
    }
}
