using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using TransLogWebApp.Data;
using TransLogWebApp.Security;

namespace TransLogWebApp.Pages.Company.Drivers;

/// <summary>The drivers of the signed-in user's own company. Owner, Admin and Manager only (see Program.cs).</summary>
public class IndexModel(AppDbContext db) : PageModel
{
    public record DriverRow(int Id, string FullName, string? Cell, string? PhotoPath, bool IsActive, DateTimeOffset? LockoutEnd, DateTime? LastLoginAt);

    public List<DriverRow> Rows { get; private set; } = [];

    public async Task<IActionResult> OnGetAsync()
    {
        if (User.GetCompanyId() is not int companyId)
            return NotFound();

        Rows = await (from u in db.Users.AsNoTracking()
                      join ur in db.UserRoles on u.Id equals ur.UserId
                      join r in db.Roles on ur.RoleId equals r.Id
                      where u.CompanyId == companyId && r.Name == Roles.Driver
                      orderby u.FullName
                      select new DriverRow(u.Id, u.FullName, u.PhoneNumber, u.PhotoPath, u.IsActive, u.LockoutEnd, u.LastLoginAt)).ToListAsync();
        return Page();
    }
}
