using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.EntityFrameworkCore;
using TransLogWebApp.Data;
using TransLogWebApp.Fleet;
using TransLogWebApp.Security;

namespace TransLogWebApp.Pages.Driver;

/// <summary>What the "take it over?" question shows on the driver's page.</summary>
public record VehicleTakeOver(int VehicleId, string Vehicle, string OtherDriver, DateTime Since);

/// <summary>
/// The driver's own page: which vehicle he has, and (when the company allows it) picking another one.
/// The server checks the company setting, so a hidden form cannot get around it.
/// </summary>
public class VehicleModel(AppDbContext db, LinkService links) : PageModel
{
    public bool CanChoose { get; private set; }

    public CurrentLinkInfo? Current { get; private set; }

    public List<SelectListItem> VehicleChoices { get; private set; } = [];

    public VehicleTakeOver? TakeOver { get; private set; }

    public async Task<IActionResult> OnGetAsync()
    {
        if (!await LoadAsync())
            return NotFound();
        return Page();
    }

    public async Task<IActionResult> OnPostLinkAsync(int vehicleId, bool confirm)
    {
        if (!await LoadAsync())
            return NotFound();
        if (!CanChoose)
        {
            TempData["Error"] = "Your company links drivers to vehicles. Ask them to change it.";
            return RedirectToPage();
        }
        if (vehicleId == 0)
        {
            TempData["Error"] = "Choose a vehicle.";
            return RedirectToPage();
        }

        var outcome = await links.LinkAsync(_companyId, _userId, vehicleId, LinkSource.Driver, _userId, confirm);
        switch (outcome.Result)
        {
            case LinkResult.TakenByOther:
                var reg = await db.Vehicles.Where(v => v.Id == vehicleId && v.CompanyId == _companyId).Select(v => v.RegistrationNo).FirstOrDefaultAsync() ?? "This vehicle";
                TakeOver = new VehicleTakeOver(vehicleId, reg, outcome.OtherDriver ?? "another driver", outcome.Since ?? DateTime.UtcNow);
                return Page();
            case LinkResult.NotFound:
                TempData["Error"] = "That vehicle was not found.";
                break;
            case LinkResult.Inactive:
                TempData["Error"] = "That vehicle is switched off.";
                break;
            case LinkResult.AlreadyLinked:
                TempData["Message"] = "You already have that vehicle.";
                break;
            default:
                TempData["Message"] = "Done. That is now your vehicle.";
                break;
        }
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostUnlinkAsync()
    {
        if (!await LoadAsync())
            return NotFound();
        if (!CanChoose)
        {
            TempData["Error"] = "Your company links drivers to vehicles. Ask them to change it.";
            return RedirectToPage();
        }

        TempData["Message"] = await links.UnlinkDriverAsync(_companyId, _userId, _userId) ? "You no longer have a vehicle." : "You had no vehicle.";
        return RedirectToPage();
    }

    private int _companyId;

    private int _userId;

    /// <summary>Loads what the page shows. False when the signed-in user has no company or no id.</summary>
    private async Task<bool> LoadAsync()
    {
        if (User.GetCompanyId() is not int companyId || User.GetUserId() is not int userId)
            return false;
        _companyId = companyId;
        _userId = userId;

        var linking = await db.Companies.AsNoTracking().Where(c => c.Id == companyId).Select(c => c.DriverLinking).FirstOrDefaultAsync();
        CanChoose = linking == DriverLinking.DriversAndCompany;
        Current = await links.CurrentAsync(userId);
        VehicleChoices = await links.VehicleChoicesAsync(companyId);
        return true;
    }
}
