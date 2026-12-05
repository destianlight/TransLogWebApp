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

/// <summary>What the "move it?" question shows on the vehicle page when the trailer is behind another vehicle.</summary>
public record TrailerTakeOver(int TrailerId, string Trailer, string OtherVehicle, DateTime Since);

/// <summary>
/// An Owner, Admin or Manager changes a vehicle of his own company, switches it off, links a driver to it, or hitches a trailer.
/// Vehicles are never deleted. A vehicle of another company answers "not found", even when the id is typed into the address.
/// </summary>
public class EditModel(AppDbContext db, LinkService links, TrailerLinkService trailerLinks) : PageModel
{
    [BindProperty]
    public VehicleForm Form { get; set; } = new();

    [BindProperty]
    public bool IsActive { get; set; }

    public int VehicleId { get; private set; }

    public string Plate { get; private set; } = "";

    public List<ManagerOption> Managers { get; private set; } = [];

    public List<TypeOption> VehicleTypes { get; private set; } = [];

    /// <summary>The driver who has this vehicle now.</summary>
    public HolderInfo? Holder { get; private set; }

    public List<SelectListItem> DriverChoices { get; private set; } = [];

    public DriverTakeOver? TakeOver { get; private set; }

    /// <summary>The trailer behind this vehicle now.</summary>
    public TrailerOnVehicle? CurrentTrailer { get; private set; }

    public List<SelectListItem> TrailerChoices { get; private set; } = [];

    public TrailerTakeOver? TrailerMove { get; private set; }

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
        var plate = await VehicleChecks.CheckAsync(ModelState, db, companyId, Form, Managers, VehicleTypes, exceptVehicleId: vehicle.Id) ?? "";
        if (!ModelState.IsValid)
            return Page();

        var wasActive = vehicle.IsActive;
        Form.CopyTo(vehicle, plate);
        vehicle.IsActive = IsActive;
        await db.SaveChangesAsync();

        // A vehicle that is switched off has no driver and no trailer any more.
        if (wasActive && !IsActive)
        {
            await links.UnlinkVehicleAsync(companyId, vehicle.Id, User.GetUserId());
            await trailerLinks.UnlinkVehicleAsync(companyId, vehicle.Id, User.GetUserId());
        }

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

    /// <summary>
    /// The office hitches a trailer to this vehicle. The vehicle's old trailer is unhitched.
    /// A trailer that is behind another vehicle asks first.
    /// </summary>
    public async Task<IActionResult> OnPostHitchAsync(int vehicleId, int trailerId, bool confirm)
    {
        if (User.GetCompanyId() is not int companyId)
            return NotFound();
        var vehicle = await db.Vehicles.AsNoTracking().FirstOrDefaultAsync(v => v.Id == vehicleId && v.CompanyId == companyId);
        if (vehicle is null)
            return NotFound();

        if (trailerId == 0)
        {
            TempData["Error"] = "Choose a trailer.";
            return LocalRedirect(PathOf(vehicleId));
        }

        var outcome = await trailerLinks.LinkAsync(companyId, vehicleId, trailerId, LinkSource.Company, User.GetUserId(), confirm);
        switch (outcome.Result)
        {
            case TrailerLinkResult.TakenByOther:
                Form = VehicleForm.From(vehicle);
                IsActive = vehicle.IsActive;
                await LoadAsync(companyId, vehicle);
                var reg = await db.Trailers.Where(t => t.Id == trailerId && t.CompanyId == companyId).Select(t => t.RegistrationNo).FirstOrDefaultAsync() ?? "This trailer";
                TrailerMove = new TrailerTakeOver(trailerId, reg, outcome.OtherVehicle ?? "another vehicle", outcome.Since ?? DateTime.UtcNow);
                return Page();
            case TrailerLinkResult.NotFound:
                TempData["Error"] = "That trailer was not found.";
                break;
            case TrailerLinkResult.Inactive:
                TempData["Error"] = "The trailer or the vehicle is switched off.";
                break;
            case TrailerLinkResult.AlreadyLinked:
                TempData["Message"] = "That trailer is already hitched to this vehicle.";
                break;
            default:
                TempData["Message"] = "Trailer hitched.";
                break;
        }
        return LocalRedirect(PathOf(vehicleId));
    }

    public async Task<IActionResult> OnPostUnhitchAsync(int vehicleId)
    {
        if (User.GetCompanyId() is not int companyId)
            return NotFound();
        if (!await db.Vehicles.AnyAsync(v => v.Id == vehicleId && v.CompanyId == companyId))
            return NotFound();

        TempData["Message"] = await trailerLinks.UnlinkVehicleAsync(companyId, vehicleId, User.GetUserId())
            ? "The trailer was unhitched."
            : "This vehicle had no trailer.";
        return LocalRedirect(PathOf(vehicleId));
    }

    private static string PathOf(int vehicleId) => $"/company/vehicles/{vehicleId}";

    private async Task LoadAsync(int companyId, Vehicle vehicle)
    {
        VehicleId = vehicle.Id;
        Plate = vehicle.RegistrationNo;
        Managers = await VehicleChecks.ManagersAsync(db, companyId, vehicle.ManagerId);
        VehicleTypes = await TypeChoices.VehicleTypesAsync(db, vehicle.VehicleTypeId);
        Holder = await links.HolderAsync(vehicle.Id);
        DriverChoices = await links.DriverChoicesAsync(companyId);
        CurrentTrailer = await trailerLinks.CurrentForVehicleAsync(vehicle.Id);
        TrailerChoices = await trailerLinks.TrailerChoicesAsync(companyId);
    }
}
