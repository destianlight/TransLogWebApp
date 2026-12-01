using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using TransLogWebApp.Data;
using TransLogWebApp.Pages.SysAdmin;
using TransLogWebApp.Security;

namespace TransLogWebApp.Pages.Company.Users;

/// <summary>
/// An Owner or Admin edits, switches off, deletes (never logged in) or resets the password of a user of his own company.
/// Users of other companies, Owners, drivers and yourself all answer "not found", even when the id is typed into the address.
/// </summary>
public class EditModel(AppDbContext db, UserManager<AppUser> users) : PageModel
{
    [BindProperty]
    public UserDetailsForm Form { get; set; } = new();

    [BindProperty]
    public bool IsActive { get; set; }

    public int UserId { get; private set; }

    public string DisplayName { get; private set; } = "";

    public DateTime? LastLoginAt { get; private set; }

    public bool LockedOut { get; private set; }

    /// <summary>A user who never logged in has no history, so he can be deleted.</summary>
    public bool CanDelete => LastLoginAt is null;

    public string[] RoleChoices => Roles.CompanyGive;

    private string _currentRole = "";

    /// <summary>A Manager looks after trucks: the Edit page shows a checklist of the company's vehicles for him.</summary>
    public bool IsManager => _currentRole == Roles.Manager;

    public record TruckRow(int Id, string Label, bool Checked, string? OtherManager);

    public List<TruckRow> Trucks { get; private set; } = [];

    /// <summary>Trucks ticked that another manager has: the page asks "Take over?" before saving.</summary>
    public List<string> TakeOverList { get; private set; } = [];

    public int[] TakeOverIds { get; private set; } = [];

    private async Task<IActionResult> ShowAsync()
    {
        if (IsManager && Trucks.Count == 0)
            await LoadTrucksAsync(null);
        return Page();
    }

    /// <summary>The company's active vehicles (and any inactive one he has) with his tick boxes. <paramref name="ticked"/> null = as saved.</summary>
    private async Task LoadTrucksAsync(HashSet<int>? ticked)
    {
        if (User.GetCompanyId() is not int companyId)
            return;
        var vehicles = await db.Vehicles.AsNoTracking()
            .Where(v => v.CompanyId == companyId && (v.IsActive || v.ManagerId == UserId))
            .OrderBy(v => v.RegistrationNo)
            .Select(v => new { v.Id, v.RegistrationNo, v.FleetNo, v.Make, v.Model, v.ManagerId, v.IsActive })
            .ToListAsync();
        var names = await db.Users.AsNoTracking()
            .Where(u => u.CompanyId == companyId)
            .ToDictionaryAsync(u => u.Id, u => u.FullName);

        Trucks = vehicles.Select(v => new TruckRow(
            v.Id,
            string.Join(" ", new[] { v.RegistrationNo, string.IsNullOrEmpty(v.FleetNo) ? null : $"({v.FleetNo})", v.IsActive ? null : "(off)" }.Where(x => x is not null)),
            ticked is null ? v.ManagerId == UserId : ticked.Contains(v.Id),
            v.ManagerId is int m && m != UserId && names.TryGetValue(m, out var other) ? other : null)).ToList();
    }

    /// <summary>Save the ticked trucks: he becomes their manager; trucks he had and no longer ticked go back to "No manager".</summary>
    public async Task<IActionResult> OnPostVehiclesAsync(int userId, int[] vehicleIds, bool confirm)
    {
        var user = await FindAsync(userId);
        if (user is null || !IsManager || User.GetCompanyId() is not int companyId)
            return NotFound();

        ModelState.Clear();
        Fill(user);

        var vehicles = await db.Vehicles
            .Where(v => v.CompanyId == companyId && (v.IsActive || v.ManagerId == userId))
            .ToListAsync();
        var ticked = vehicleIds.ToHashSet();
        ticked.IntersectWith(vehicles.Select(v => v.Id));

        var taken = vehicles.Where(v => ticked.Contains(v.Id) && v.ManagerId is not null && v.ManagerId != userId).ToList();
        if (taken.Count > 0 && !confirm)
        {
            var names = await db.Users.AsNoTracking().Where(u => u.CompanyId == companyId).ToDictionaryAsync(u => u.Id, u => u.FullName);
            TakeOverList = taken.Select(v => $"{v.RegistrationNo} (with {names.GetValueOrDefault(v.ManagerId!.Value, "another manager")})").ToList();
            TakeOverIds = ticked.ToArray();
            await LoadTrucksAsync(ticked);
            return Page();
        }

        foreach (var v in vehicles)
        {
            if (ticked.Contains(v.Id))
                v.ManagerId = userId;
            else if (v.ManagerId == userId)
                v.ManagerId = null;
        }
        await db.SaveChangesAsync();

        TempData["Message"] = "Trucks saved.";
        return LocalRedirect(PathOf(userId));
    }

