using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using TransLogWebApp.Data;
using TransLogWebApp.Pages.SysAdmin;
using TransLogWebApp.Security;

namespace TransLogWebApp.Pages.Company.Users;

/// <summary>An Owner or Admin adds a user to his own company: Admin, Manager, Capturer or Viewer.</summary>
public class NewModel(AppDbContext db, UserManager<AppUser> users) : PageModel
{
    [BindProperty]
    public NewUserForm Form { get; set; } = new();

    public string[] RoleChoices => Roles.CompanyGive;

    public IActionResult OnGet() =>
        User.GetCompanyId() is null ? NotFound() : Page();

    public async Task<IActionResult> OnPostAsync()
    {
        if (User.GetCompanyId() is not int companyId)
            return NotFound();

        if (!string.IsNullOrEmpty(Form.Role) && !Roles.CompanyGive.Contains(Form.Role))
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
        TempData["LoginDetailsText"] = UserFormHelpers.LoginText(User.GetCompanyName(), site, user, Form.Password);
        return LocalRedirect("/company/users");
    }
}
