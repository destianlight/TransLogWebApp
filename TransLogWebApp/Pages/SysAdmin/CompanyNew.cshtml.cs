using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using TransLogWebApp.Data;
using TransLogWebApp.Security;
using CompanyEntity = TransLogWebApp.Data.Company;

namespace TransLogWebApp.Pages.SysAdmin;

public class CompanyNewModel(AppDbContext db, UserManager<AppUser> users) : PageModel
{
    [BindProperty]
    public CompanyForm Form { get; set; } = new();

    [BindProperty]
    public NewOwnerForm Owner { get; set; } = new();

    public void OnGet()
    {
    }

    public async Task<IActionResult> OnPostAsync()
    {
        if (!ModelState.IsValid)
            return Page();

        var name = Form.Name.Trim();
        if (await db.Companies.AnyAsync(c => c.Name == name))
        {
            ModelState.AddModelError("Form.Name", "A company with this name already exists.");
            return Page();
        }

        var cell = CellNumbers.Normalize(Owner.Cell);
        if (!CellNumbers.IsValid(cell))
        {
            ModelState.AddModelError("Owner.Cell", Logins.CellInvalid);
            return Page();
        }

        var email = Owner.Email.Trim();
        if (await Logins.FindAsync(users, email) is not null)
        {
            ModelState.AddModelError("Owner.Email", "A user with this email already exists.");
            return Page();
        }

        await using var tx = await db.Database.BeginTransactionAsync();

        var company = new CompanyEntity { IsActive = true, CreatedAt = DateTime.UtcNow };
        Form.CopyTo(company);
        db.Companies.Add(company);
        await db.SaveChangesAsync();

        var owner = new AppUser
        {
            FullName = Owner.FullName.Trim(),
            CompanyId = company.Id,
            IsActive = true,
            CreatedAt = DateTime.UtcNow,
        };
        Logins.Apply(owner, email, cell);

        var result = await users.CreateAsync(owner, Owner.Password);
        if (result.Succeeded)
            result = await users.AddToRoleAsync(owner, Roles.Owner);
        if (!result.Succeeded)
        {
            await tx.RollbackAsync();
            db.ChangeTracker.Clear();
            foreach (var error in result.Errors)
                ModelState.AddModelError(string.Empty, error.Description);
            return Page();
        }
        await tx.CommitAsync();

        var site = $"{Request.Scheme}://{Request.Host}";
        TempData["Message"] = $"{company.Name} created. {owner.FullName} can now log in with {Logins.Describe(owner)}.";
        TempData["LoginDetailsName"] = owner.FullName;
        TempData["LoginDetailsText"] =
            $"TransLog login for {owner.FullName}\nCompany: {company.Name}\nWebsite: {site}/company/login\nLogin: {Logins.Describe(owner)}\nPassword: {Owner.Password}";
        return LocalRedirect($"/sysadmin/companies/{company.Id}");
    }
}
