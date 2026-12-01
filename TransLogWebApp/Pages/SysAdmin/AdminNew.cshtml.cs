using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using TransLogWebApp.Data;
using TransLogWebApp.Security;

namespace TransLogWebApp.Pages.SysAdmin;

public class AdminNewModel(AppDbContext db, UserManager<AppUser> users) : PageModel
{
    [BindProperty]
    public NewAdminForm Form { get; set; } = new();

    public void OnGet()
    {
    }

    public async Task<IActionResult> OnPostAsync()
    {
        if (!ModelState.IsValid)
            return Page();

        var user = new AppUser
        {
            FullName = Form.FullName.Trim(),
            CompanyId = null,
            IsActive = true,
            CreatedAt = DateTime.UtcNow,
        };
        Logins.Apply(user, Form.Email, null);

        await using var tx = await db.Database.BeginTransactionAsync();
        var result = await users.CreateAsync(user, Form.Password);
        if (result.Succeeded)
            result = await users.AddToRoleAsync(user, Roles.SysAdmin);
        if (!result.Succeeded)
        {
            await tx.RollbackAsync();
            db.ChangeTracker.Clear();
            UserFormHelpers.AddErrors(ModelState, result, "Form");
            return Page();
        }
        await tx.CommitAsync();

        var site = $"{Request.Scheme}://{Request.Host}";
        TempData["Message"] = $"{user.FullName} added as a TransLog admin.";
        TempData["LoginDetailsName"] = user.FullName;
        TempData["LoginDetailsText"] = AdminFormHelpers.LoginText(site, user, Form.Password);
        return LocalRedirect("/sysadmin/admins");
    }
}
