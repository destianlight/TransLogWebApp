using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using TransLogWebApp.Documents;
using TransLogWebApp.Security;

namespace TransLogWebApp.Pages.Driver;

/// <summary>
/// Part 13a: the driver's own fuel slips, read-only and online only: fills, litres, Rand and price per litre. Locked to
/// the driver (a driver id in the link is ignored); no km/L for drivers for now.
/// </summary>
public class FuelModel(FuelReport report, DocumentLists lists) : PageModel
{
    [BindProperty(SupportsGet = true)] public string? VehicleId { get; set; }
    [BindProperty(SupportsGet = true)] public DateOnly? From { get; set; }
    [BindProperty(SupportsGet = true)] public DateOnly? To { get; set; }
    [BindProperty(SupportsGet = true)] public string? Product { get; set; }
    [BindProperty(SupportsGet = true)] public string? Pick { get; set; }

    public FuelView View { get; private set; } = null!;

    public async Task<IActionResult> OnGetAsync(CancellationToken ct)
    {
        if (User.GetCompanyId() is not int companyId || User.GetUserId() is not int me)
            return NotFound();
        Response.Headers.CacheControl = "no-store";
        var filter = FuelQuery.Read(companyId, me, null, VehicleId, From, To, Product, null, Pick);
        View = new FuelView(
            await report.RunAsync(filter, ct), filter, Office: false, "/driver/fuel", "/driver/documents",
            [],
            await lists.VehicleOptionsAsync(companyId, me, ct));
        return Page();
    }

    public async Task<IActionResult> OnGetCsvAsync(CancellationToken ct)
    {
        if (User.GetCompanyId() is not int companyId || User.GetUserId() is not int me)
            return NotFound();
        var filter = FuelQuery.Read(companyId, me, null, VehicleId, From, To, Product, null, Pick);
        var result = await report.RunAsync(filter, ct);
        return File(FuelReport.Csv(result, filter, office: false), "text/csv; charset=utf-8", FuelQuery.FileName(filter));
    }
}
