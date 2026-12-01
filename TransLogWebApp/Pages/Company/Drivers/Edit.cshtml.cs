using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using TransLogWebApp.Data;
using TransLogWebApp.Fleet;
using TransLogWebApp.Pages.SysAdmin;
using TransLogWebApp.Security;
using TransLogWebApp.Storage;

namespace TransLogWebApp.Pages.Company.Drivers;

/// <summary>
/// An Owner, Admin or Manager changes a driver of his own company: details, photo, Active switch, new password,
/// or delete (only when he never logged in). Users of other companies, office users and drivers' ids typed into the
/// address all answer "not found".
/// </summary>
public class EditModel(AppDbContext db, UserManager<AppUser> users, PhotoService photos, LinkService links) : PageModel
{
    [BindProperty]
    public DriverForm Form { get; set; } = new();

    [BindProperty]
    public bool IsActive { get; set; }

    public int UserId { get; private set; }

    public string DisplayName { get; private set; } = "";

    public string? PhotoPath { get; private set; }

    public DateTime? LastLoginAt { get; private set; }

    public bool LockedOut { get; private set; }

    /// <summary>The vehicle he has now.</summary>
    public CurrentLinkInfo? CurrentVehicle { get; private set; }

    private bool _hasLinks;

    /// <summary>A driver who never logged in and was never linked to a vehicle has no history, so he can be deleted.</summary>
    public bool CanDelete => LastLoginAt is null && !_hasLinks;

    /// <summary>The photo box: the office uses the back camera.</summary>
    public PhotoBox Photo => new(UserId, PhotoPath, DisplayName, $"/company/drivers/{UserId}?handler=Photo", $"/company/drivers/{UserId}", "environment");

    public async Task<IActionResult> OnGetAsync(int userId)
    {
        var user = await FindAsync(userId);
        if (user is null)
            return NotFound();
        Fill(user);
        return Page();
    }

    /// <summary>Save the details and the Active switch.</summary>
    public async Task<IActionResult> OnPostAsync(int userId)
    {
        var user = await FindAsync(userId);
        if (user is null)
            return NotFound();

        var cell = CellNumbers.Normalize(Form.Cell);
        if (!string.IsNullOrWhiteSpace(Form.Cell) && !CellNumbers.IsValid(cell))
            ModelState.AddModelError("Form.Cell", Logins.CellInvalid);

        if (!ModelState.IsValid)
            return Page();

        var wasActive = user.IsActive;
        user.FullName = Form.FullName.Trim();
        Logins.Apply(user, user.Email, cell);
        user.IsActive = IsActive;

        await using var tx = await db.Database.BeginTransactionAsync();
        var result = await users.UpdateAsync(user);
        // Switching a driver off gives him a new security stamp: his login stops working at its next check (within a minute).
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

        // A driver who is switched off has no vehicle any more.
        if (wasActive && !IsActive && User.GetCompanyId() is int linkCompanyId)
            await links.UnlinkDriverAsync(linkCompanyId, user.Id, User.GetUserId());

        TempData["Message"] = wasActive && !IsActive
            ? "Saved. The driver is switched off and is logged out within a minute."
            : "Saved.";
        return LocalRedirect(PathOf(userId));
    }

    /// <summary>The photo box posts the small square JPEG here.</summary>
    public async Task<IActionResult> OnPostPhotoAsync(int userId)
    {
        var user = await FindAsync(userId);
        if (user is null)
            return NotFound();

        var (photo, error) = await PhotoService.ReadAsync(Request);
        if (photo is null)
            return BadRequest(new { ok = false, error });
        if (await photos.SaveAsync(user, photo) is { } problem)
            return BadRequest(new { ok = false, error = problem });

        TempData["Message"] = "Photo saved.";
        return new JsonResult(new { ok = true });
    }

    public async Task<IActionResult> OnPostRemovePhotoAsync(int userId)
    {
        var user = await FindAsync(userId);
        if (user is null)
            return NotFound();

        await photos.RemoveAsync(user);
        TempData["Message"] = "Photo removed.";
        return LocalRedirect(PathOf(userId));
    }

    /// <summary>Type a new password (or use Generate). The driver is logged out everywhere and any lock is cleared.</summary>
    public async Task<IActionResult> OnPostResetPasswordAsync(int userId, string? newPassword)
    {
        var user = await FindAsync(userId);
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

        // A reset also gives a new security stamp, so the old logins stop working. Clear a lock from wrong tries too.
        await users.SetLockoutEndDateAsync(user, null);
        await users.ResetAccessFailedCountAsync(user);

        var site = $"{Request.Scheme}://{Request.Host}";
        TempData["Message"] = "Password changed. The driver is logged out within a minute.";
        TempData["LoginDetailsName"] = user.FullName;
        TempData["LoginDetailsText"] = DriverHelpers.LoginText(User.GetCompanyName(), site, user, newPassword);
        return LocalRedirect(PathOf(userId));
    }

    /// <summary>Only a driver who never logged in.</summary>
    public async Task<IActionResult> OnPostDeleteAsync(int userId)
    {
        var user = await FindAsync(userId);
        if (user is null)
            return NotFound();

        ModelState.Clear();
        Fill(user);

        if (!CanDelete)
        {
            ModelState.AddModelError(string.Empty, "This driver has a history (a login or a vehicle), so he cannot be deleted. Switch him off instead.");
            return Page();
        }

        var photoPath = user.PhotoPath;
        var result = await users.DeleteAsync(user);
        if (!result.Succeeded)
        {
            foreach (var error in result.Errors)
                ModelState.AddModelError(string.Empty, error.Description);
            return Page();
        }
        photos.DeleteFile(photoPath);

        TempData["Message"] = $"{user.FullName} was deleted.";
        return LocalRedirect("/company/drivers");
    }

    private static string PathOf(int userId) => $"/company/drivers/{userId}";

    /// <summary>The driver, only when he belongs to this company and has the Driver role.</summary>
    private async Task<AppUser?> FindAsync(int userId)
    {
        if (User.GetCompanyId() is not int companyId)
            return null;

        var user = await db.Users.FirstOrDefaultAsync(u => u.Id == userId && u.CompanyId == companyId);
        if (user is null || !await users.IsInRoleAsync(user, Roles.Driver))
            return null;

        UserId = user.Id;
        DisplayName = user.FullName;
        PhotoPath = user.PhotoPath;
        LastLoginAt = user.LastLoginAt;
        LockedOut = user.LockoutEnd > DateTimeOffset.UtcNow;
        _hasLinks = await db.DriverVehicleLinks.AnyAsync(l => l.DriverId == user.Id);
        CurrentVehicle = await links.CurrentAsync(user.Id);
        return user;
    }

    /// <summary>Puts the saved values in the boxes.</summary>
    private void Fill(AppUser user)
    {
        Form = new DriverForm { FullName = user.FullName, Cell = user.PhoneNumber ?? "" };
        IsActive = user.IsActive;
    }
}
