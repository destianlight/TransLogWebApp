using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using TransLogWebApp.Data;
using TransLogWebApp.Security;

namespace TransLogWebApp.Pages.SysAdmin;

/// <summary>
/// Edit, switch off, delete (never logged in) and reset the password of a TransLog admin. You cannot switch yourself off,
/// delete yourself or reset your own password here (use Change password in the menu), so there is always one admin left.
/// </summary>
public class AdminEditModel(AppDbContext db, UserManager<AppUser> users) : PageModel
{
    [BindProperty]
    public AdminDetailsForm Form { get; set; } = new();

    [BindProperty]
    public bool IsActive { get; set; }

    public int UserId { get; private set; }

    public string DisplayName { get; private set; } = "";

    public bool IsMe { get; private set; }

    public DateTime? LastLoginAt { get; private set; }

    public bool LockedOut { get; private set; }

    public bool CanDelete => !IsMe && LastLoginAt is null;

    public async Task<IActionResult> OnGetAsync(int userId)
    {
        var user = await FindAsync(userId);
        if (user is null)
            return NotFound();
        Fill(user);
        return Page();
    }

    public async Task<IActionResult> OnPostAsync(int userId)
    {
        var user = await FindAsync(userId);
        if (user is null)
            return NotFound();

        if (!ModelState.IsValid)
            return Page();

        // Your own account always stays on.
        var active = IsMe || IsActive;
        var wasActive = user.IsActive;
        user.FullName = Form.FullName.Trim();
        Logins.Apply(user, Form.Email, user.PhoneNumber);
        user.IsActive = active;

        await using var tx = await db.Database.BeginTransactionAsync();
        var result = await users.UpdateAsync(user);
        // Switching an admin off gives him a new security stamp: his login cookie stops working within a minute.
        if (result.Succeeded && wasActive != active)
            result = await users.UpdateSecurityStampAsync(user);
        if (!result.Succeeded)
        {
            await tx.RollbackAsync();
            db.ChangeTracker.Clear();
            UserFormHelpers.AddErrors(ModelState, result, "Form");
            return Page();
        }
        await tx.CommitAsync();

        TempData["Message"] = wasActive && !active
            ? "Saved. The admin is switched off and is logged out within a minute."
            : "Saved.";
        return LocalRedirect(PathOf(userId));
    }

    public async Task<IActionResult> OnPostResetPasswordAsync(int userId, string? newPassword)
    {
        var user = await FindAsync(userId);
        if (user is null)
            return NotFound();

        ModelState.Clear();
        Fill(user);

        if (IsMe)
        {
            ModelState.AddModelError(string.Empty, "Use Change password in the menu for your own password.");
            return Page();
        }
        if (string.IsNullOrEmpty(newPassword) || newPassword.Length < 6)
        {
            ModelState.AddModelError(string.Empty, "Enter a new password of at least 6 characters.");
            return Page();
        }

        var token = await users.GeneratePasswordResetTokenAsync(user);
        var result = await users.ResetPasswordAsync(user, token, newPassword);
        if (!result.Succeeded)
        {
            foreach (var error in result.Errors)
                ModelState.AddModelError(string.Empty, error.Description);
            return Page();
        }

        // The reset also gave a new security stamp, so his old logins stop working. Clear a lock from wrong tries too.
        await users.SetLockoutEndDateAsync(user, null);
        await users.ResetAccessFailedCountAsync(user);

        var site = $"{Request.Scheme}://{Request.Host}";
        TempData["Message"] = "Password changed. The admin is logged out within a minute.";
        TempData["LoginDetailsName"] = user.FullName;
        TempData["LoginDetailsText"] = AdminFormHelpers.LoginText(site, user, newPassword);
        return LocalRedirect(PathOf(userId));
    }

    public async Task<IActionResult> OnPostDeleteAsync(int userId)
    {
        var user = await FindAsync(userId);
        if (user is null)
            return NotFound();

        ModelState.Clear();
        Fill(user);

        if (!CanDelete)
        {
            ModelState.AddModelError(string.Empty, "This admin has logged in before (or is you), so he cannot be deleted. Switch him off instead.");
            return Page();
        }

        var result = await users.DeleteAsync(user);
        if (!result.Succeeded)
        {
            foreach (var error in result.Errors)
                ModelState.AddModelError(string.Empty, error.Description);
            return Page();
        }

        TempData["Message"] = $"{user.FullName} was deleted.";
        return LocalRedirect("/sysadmin/admins");
    }

    private static string PathOf(int userId) => $"/sysadmin/admins/{userId}";

    /// <summary>The TransLog admin with this id (a company user answers "not found"), with the page's display values set.</summary>
    private async Task<AppUser?> FindAsync(int userId)
    {
        var user = await db.Users.FirstOrDefaultAsync(u => u.Id == userId && u.CompanyId == null);
        if (user is null || !await users.IsInRoleAsync(user, Roles.SysAdmin))
            return null;

        UserId = user.Id;
        DisplayName = user.FullName;
        IsMe = user.Id == User.GetUserId();
        LastLoginAt = user.LastLoginAt;
        LockedOut = user.LockoutEnd > DateTimeOffset.UtcNow;
        return user;
    }

    private void Fill(AppUser user)
    {
        Form = new AdminDetailsForm { FullName = user.FullName, Email = user.Email ?? "" };
        IsActive = user.IsActive;
    }
}
