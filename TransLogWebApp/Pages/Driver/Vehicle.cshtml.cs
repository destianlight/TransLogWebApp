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

/// <summary>What the "move it?" question shows on the driver's page when the trailer is behind another vehicle.</summary>
public record TrailerMoveQuestion(int TrailerId, string Trailer, string OtherVehicle, DateTime Since);

/// <summary>
/// The driver's own page: which vehicle he has and which trailer is behind it, and (when the company allows it) picking another one.
/// The server checks the company setting, so a hidden form cannot get around it.
/// </summary>
public class VehicleModel(AppDbContext db, LinkService links, TrailerLinkService trailerLinks) : PageModel
{
    public bool CanChoose { get; private set; }

    public CurrentLinkInfo? Current { get; private set; }

    public List<SelectListItem> VehicleChoices { get; private set; } = [];

    public VehicleTakeOver? TakeOver { get; private set; }

    /// <summary>The trailer behind the driver's vehicle now.</summary>
    public TrailerOnVehicle? CurrentTrailer { get; private set; }

    public List<SelectListItem> TrailerChoices { get; private set; } = [];

    public TrailerMoveQuestion? TrailerMove { get; private set; }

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

        TempData["Message"] = await links.UnlinkDriverAsync(_companyId, _userId, _userId, LinkSource.Driver) ? "You no longer have a vehicle." : "You had no vehicle.";
        return RedirectToPage();
    }

    /// <summary>
    /// The driver hitches a trailer to the vehicle he has now. The vehicle comes from the server, never from the form.
    /// A trailer that is behind another vehicle asks first.
    /// </summary>
    public async Task<IActionResult> OnPostHitchAsync(int trailerId, bool confirm)
    {
        if (!await LoadAsync())
            return NotFound();
        if (!CanChoose)
        {
            TempData["Error"] = "Your company links drivers to vehicles and trailers. Ask them to change it.";
            return RedirectToPage();
        }
        if (_vehicleId is not int vehicleId)
        {
            TempData["Error"] = "Choose your vehicle first.";
            return RedirectToPage();
        }
        if (trailerId == 0)
        {
            TempData["Error"] = "Choose a trailer.";
            return RedirectToPage();
        }

        var outcome = await trailerLinks.LinkAsync(_companyId, vehicleId, trailerId, LinkSource.Driver, _userId, confirm);
        switch (outcome.Result)
        {
            case TrailerLinkResult.TakenByOther:
                var reg = await db.Trailers.Where(t => t.Id == trailerId && t.CompanyId == _companyId).Select(t => t.RegistrationNo).FirstOrDefaultAsync() ?? "This trailer";
                TrailerMove = new TrailerMoveQuestion(trailerId, reg, outcome.OtherVehicle ?? "another vehicle", outcome.Since ?? DateTime.UtcNow);
                return Page();
            case TrailerLinkResult.NotFound:
                TempData["Error"] = "That trailer was not found.";
                break;
            case TrailerLinkResult.Inactive:
                TempData["Error"] = "That trailer is switched off.";
                break;
            case TrailerLinkResult.AlreadyLinked:
                TempData["Message"] = "That trailer is already behind your vehicle.";
                break;
            default:
                TempData["Message"] = "Done. That trailer is now behind your vehicle.";
                break;
        }
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostUnhitchAsync()
    {
        if (!await LoadAsync())
            return NotFound();
        if (!CanChoose)
        {
            TempData["Error"] = "Your company links drivers to vehicles and trailers. Ask them to change it.";
            return RedirectToPage();
        }
        if (_vehicleId is not int vehicleId)
        {
            TempData["Error"] = "You have no vehicle.";
            return RedirectToPage();
        }

        TempData["Message"] = await trailerLinks.UnlinkVehicleAsync(_companyId, vehicleId, _userId, LinkSource.Driver)
            ? "The trailer is unhitched."
            : "Your vehicle had no trailer.";
        return RedirectToPage();
    }

    private int _companyId;

    private int _userId;

    private int? _vehicleId;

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

        _vehicleId = await db.DriverVehicleLinks.AsNoTracking()
            .Where(l => l.DriverId == userId && l.UnlinkedAt == null)
            .Select(l => (int?)l.VehicleId)
            .FirstOrDefaultAsync();
        if (_vehicleId is int vehicleId)
        {
            CurrentTrailer = await trailerLinks.CurrentForVehicleAsync(vehicleId);
            TrailerChoices = await trailerLinks.TrailerChoicesAsync(companyId);
        }
        return true;
    }
}
