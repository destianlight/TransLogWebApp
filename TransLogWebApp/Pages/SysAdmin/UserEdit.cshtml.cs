using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using TransLogWebApp.Data;
using TransLogWebApp.Security;

namespace TransLogWebApp.Pages.SysAdmin;

/// <summary>Edit, disable, delete (never logged in) and reset the password of one office user of a company.</summary>
public class UserEditModel(AppDbContext db, UserManager<AppUser> users) : PageModel
{
    [BindProperty]
    public UserDetailsForm Form { get; set; } = new();

    [BindProperty]
    public bool IsActive { get; set; }

    public int CompanyId { get; private set; }

    public string CompanyName { get; private set; } = "";

    public int UserId { get; private set; }

    public string DisplayName { get; private set; } = "";

    public DateTime CreatedAt { get; private set; }

    public DateTime? LastLoginAt { get; private set; }

    public bool LockedOut { get; private set; }

    /// <summary>A user who never logged in has no history, so he can be deleted.</summary>
    public bool CanDelete => LastLoginAt is null;

    public string[] RoleChoices => Roles.Company;

    private string _currentRole = "";

    public async Task<IActionResult> OnGetAsync(int companyId, int userId)
    {
        var user = await FindAsync(companyId, userId);
        if (user is null)
            return NotFound();
        Fill(user);
        return Page();
    }

    /// <summary>Save the details, the role and the Active switch.</summary>
    public async Task<IActionResult> OnPostAsync(int companyId, int userId)
    {
        var user = await FindAsync(companyId, userId);
        if (user is null)
            return NotFound();

        if (!string.IsNullOrEmpty(Form.Role) && !Roles.Company.Contains(Form.Role))
            ModelState.AddModelError("Form.Role", "Choose a role.");

        var cell = CellNumbers.Normalize(Form.Cell);
        if (!string.IsNullOrWhiteSpace(Form.Cell) && !CellNumbers.IsValid(cell))
            ModelState.AddModelError("Form.Cell", Logins.CellInvalid);

        if (!ModelState.IsValid)
            return Page();

        var wasActive = user.IsActive;
        user.FullName = Form.FullName.Trim();
        Logins.Apply(user, Form.Email, cell);
        user.IsActive = IsActive;

        await using var tx = await db.Database.BeginTransactionAsync();
        var result = await users.UpdateAsync(user);
        if (result.Succeeded && Form.Role != _currentRole)
        {
            result = await users.RemoveFromRoleAsync(user, _currentRole);
            if (result.Succeeded)
                result = await users.AddToRoleAsync(user, Form.Role);
            // A manager who becomes something else no longer looks after trucks: they go back to "No manager".
            if (result.Succeeded && _currentRole == Roles.Manager)
                await db.Vehicles.Where(v => v.ManagerId == user.Id).ExecuteUpdateAsync(s => s.SetProperty(v => v.ManagerId, (int?)null));
        }
        // Switching a user off gives him a new security stamp: his login cookie stops working at its next check (within a minute).
        if (result.Succeeded && wasActive != IsActive)
            result = await users.UpdateSecurityStampAsync(user);
        if (!result.Succeeded)
        {
            await tx.RollbackAsync();
            db.ChangeTracker.Clear();
            UserFormHelpers.AddErrors(ModelState, result, "Form");
            return Page();
        }
        await tx.CommitAsync();

        TempData["Message"] = wasActive && !IsActive
            ? "Saved. The user is switched off and is logged out within a minute."
            : "Saved.";
        return LocalRedirect(UserPath(companyId, userId));
    }

    /// <summary>The admin types a new password (or uses Generate). The user is logged out everywhere and any lock is cleared.</summary>
    public async Task<IActionResult> OnPostResetPasswordAsync(int companyId, int userId, string? newPassword)
    {
        var user = await FindAsync(companyId, userId);
        if (user is null)
            return NotFound();

        // This post carries only the password box: the details boxes are not part of it.
        ModelState.Clear();
        Fill(user);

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

        // A reset also gives a new security stamp, so the user's old logins stop working. Clear a lock from wrong tries too.
        await users.SetLockoutEndDateAsync(user, null);
        await users.ResetAccessFailedCountAsync(user);

        var site = $"{Request.Scheme}://{Request.Host}";
        TempData["Message"] = "Password changed. The user is logged out within a minute.";
        TempData["LoginDetailsName"] = user.FullName;
        TempData["LoginDetailsText"] = UserFormHelpers.LoginText(CompanyName, site, user, newPassword);
        return LocalRedirect(UserPath(companyId, userId));
    }

    /// <summary>Only a user who never logged in.</summary>
    public async Task<IActionResult> OnPostDeleteAsync(int companyId, int userId)
    {
        var user = await FindAsync(companyId, userId);
        if (user is null)
            return NotFound();

        ModelState.Clear();
        Fill(user);

        if (!CanDelete)
        {
            ModelState.AddModelError(string.Empty, "This user has logged in before, so he cannot be deleted. Switch him off instead.");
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
        return LocalRedirect($"/sysadmin/companies/{companyId}");
    }

    private static string UserPath(int companyId, int userId) => $"/sysadmin/companies/{companyId}/users/{userId}";

    /// <summary>The user of this company, with the page's display values set. Null for an unknown user and for drivers (handled later).</summary>
    private async Task<AppUser?> FindAsync(int companyId, int userId)
    {
        var user = await db.Users.FirstOrDefaultAsync(u => u.Id == userId && u.CompanyId == companyId);
        if (user is null)
            return null;

        var roles = await users.GetRolesAsync(user);
        var role = roles.FirstOrDefault(r => Roles.Company.Contains(r));
        if (role is null)
            return null;

        _currentRole = role;
        CompanyId = companyId;
        CompanyName = await db.Companies.Where(c => c.Id == companyId).Select(c => c.Name).FirstOrDefaultAsync() ?? "";
        UserId = user.Id;
        DisplayName = user.FullName;
        CreatedAt = user.CreatedAt;
        LastLoginAt = user.LastLoginAt;
        LockedOut = user.LockoutEnd > DateTimeOffset.UtcNow;
        return user;
    }

    /// <summary>Puts the saved values in the boxes.</summary>
    private void Fill(AppUser user)
    {
        Form = new UserDetailsForm
        {
            FullName = user.FullName,
            Email = user.Email ?? "",
            Cell = user.PhoneNumber ?? "",
            Role = _currentRole,
        };
        IsActive = user.IsActive;
    }
}
