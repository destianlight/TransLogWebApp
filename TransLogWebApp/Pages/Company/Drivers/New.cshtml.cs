using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using TransLogWebApp.Data;
using TransLogWebApp.Pages.SysAdmin;
using TransLogWebApp.Security;

namespace TransLogWebApp.Pages.Company.Drivers;

/// <summary>An Owner, Admin or Manager adds a driver to his own company: a user with the Driver role who logs in with his cell number.</summary>
public class NewModel(AppDbContext db, UserManager<AppUser> users) : PageModel
{
    [BindProperty]
    public NewDriverForm Form { get; set; } = new();

    public IActionResult OnGet() =>
        User.GetCompanyId() is null ? NotFound() : Page();

    public async Task<IActionResult> OnPostAsync()
    {
        if (User.GetCompanyId() is not int companyId)
            return NotFound();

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
        Logins.Apply(user, null, cell);

        await using var tx = await db.Database.BeginTransactionAsync();
        var result = await users.CreateAsync(user, Form.Password);
        if (result.Succeeded)
            result = await users.AddToRoleAsync(user, Roles.Driver);
        if (!result.Succeeded)
        {
            await tx.RollbackAsync();
            db.ChangeTracker.Clear();
            UserFormHelpers.AddErrors(ModelState, result, "Form");
            return Page();
        }
        await tx.CommitAsync();

        var site = $"{Request.Scheme}://{Request.Host}";
        TempData["Message"] = $"{user.FullName} added. You can add a photo on his page.";
        TempData["LoginDetailsName"] = user.FullName;
        TempData["LoginDetailsText"] = DriverHelpers.LoginText(User.GetCompanyName(), site, user, Form.Password);
        return LocalRedirect("/company/drivers");
    }
}
