using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using TransLogWebApp.Data;
using TransLogWebApp.Security;

namespace TransLogWebApp.Pages.Company.Users;

/// <summary>The office users of the signed-in user's own company. Owners and Admins only (see Program.cs).</summary>
public class IndexModel(AppDbContext db) : PageModel
{
    public record UserRow(int Id, string FullName, string? Email, string? Cell, string Role, bool IsActive, bool LockedOut, DateTime? LastLoginAt, bool IsMe)
    {
        /// <summary>Owners are managed by TransLog, and you change your own details through Change password.</summary>
        public bool CanEdit => !IsMe && Roles.CompanyGive.Contains(Role);
    }

    public List<UserRow> Rows { get; private set; } = [];

    public async Task<IActionResult> OnGetAsync()
    {
        if (User.GetCompanyId() is not int companyId)
            return NotFound();

        var me = User.GetUserId();
        var now = DateTimeOffset.UtcNow;
        var rows = await (from u in db.Users.AsNoTracking()
                          where u.CompanyId == companyId
                          orderby u.FullName
                          select new
                          {
                              u.Id,
                              u.FullName,
                              u.Email,
                              u.PhoneNumber,
                              u.IsActive,
                              u.LockoutEnd,
                              u.LastLoginAt,
                              Role = (from ur in db.UserRoles join r in db.Roles on ur.RoleId equals r.Id where ur.UserId == u.Id select r.Name).FirstOrDefault(),
                          }).ToListAsync();

        // Office users only: drivers are managed later, together with vehicles.
        Rows = rows
            .Where(r => r.Role is not null && Roles.Company.Contains(r.Role))
            .Select(r => new UserRow(r.Id, r.FullName, r.Email, r.PhoneNumber, r.Role!, r.IsActive, r.LockoutEnd > now, r.LastLoginAt, r.Id == me))
            .ToList();
        return Page();
    }
}
