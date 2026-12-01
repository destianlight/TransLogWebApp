using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using TransLogWebApp.Data;
using TransLogWebApp.Security;

namespace TransLogWebApp.Pages.Company;

/// <summary>Company settings. Only the Owner (see Program.cs). For now: who may link drivers to vehicles.</summary>
public class SettingsModel(AppDbContext db) : PageModel
{
    [BindProperty]
    public DriverLinking DriverLinking { get; set; }

    public async Task<IActionResult> OnGetAsync()
    {
        if (User.GetCompanyId() is not int companyId)
            return NotFound();
        var company = await db.Companies.AsNoTracking().FirstOrDefaultAsync(c => c.Id == companyId);
        if (company is null)
            return NotFound();
        DriverLinking = company.DriverLinking;
        return Page();
    }

    public async Task<IActionResult> OnPostAsync()
    {
        if (User.GetCompanyId() is not int companyId)
            return NotFound();
        var company = await db.Companies.FirstOrDefaultAsync(c => c.Id == companyId);
        if (company is null)
            return NotFound();
        if (!Enum.IsDefined(DriverLinking))
            return Page();

        company.DriverLinking = DriverLinking;
        await db.SaveChangesAsync();
        TempData["Message"] = "Saved.";
        return LocalRedirect("/company/settings");
    }
}