    public async Task<IActionResult> OnGetAsync(int userId)
    {
        var user = await FindAsync(userId);
        if (user is null)
            return NotFound();
        Fill(user);
        return await ShowAsync();
    }

    /// <summary>Save the details, the role and the Active switch.</summary>
    public async Task<IActionResult> OnPostAsync(int userId)
    {
        var user = await FindAsync(userId);
        if (user is null)
            return NotFound();

        if (!string.IsNullOrEmpty(Form.Role) && !Roles.CompanyGive.Contains(Form.Role))
            ModelState.AddModelError("Form.Role", "Choose a role.");

        var cell = CellNumbers.Normalize(Form.Cell);
        if (!string.IsNullOrWhiteSpace(Form.Cell) && !CellNumbers.IsValid(cell))
            ModelState.AddModelError("Form.Cell", Logins.CellInvalid);

        if (!ModelState.IsValid)
            return await ShowAsync();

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
            return await ShowAsync();
        }
        await tx.CommitAsync();

        TempData["Message"] = wasActive && !IsActive
            ? "Saved. The user is switched off and is logged out within a minute."
            : "Saved.";
        return LocalRedirect(PathOf(userId));
    }

    /// <summary>Type a new password (or use Generate). The user is logged out everywhere and any lock is cleared.</summary>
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
            return await ShowAsync();
        }

        var token = await users.GeneratePasswordResetTokenAsync(user);
        var result = await users.ResetPasswordAsync(user, token, newPassword);
        if (!result.Succeeded)
        {
            foreach (var error in result.Errors)
                ModelState.AddModelError(string.Empty, error.Description);
            return await ShowAsync();
        }

        // A reset also gives a new security stamp, so the user's old logins stop working. Clear a lock from wrong tries too.
        await users.SetLockoutEndDateAsync(user, null);
        await users.ResetAccessFailedCountAsync(user);

        var site = $"{Request.Scheme}://{Request.Host}";
        TempData["Message"] = "Password changed. The user is logged out within a minute.";
        TempData["LoginDetailsName"] = user.FullName;
        TempData["LoginDetailsText"] = UserFormHelpers.LoginText(User.GetCompanyName(), site, user, newPassword);
        return LocalRedirect(PathOf(userId));
    }

    /// <summary>Only a user who never logged in.</summary>
    public async Task<IActionResult> OnPostDeleteAsync(int userId)
    {
        var user = await FindAsync(userId);
        if (user is null)
            return NotFound();

        ModelState.Clear();
        Fill(user);

        if (!CanDelete)
        {
            ModelState.AddModelError(string.Empty, "This user has logged in before, so he cannot be deleted. Switch him off instead.");
            return await ShowAsync();
        }

        var result = await users.DeleteAsync(user);
        if (!result.Succeeded)
        {
            foreach (var error in result.Errors)
                ModelState.AddModelError(string.Empty, error.Description);
            return await ShowAsync();
        }

        TempData["Message"] = $"{user.FullName} was deleted.";
        return LocalRedirect("/company/users");
    }

    private static string PathOf(int userId) => $"/company/users/{userId}";

    /// <summary>The user, only when he belongs to this company, is not the signed-in user, and has a role this page may change.</summary>
    private async Task<AppUser?> FindAsync(int userId)
    {
        if (User.GetCompanyId() is not int companyId || userId == User.GetUserId())
            return null;

        var user = await db.Users.FirstOrDefaultAsync(u => u.Id == userId && u.CompanyId == companyId);
        if (user is null)
            return null;

        var roles = await users.GetRolesAsync(user);
        var role = roles.FirstOrDefault(r => Roles.CompanyGive.Contains(r));
        // An Owner (or a driver) has no role from this list, so he is not found.
        if (role is null || roles.Contains(Roles.Owner))
            return null;

        _currentRole = role;
        UserId = user.Id;
        DisplayName = user.FullName;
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
