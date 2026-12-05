using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using TransLogWebApp.Data;
using TransLogWebApp.Fleet;
using TransLogWebApp.Security;

namespace TransLogWebApp.Pages.Company.Trailers;

/// <summary>The trailers of the signed-in user's own company. Every office role can look; Owner, Admin and Manager can change.</summary>
public class IndexModel(AppDbContext db) : PageModel
{
    public record TrailerRow(int Id, string RegistrationNo, string? FleetNo, string? TypeName, string Details, DateOnly? LicenceDiscExpiry, DateOnly? RoadworthyExpiry, string? VehicleName, bool IsActive);

    public List<TrailerRow> Rows { get; private set; } = [];

    public DateOnly Today { get; private set; }

    /// <summary>Owner, Admin and Manager add and change trailers.</summary>
    public bool CanEdit => User.IsInRole(Roles.Owner) || User.IsInRole(Roles.Admin) || User.IsInRole(Roles.Manager);

    public async Task<IActionResult> OnGetAsync()
    {
        if (User.GetCompanyId() is not int companyId)
            return NotFound();

        Today = Expiry.Today();
        var trailers = await db.Trailers.AsNoTracking()
            .Where(t => t.CompanyId == companyId)
            .OrderByDescending(t => t.IsActive)
            .ThenBy(t => t.RegistrationNo)
            .Select(t => new
            {
                t.Id,
                t.RegistrationNo,
                t.FleetNo,
                TypeName = t.TrailerType != null ? t.TrailerType.Name : null,
                t.Make,
                t.Model,
                t.LicenceDiscExpiry,
                t.RoadworthyExpiry,
                t.IsActive,
            }).ToListAsync();

        var vehicles = await db.VehicleTrailerLinks.AsNoTracking()
            .Where(l => l.CompanyId == companyId && l.UnlinkedAt == null)
            .Select(l => new { l.TrailerId, l.Vehicle!.RegistrationNo })
            .ToDictionaryAsync(l => l.TrailerId, l => l.RegistrationNo);

        Rows = trailers.Select(t => new TrailerRow(
            t.Id,
            t.RegistrationNo,
            t.FleetNo,
            t.TypeName,
            string.Join(" ", new[] { t.Make, t.Model }.Where(x => !string.IsNullOrWhiteSpace(x))),
            t.LicenceDiscExpiry,
            t.RoadworthyExpiry,
            vehicles.GetValueOrDefault(t.Id),
            t.IsActive)).ToList();
        return Page();
    }
}
