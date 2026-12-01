using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using TransLogWebApp.Data;
using TransLogWebApp.Security;

namespace TransLogWebApp.Pages.SysAdmin;

public class UserNewModel(AppDbContext db, UserManager<AppUser> users) : PageModel
{
    [BindProperty]
    public NewUserForm Form { get; set; } = new();

    public int CompanyId { get; private set; }

    public string CompanyName { get; private set; } = "";

    /// <summary>A system admin may give every office role, including Owner (only a system admin can make an Owner).</summary>
    public string[] RoleChoices => Roles.Company;

    public async Task<IActionResult> OnGetAsync(int companyId) =>
        await LoadCompanyAsync(companyId) ? Page() : NotFound();

    public async Task<IActionResult> OnPostAsync(int companyId)
    {
        if (!await LoadCompanyAsync(companyId))
            return NotFound();

        if (!string.IsNullOrEmpty(Form.Role) && !Roles.Company.Contains(Form.Role))
            ModelState.AddModelError("Form.Role", "Choose a role.");

        var cell = CellNumbers.Normalize(Form.Cell);
        if (!string.IsNullOrWhiteSpace(Form.Cell) && !CellNumbers.IsValid(cell))
            ModelState.AddModelError("Form.Cell", Logins.CellInvalid);

        if (!ModelState.IsValid)
            return Page();

        var user = new AppUser
        {
            FullName = Form.FullName.Trim(),
            CompanyId = companyId,
            IsActive = true,
            CreatedAt = DateTime.UtcNow,
        };
        Logins.Apply(user, Form.Email, cell);

        await using var tx = await db.Database.BeginTransactionAsync();
        var result = await users.CreateAsync(user, Form.Password);
        if (result.Succeeded)
            result = await users.AddToRoleAsync(user, Form.Role);
        if (!result.Succeeded)
        {
            await tx.RollbackAsync();
            db.ChangeTracker.Clear();
            UserFormHelpers.AddErrors(ModelState, result, "Form");
            return Page();
        }
        await tx.CommitAsync();

        var site = $"{Request.Scheme}://{Request.Host}";
        TempData["Message"] = $"{user.FullName} added as {Form.Role}.";
        TempData["LoginDetailsName"] = user.FullName;
        TempData["LoginDetailsText"] = UserFormHelpers.LoginText(CompanyName, site, user, Form.Password);
        return LocalRedirect($"/sysadmin/companies/{companyId}");
    }

    private async Task<bool> LoadCompanyAsync(int companyId)
    {
        var name = await db.Companies.AsNoTracking().Where(c => c.Id == companyId).Select(c => c.Name).FirstOrDefaultAsync();
        if (name is null)
            return false;
        CompanyId = companyId;
        CompanyName = name;
        return true;
    }
}
