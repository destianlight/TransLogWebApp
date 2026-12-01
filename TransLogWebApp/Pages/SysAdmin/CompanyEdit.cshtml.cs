using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using TransLogWebApp.Data;
using CompanyEntity = TransLogWebApp.Data.Company;

namespace TransLogWebApp.Pages.SysAdmin;

public class CompanyEditModel(AppDbContext db) : PageModel
{
    public record UserRow(int Id, string FullName, string? Email, string? Cell, string Role, bool IsActive, bool LockedOut, DateTime? LastLoginAt);

    [BindProperty]
    public CompanyForm Form { get; set; } = new();

    [BindProperty]
    public bool IsActive { get; set; }

    public int Id { get; private set; }

    public string Name { get; private set; } = "";

    public List<UserRow> Users { get; private set; } = [];

    public async Task<IActionResult> OnGetAsync(int id)
    {
        var company = await db.Companies.AsNoTracking().FirstOrDefaultAsync(c => c.Id == id);
        if (company is null)
            return NotFound();

        Form = CompanyForm.From(company);
        IsActive = company.IsActive;
        await LoadAsync(company);
        return Page();
    }

    public async Task<IActionResult> OnPostAsync(int id)
    {
        var company = await db.Companies.FirstOrDefaultAsync(c => c.Id == id);
        if (company is null)
            return NotFound();

        var name = Form.Name?.Trim() ?? "";
        if (name.Length > 0 && await db.Companies.AnyAsync(c => c.Name == name && c.Id != id))
            ModelState.AddModelError("Form.Name", "A company with this name already exists.");
        if (!ModelState.IsValid)
        {
            await LoadAsync(company);
            return Page();
        }

        var wasActive = company.IsActive;
        Form.CopyTo(company);
        company.IsActive = IsActive;
        await db.SaveChangesAsync();

        if (wasActive != IsActive)
        {
            // A new security stamp makes every login cookie of the company invalid at its next check (within a minute).
            var stamp = Guid.NewGuid().ToString("N").ToUpperInvariant();
            await db.Users.Where(u => u.CompanyId == id)
                .ExecuteUpdateAsync(s => s.SetProperty(u => u.SecurityStamp, stamp));
        }

        TempData["Message"] = "Saved.";
        return LocalRedirect($"/sysadmin/companies/{id}");
    }

    private async Task LoadAsync(CompanyEntity company)
    {
        Id = company.Id;
        Name = company.Name;

        var now = DateTimeOffset.UtcNow;
        var rows = await (from u in db.Users.AsNoTracking()
                          where u.CompanyId == company.Id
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
        Users = rows.Select(r => new UserRow(r.Id, r.FullName, r.Email, r.PhoneNumber, r.Role ?? "", r.IsActive, r.LockoutEnd > now, r.LastLoginAt)).ToList();
    }
}
