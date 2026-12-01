using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using TransLogWebApp.Data;
using TransLogWebApp.Security;

namespace TransLogWebApp.Pages.Company.Vehicles;

/// <summary>
/// An Owner, Admin or Manager changes a vehicle of his own company, or switches it off. Vehicles are never deleted.
/// A vehicle of another company answers "not found", even when the id is typed into the address.
/// </summary>
public class EditModel(AppDbContext db) : PageModel
{
    [BindProperty]
    public VehicleForm Form { get; set; } = new();

    [BindProperty]
    public bool IsActive { get; set; }

    public int VehicleId { get; private set; }

    public string Plate { get; private set; } = "";

    public List<ManagerOption> Managers { get; private set; } = [];

    public async Task<IActionResult> OnGetAsync(int vehicleId)
    {
        if (User.GetCompanyId() is not int companyId)
            return NotFound();
        var vehicle = await db.Vehicles.AsNoTracking().FirstOrDefaultAsync(v => v.Id == vehicleId && v.CompanyId == companyId);
        if (vehicle is null)
            return NotFound();

        VehicleId = vehicle.Id;
        Plate = vehicle.RegistrationNo;
        Form = VehicleForm.From(vehicle);
        IsActive = vehicle.IsActive;
        Managers = await VehicleChecks.ManagersAsync(db, companyId, vehicle.ManagerId);
        return Page();
    }

    public async Task<IActionResult> OnPostAsync(int vehicleId)
    {
        if (User.GetCompanyId() is not int companyId)
            return NotFound();
        var vehicle = await db.Vehicles.FirstOrDefaultAsync(v => v.Id == vehicleId && v.CompanyId == companyId);
        if (vehicle is null)
            return NotFound();

        VehicleId = vehicle.Id;
        Plate = vehicle.RegistrationNo;
        Managers = await VehicleChecks.ManagersAsync(db, companyId, vehicle.ManagerId);
        var plate = await VehicleChecks.CheckAsync(ModelState, db, companyId, Form, Managers, exceptVehicleId: vehicle.Id) ?? "";
        if (!ModelState.IsValid)
            return Page();

        Form.CopyTo(vehicle, plate);
        vehicle.IsActive = IsActive;
        await db.SaveChangesAsync();

        TempData["Message"] = $"{plate} saved.";
        return LocalRedirect("/company/vehicles");
    }
}
