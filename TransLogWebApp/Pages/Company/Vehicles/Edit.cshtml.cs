using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.EntityFrameworkCore;
using TransLogWebApp.Data;
using TransLogWebApp.Fleet;
using TransLogWebApp.Security;

namespace TransLogWebApp.Pages.Company.Vehicles;

/// <summary>What the "take it over?" question shows on the vehicle page.</summary>
public record DriverTakeOver(int DriverId, string Driver, string OtherDriver, DateTime Since);

/// <summary>
/// An Owner, Admin or Manager changes a vehicle of his own company, switches it off, or links a driver to it.
/// Vehicles are never deleted. A vehicle of another company answers "not found", even when the id is typed into the address.
/// </summary>
public class EditModel(AppDbContext db, LinkService links) : PageModel
{
    [BindProperty]
    public VehicleForm Form { get; set; } = new();

    [BindProperty]
    public bool IsActive { get; set; }

    public int VehicleId { get; private set; }

    public string Plate { get; private set; } = "";

    public List<ManagerOption> Managers { get; private set; } = [];

    /// <summary>The driver who has this vehicle now.</summary>
    public HolderInfo? Holder { get; private set; }

    public List<SelectListItem> DriverChoices { get; private set; } = [];

    public DriverTakeOver? TakeOver { get; private set; }

    public async Task<IActionResult> OnGetAsync(int vehicleId)
    {
        if (User.GetCompanyId() is not int companyId)
            return NotFound();
        var vehicle = await db.Vehicles.AsNoTracking().FirstOrDefaultAsync(v => v.Id == vehicleId && v.CompanyId == companyId);
        if (vehicle is null)
            return NotFound();

        Form = VehicleForm.From(vehicle);
        IsActive = vehicle.IsActive;
        await LoadAsync(companyId, vehicle);
        return Page();
    }

    public async Task<IActionResult> OnPostAsync(int vehicleId)
    {
        if (User.GetCompanyId() is not int companyId)
            return NotFound();
        var vehicle = await db.Vehicles.FirstOrDefaultAsync(v => v.Id == vehicleId && v.CompanyId == companyId);
        if (vehicle is null)
            return NotFound();

        await LoadAsync(companyId, vehicle);
        var plate = await VehicleChecks.CheckAsync(ModelState, db, companyId, Form, Managers, exceptVehicleId: vehicle.Id) ?? "";
        if (!ModelState.IsValid)
            return Page();

        var wasActive = vehicle.IsActive;
        Form.CopyTo(vehicle, plate);
        vehicle.IsActive = IsActive;
        await db.SaveChangesAsync();

        // A vehicle that is switched off has no driver any more.
        if (wasActive && !IsActive)
            await links.UnlinkVehicleAsync(companyId, vehicle.Id, User.GetUserId());

        TempData["Message"] = $"{plate} saved.";
        return LocalRedirect("/company/vehicles");
    }

    /// <summary>The office links a driver to this vehicle. A vehicle that another driver has asks first.</summary>
    public async Task<IActionResult> OnPostLinkAsync(int vehicleId, int driverId, bool confirm)
    {
        if (User.GetCompanyId() is not int companyId)
            return NotFound();
        var vehicle = await db.Vehicles.AsNoTracking().FirstOrDefaultAsync(v => v.Id == vehicleId && v.CompanyId == companyId);
        if (vehicle is null)
            return NotFound();

        if (driverId == 0)
        {
            TempData["Error"] = "Choose a driver.";
            return LocalRedirect(PathOf(vehicleId));
        }

        var outcome = await links.LinkAsync(companyId, driverId, vehicleId, LinkSource.Company, User.GetUserId(), confirm);
        switch (outcome.Result)
        {
            case LinkResult.TakenByOther:
                Form = VehicleForm.From(vehicle);
                IsActive = vehicle.IsActive;
                await LoadAsync(companyId, vehicle);
                var name = await db.Users.Where(u => u.Id == driverId).Select(u => u.FullName).FirstOrDefaultAsync() ?? "this driver";
                TakeOver = new DriverTakeOver(driverId, name, outcome.OtherDriver ?? "another driver", outcome.Since ?? DateTime.UtcNow);
                return Page();
            case LinkResult.NotFound:
                TempData["Error"] = "That driver was not found.";
                break;
            case LinkResult.Inactive:
                TempData["Error"] = "The driver or the vehicle is switched off.";
                break;
            case LinkResult.AlreadyLinked:
                TempData["Message"] = "That driver already has this vehicle.";
                break;
            default:
                TempData["Message"] = "Driver linked.";
                break;
        }
        return LocalRedirect(PathOf(vehicleId));
    }

    public async Task<IActionResult> OnPostUnlinkAsync(int vehicleId)
    {
        if (User.GetCompanyId() is not int companyId)
            return NotFound();
        if (!await db.Vehicles.AnyAsync(v => v.Id == vehicleId && v.CompanyId == companyId))
            return NotFound();

        TempData["Message"] = await links.UnlinkVehicleAsync(companyId, vehicleId, User.GetUserId())
            ? "The driver was unlinked."
            : "This vehicle had no driver.";
        return LocalRedirect(PathOf(vehicleId));
    }

    private static string PathOf(int vehicleId) => $"/company/vehicles/{vehicleId}";

    private async Task LoadAsync(int companyId, Vehicle vehicle)
    {
        VehicleId = vehicle.Id;
        Plate = vehicle.RegistrationNo;
        Managers = await VehicleChecks.ManagersAsync(db, companyId, vehicle.ManagerId);
        Holder = await links.HolderAsync(vehicle.Id);
        DriverChoices = await links.DriverChoicesAsync(companyId);
    }
}
