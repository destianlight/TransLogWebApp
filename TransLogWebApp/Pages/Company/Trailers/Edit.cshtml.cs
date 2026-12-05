using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.EntityFrameworkCore;
using TransLogWebApp.Data;
using TransLogWebApp.Fleet;
using TransLogWebApp.Security;

namespace TransLogWebApp.Pages.Company.Trailers;

/// <summary>
/// An Owner, Admin or Manager changes a trailer of his own company, switches it off, or hitches it to a vehicle.
/// Trailers are never deleted. A trailer of another company answers "not found", even when the id is typed into the address.
/// </summary>
public class EditModel(AppDbContext db, TrailerLinkService trailerLinks) : PageModel
{
    [BindProperty]
    public TrailerForm Form { get; set; } = new();

    [BindProperty]
    public bool IsActive { get; set; }

    public int TrailerId { get; private set; }

    public string Plate { get; private set; } = "";

    public List<TypeOption> TrailerTypes { get; private set; } = [];

    /// <summary>The vehicle this trailer is behind now.</summary>
    public TrailerHolder? Holder { get; private set; }

    public List<SelectListItem> VehicleChoices { get; private set; } = [];

    public async Task<IActionResult> OnGetAsync(int trailerId)
    {
        if (User.GetCompanyId() is not int companyId)
            return NotFound();
        var trailer = await db.Trailers.AsNoTracking().FirstOrDefaultAsync(t => t.Id == trailerId && t.CompanyId == companyId);
        if (trailer is null)
            return NotFound();

        Form = TrailerForm.From(trailer);
        IsActive = trailer.IsActive;
        await LoadAsync(companyId, trailer);
        return Page();
    }

    public async Task<IActionResult> OnPostAsync(int trailerId)
    {
        if (User.GetCompanyId() is not int companyId)
            return NotFound();
        var trailer = await db.Trailers.FirstOrDefaultAsync(t => t.Id == trailerId && t.CompanyId == companyId);
        if (trailer is null)
            return NotFound();

        await LoadAsync(companyId, trailer);
        var plate = await TrailerChecks.CheckAsync(ModelState, db, companyId, Form, TrailerTypes, exceptTrailerId: trailer.Id) ?? "";
        if (!ModelState.IsValid)
            return Page();

        var wasActive = trailer.IsActive;
        Form.CopyTo(trailer, plate);
        trailer.IsActive = IsActive;
        await db.SaveChangesAsync();

        // A trailer that is switched off is not behind any vehicle any more.
        if (wasActive && !IsActive)
            await trailerLinks.UnlinkTrailerAsync(companyId, trailer.Id, User.GetUserId());

        TempData["Message"] = $"{plate} saved.";
        return LocalRedirect("/company/trailers");
    }

    /// <summary>
    /// The office hitches this trailer to a vehicle. The office chose to move this trailer, so it is taken from the vehicle it was
    /// behind; the vehicle's own old trailer (if any) is unhitched.
    /// </summary>
    public async Task<IActionResult> OnPostHitchAsync(int trailerId, int vehicleId)
    {
        if (User.GetCompanyId() is not int companyId)
            return NotFound();
        if (!await db.Trailers.AnyAsync(t => t.Id == trailerId && t.CompanyId == companyId))
            return NotFound();

        if (vehicleId == 0)
        {
            TempData["Error"] = "Choose a vehicle.";
            return LocalRedirect(PathOf(trailerId));
        }

        var outcome = await trailerLinks.LinkAsync(companyId, vehicleId, trailerId, LinkSource.Company, User.GetUserId(), takeOver: true);
        switch (outcome.Result)
        {
            case TrailerLinkResult.NotFound:
                TempData["Error"] = "That vehicle was not found.";
                break;
            case TrailerLinkResult.Inactive:
                TempData["Error"] = "The trailer or the vehicle is switched off.";
                break;
            case TrailerLinkResult.AlreadyLinked:
                TempData["Message"] = "This trailer is already behind that vehicle.";
                break;
            default:
                TempData["Message"] = "Trailer hitched.";
                break;
        }
        return LocalRedirect(PathOf(trailerId));
    }

    public async Task<IActionResult> OnPostUnhitchAsync(int trailerId)
    {
        if (User.GetCompanyId() is not int companyId)
            return NotFound();
        if (!await db.Trailers.AnyAsync(t => t.Id == trailerId && t.CompanyId == companyId))
            return NotFound();

        TempData["Message"] = await trailerLinks.UnlinkTrailerAsync(companyId, trailerId, User.GetUserId())
            ? "The trailer was unhitched."
            : "This trailer was not behind a vehicle.";
        return LocalRedirect(PathOf(trailerId));
    }

    private static string PathOf(int trailerId) => $"/company/trailers/{trailerId}";

    private async Task LoadAsync(int companyId, Trailer trailer)
    {
        TrailerId = trailer.Id;
        Plate = trailer.RegistrationNo;
        TrailerTypes = await TypeChoices.TrailerTypesAsync(db, trailer.TrailerTypeId);
        Holder = await trailerLinks.HolderAsync(trailer.Id);
        VehicleChoices = await trailerLinks.VehicleChoicesAsync(companyId);
    }
}
