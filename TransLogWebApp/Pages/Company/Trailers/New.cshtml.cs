using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using TransLogWebApp.Data;
using TransLogWebApp.Fleet;
using TransLogWebApp.Security;

namespace TransLogWebApp.Pages.Company.Trailers;

/// <summary>An Owner, Admin or Manager adds a trailer to his own company (see Program.cs).</summary>
public class NewModel(AppDbContext db) : PageModel
{
    [BindProperty]
    public TrailerForm Form { get; set; } = new();

    public List<TypeOption> TrailerTypes { get; private set; } = [];

    public async Task<IActionResult> OnGetAsync()
    {
        if (User.GetCompanyId() is null)
            return NotFound();
        TrailerTypes = await TypeChoices.TrailerTypesAsync(db, null);
        return Page();
    }

    public async Task<IActionResult> OnPostAsync()
    {
        if (User.GetCompanyId() is not int companyId)
            return NotFound();

        TrailerTypes = await TypeChoices.TrailerTypesAsync(db, null);
        var plate = await TrailerChecks.CheckAsync(ModelState, db, companyId, Form, TrailerTypes, exceptTrailerId: 0) ?? "";
        if (!ModelState.IsValid)
            return Page();

        var trailer = new Trailer { CompanyId = companyId, IsActive = true, CreatedAt = DateTime.UtcNow };
        Form.CopyTo(trailer, plate);
        db.Trailers.Add(trailer);
        await db.SaveChangesAsync();

        TempData["Message"] = $"{plate} added.";
        return LocalRedirect("/company/trailers");
    }
}
