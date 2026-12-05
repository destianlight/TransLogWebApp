using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using TransLogWebApp.Data;
using TransLogWebApp.Fleet;
using TransLogWebApp.Security;

namespace TransLogWebApp.Pages.Company.Vehicles;

/// <summary>An Owner, Admin or Manager adds a vehicle to his own company (see Program.cs).</summary>
public class NewModel(AppDbContext db) : PageModel
{
    [BindProperty]
    public VehicleForm Form { get; set; } = new();

    public List<ManagerOption> Managers { get; private set; } = [];

    public List<TypeOption> VehicleTypes { get; private set; } = [];

    public async Task<IActionResult> OnGetAsync()
    {
        if (User.GetCompanyId() is not int companyId)
            return NotFound();
        Managers = await VehicleChecks.ManagersAsync(db, companyId, null);
        VehicleTypes = await TypeChoices.VehicleTypesAsync(db, null);
        return Page();
    }

    public async Task<IActionResult> OnPostAsync()
    {
        if (User.GetCompanyId() is not int companyId)
            return NotFound();

        Managers = await VehicleChecks.ManagersAsync(db, companyId, null);
        VehicleTypes = await TypeChoices.VehicleTypesAsync(db, null);
        var plate = await VehicleChecks.CheckAsync(ModelState, db, companyId, Form, Managers, VehicleTypes, exceptVehicleId: 0) ?? "";
        if (!ModelState.IsValid)
            return Page();

        var vehicle = new Vehicle { CompanyId = companyId, IsActive = true, CreatedAt = DateTime.UtcNow };
        Form.CopyTo(vehicle, plate);
        db.Vehicles.Add(vehicle);
        await db.SaveChangesAsync();

        TempData["Message"] = $"{plate} added.";
        return LocalRedirect("/company/vehicles");
    }
}
