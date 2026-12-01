using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using TransLogWebApp.Data;
using TransLogWebApp.Security;

namespace TransLogWebApp.Pages.Company;

public record LinkRow(DateTime LinkedAt, DateTime? UnlinkedAt, string Driver, string Vehicle, string By);

/// <summary>Who drove which vehicle and when, for the signed-in user's own company. Newest first, latest 200.</summary>
public class LinksModel(AppDbContext db) : PageModel
{
    public List<LinkRow> Rows { get; private set; } = [];

    public int? DriverId { get; private set; }

    public int? VehicleId { get; private set; }

    public string? Filter { get; private set; }

    public async Task<IActionResult> OnGetAsync(int? driverId, int? vehicleId)
    {
        if (User.GetCompanyId() is not int companyId)
            return NotFound();

        var query = db.DriverVehicleLinks.AsNoTracking().Where(l => l.CompanyId == companyId);
        if (driverId is int d)
        {
            DriverId = d;
            query = query.Where(l => l.DriverId == d);
            Filter = await db.Users.Where(x => x.Id == d && x.CompanyId == companyId).Select(x => x.FullName).FirstOrDefaultAsync();
        }
        else if (vehicleId is int v)
        {
            VehicleId = v;
            query = query.Where(l => l.VehicleId == v);
            Filter = await db.Vehicles.Where(x => x.Id == v && x.CompanyId == companyId).Select(x => x.RegistrationNo).FirstOrDefaultAsync();
        }

        var rows = await query
            .OrderByDescending(l => l.LinkedAt)
            .Take(200)
            .Select(l => new
            {
                l.LinkedAt,
                l.UnlinkedAt,
                DriverName = l.Driver!.FullName,
                l.Vehicle!.RegistrationNo,
                l.LinkedBy,
                l.LinkedByUserId,
            })
            .ToListAsync();

        var ids = rows.Where(r => r.LinkedByUserId != null).Select(r => r.LinkedByUserId!.Value).Distinct().ToList();
        var names = await db.Users.AsNoTracking().Where(u => ids.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.FullName);

        Rows = rows.Select(r => new LinkRow(
            r.LinkedAt,
            r.UnlinkedAt,
            r.DriverName,
            r.RegistrationNo,
            (r.LinkedBy == LinkSource.Driver ? "Driver" : "Company")
                + (r.LinkedByUserId is int u && names.TryGetValue(u, out var n) ? $" ({n})" : ""))).ToList();
        return Page();
    }
}
