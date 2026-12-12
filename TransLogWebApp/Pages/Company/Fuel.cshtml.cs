using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using TransLogWebApp.Documents;
using TransLogWebApp.Security;

namespace TransLogWebApp.Pages.Company;

/// <summary>
/// Part 13a: the fuel report for the office (every office role): litres, Rand, price per litre, km, km/L and R/km per
/// vehicle (or litres and Rand per driver), the fills behind a row with orange flags, and a CSV export for Excel.
/// </summary>
public class FuelModel(FuelReport report, DocumentLists lists) : PageModel
{
    [BindProperty(SupportsGet = true)] public int? DriverId { get; set; }
    [BindProperty(SupportsGet = true)] public string? VehicleId { get; set; }
    [BindProperty(SupportsGet = true)] public DateOnly? From { get; set; }
    [BindProperty(SupportsGet = true)] public DateOnly? To { get; set; }
    [BindProperty(SupportsGet = true)] public string? Product { get; set; }
    [BindProperty(SupportsGet = true)] public string? By { get; set; }
    [BindProperty(SupportsGet = true)] public string? Pick { get; set; }

    public FuelView View { get; private set; } = null!;

    public async Task<IActionResult> OnGetAsync(CancellationToken ct)
    {
        if (User.GetCompanyId() is not int companyId)
            return NotFound();
        Response.Headers.CacheControl = "no-store";
        var filter = FuelQuery.Read(companyId, null, DriverId, VehicleId, From, To, Product, By, Pick);
        View = new FuelView(
            await report.RunAsync(filter, ct), filter, Office: true, "/company/fuel", "/company/documents",
            await lists.DriverOptionsAsync(companyId, ct),
            await lists.VehicleOptionsAsync(companyId, null, ct));
        return Page();
    }

    public async Task<IActionResult> OnGetCsvAsync(CancellationToken ct)
    {
        if (User.GetCompanyId() is not int companyId)
            return NotFound();
        var filter = FuelQuery.Read(companyId, null, DriverId, VehicleId, From, To, Product, By, Pick);
        var result = await report.RunAsync(filter, ct);
        return File(FuelReport.Csv(result, filter, office: true), "text/csv; charset=utf-8", FuelQuery.FileName(filter));
    }
}
