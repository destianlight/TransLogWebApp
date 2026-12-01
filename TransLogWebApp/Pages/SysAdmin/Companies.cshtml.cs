using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using TransLogWebApp.Data;
using TransLogWebApp.Security;
using CompanyEntity = TransLogWebApp.Data.Company;

namespace TransLogWebApp.Pages.SysAdmin;

/// <summary>TransLog staff make companies here, each with its Owner (companies cannot register themselves).</summary>
public class CompaniesModel(AppDbContext db, UserManager<AppUser> users) : PageModel
{
    public record Row(int Id, string Name, string Email, bool IsActive, string OwnerName, string OwnerLogin, int UserCount);

    public class NewCompany
    {
        [Required(ErrorMessage = "Enter the company name."), StringLength(150)]
        public string CompanyName { get; set; } = "";

        [Required(ErrorMessage = "Enter the company email."), EmailAddress(ErrorMessage = "That is not a good email."), StringLength(256)]
        public string Email { get; set; } = "";

        [Required(ErrorMessage = "Enter the Owner's name."), StringLength(150)]
        public string OwnerName { get; set; } = "";

        [Required(ErrorMessage = "Enter the Owner's cell number."), StringLength(30)]
        public string Cell { get; set; } = "";

        [Required(ErrorMessage = "Type a password for the Owner."), StringLength(100, MinimumLength = 6, ErrorMessage = "At least 6 characters.")]
        public string Password { get; set; } = "";
    }

    [BindProperty]
    public NewCompany Input { get; set; } = new();

    public List<Row> Rows { get; private set; } = [];

    /// <summary>The login details to send to the new Owner. Shown once, right after the company is made.</summary>
    public string? CopyText { get; private set; }

    public string? Message { get; private set; }

    public List<string> Errors { get; } = [];

    public async Task OnGetAsync() => await LoadAsync();

    public async Task<IActionResult> OnPostCreateAsync()
    {
        if (!ModelState.IsValid)
        {
            await LoadAsync();
            return Page();
        }

        var name = Input.CompanyName.Trim();
        var email = Input.Email.Trim();
        var cell = CellNumbers.Normalize(Input.Cell);

        if (await db.Companies.AnyAsync(c => c.Name == name))
            Errors.Add("A company with this name already exists.");
        if (!CellNumbers.IsValid(cell))
            Errors.Add(Logins.CellInvalid);
        if (Errors.Count > 0)
        {
            await LoadAsync();
            return Page();
        }

        await using var tx = await db.Database.BeginTransactionAsync();
        var company = new CompanyEntity { Name = name, Email = email, IsActive = true, CreatedAt = DateTime.UtcNow };
        db.Companies.Add(company);
        await db.SaveChangesAsync();

        var owner = new AppUser { FullName = Input.OwnerName.Trim(), CompanyId = company.Id, IsActive = true, CreatedAt = DateTime.UtcNow };
        Logins.Apply(owner, email, cell);
        var created = await users.CreateAsync(owner, Input.Password);
        if (!created.Succeeded)
        {
            await tx.RollbackAsync();
            db.ChangeTracker.Clear();
            Errors.AddRange(created.Errors.Select(e => e.Description));
            await LoadAsync();
            return Page();
        }
        await users.AddToRoleAsync(owner, Roles.Owner);
        await tx.CommitAsync();

        var site = $"{Request.Scheme}://{Request.Host}";
        CopyText = $"TransLog login for {name}\n{site}/company/login\nLogin: {Logins.Describe(owner)}\nPassword: {Input.Password}";
        Message = $"{name} was made.";
        ModelState.Clear();
        Input = new();
        await LoadAsync();
        return Page();
    }

    /// <summary>Disable or enable a company. Its users are logged out within a minute.</summary>
    public async Task<IActionResult> OnPostToggleAsync(int id)
    {
        var company = await db.Companies.FirstOrDefaultAsync(c => c.Id == id);
        if (company is not null)
        {
            company.IsActive = !company.IsActive;
            await db.SaveChangesAsync();

            // A new security stamp makes every login cookie of the company invalid at its next check.
            var stamp = Guid.NewGuid().ToString("N").ToUpperInvariant();
            await db.Users.Where(u => u.CompanyId == id)
                .ExecuteUpdateAsync(s => s.SetProperty(u => u.SecurityStamp, stamp));
            Message = company.IsActive ? $"{company.Name} is enabled." : $"{company.Name} is disabled.";
        }
        await LoadAsync();
        return Page();
    }

    private async Task LoadAsync()
    {
        var companies = await db.Companies.AsNoTracking().OrderBy(c => c.Name).ToListAsync();
        var counts = await db.Users.AsNoTracking()
            .Where(u => u.CompanyId != null)
            .GroupBy(u => u.CompanyId)
            .Select(g => new { Id = g.Key, N = g.Count() })
            .ToListAsync();
        var owners = await (from u in db.Users.AsNoTracking()
                            join ur in db.UserRoles on u.Id equals ur.UserId
                            join r in db.Roles on ur.RoleId equals r.Id
                            where r.Name == Roles.Owner
                            select new { u.CompanyId, u.FullName, u.Email, u.PhoneNumber }).ToListAsync();

        Rows = companies.Select(c =>
        {
            var owner = owners.FirstOrDefault(o => o.CompanyId == c.Id);
            var login = owner is null ? "" : string.Join(" or ", new[] { owner.Email, owner.PhoneNumber }.Where(x => !string.IsNullOrEmpty(x)));
            return new Row(c.Id, c.Name, c.Email, c.IsActive, owner?.FullName ?? "", login, counts.FirstOrDefault(x => x.Id == c.Id)?.N ?? 0);
        }).ToList();
    }
}
