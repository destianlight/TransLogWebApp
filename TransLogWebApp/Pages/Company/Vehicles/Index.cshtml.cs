using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using TransLogWebApp.Data;
using TransLogWebApp.Fleet;
using TransLogWebApp.Security;

namespace TransLogWebApp.Pages.Company.Vehicles;

/// <summary>The vehicles of the signed-in user's own company. Every office role can look; Owner, Admin and Manager can change.</summary>
public class IndexModel(AppDbContext db) : PageModel
{
    public record VehicleRow(int Id, string RegistrationNo, string? FleetNo, string? TypeName, string Details, DateOnly? LicenceDiscExpiry, DateOnly? RoadworthyExpiry, string? ManagerName, string? DriverName, string? TrailerName, bool IsActive);

    public List<VehicleRow> Rows { get; private set; } = [];

    public DateOnly Today { get; private set; }

    /// <summary>Owner, Admin and Manager add and change vehicles.</summary>
    public bool CanEdit => User.IsInRole(Roles.Owner) || User.IsInRole(Roles.Admin) || User.IsInRole(Roles.Manager);

    public async Task<IActionResult> OnGetAsync()
    {
        if (User.GetCompanyId() is not int companyId)
            return NotFound();

        Today = Expiry.Today();
        var vehicles = await db.Vehicles.AsNoTracking()
            .Where(v => v.CompanyId == companyId)
            .OrderByDescending(v => v.IsActive)
            .ThenBy(v => v.RegistrationNo)
            .Select(v => new
            {
                v.Id,
                v.RegistrationNo,
                v.FleetNo,
                TypeName = v.VehicleType != null ? v.VehicleType.Name : null,
                v.Make,
                v.Model,
                v.Variant,
                v.LicenceDiscExpiry,
                v.RoadworthyExpiry,
                ManagerName = v.Manager != null ? v.Manager.FullName : null,
                v.IsActive,
            }).ToListAsync();

        var drivers = await db.DriverVehicleLinks.AsNoTracking()
            .Where(l => l.CompanyId == companyId && l.UnlinkedAt == null)
            .Select(l => new { l.VehicleId, l.Driver!.FullName })
            .ToDictionaryAsync(l => l.VehicleId, l => l.FullName);

        var trailers = await db.VehicleTrailerLinks.AsNoTracking()
            .Where(l => l.CompanyId == companyId && l.UnlinkedAt == null)
            .Select(l => new { l.VehicleId, l.Trailer!.RegistrationNo })
            .ToDictionaryAsync(l => l.VehicleId, l => l.RegistrationNo);

        Rows = vehicles.Select(v => new VehicleRow(
            v.Id,
            v.RegistrationNo,
            v.FleetNo,
            v.TypeName,
            string.Join(" ", new[] { v.Make, v.Model, v.Variant }.Where(x => !string.IsNullOrWhiteSpace(x))),
            v.LicenceDiscExpiry,
            v.RoadworthyExpiry,
            v.ManagerName,
            drivers.GetValueOrDefault(v.Id),
            trailers.GetValueOrDefault(v.Id),
            v.IsActive)).ToList();
        return Page();
    }
}
