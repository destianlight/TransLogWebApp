using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.RazorPages;
using TransLogWebApp.Data;
using TransLogWebApp.Security;

namespace TransLogWebApp.Pages.SysAdmin;

/// <summary>The TransLog admins (system admins): the people who run the whole app. They belong to no company.</summary>
public class AdminsModel(UserManager<AppUser> users) : PageModel
{
    public record AdminRow(int Id, string FullName, string? Email, bool IsActive, bool LockedOut, DateTime? LastLoginAt, bool IsMe);

    public List<AdminRow> Admins { get; private set; } = [];

    public async Task OnGetAsync()
    {
        var me = User.GetUserId();
        var now = DateTimeOffset.UtcNow;
        var all = await users.GetUsersInRoleAsync(Roles.SysAdmin);
        Admins = all
            .OrderBy(u => u.FullName)
            .Select(u => new AdminRow(u.Id, u.FullName, u.Email, u.IsActive, u.LockoutEnd > now, u.LastLoginAt, u.Id == me))
            .ToList();
    }
}
