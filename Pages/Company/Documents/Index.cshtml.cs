using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using TransLogWebApp.Data;
using TransLogWebApp.Documents;
using TransLogWebApp.Security;

namespace TransLogWebApp.Pages.Company.Documents;

/// <summary>
/// Part 10a: every document the AI read from the drivers' photos, newest first, with filters (driver, vehicle, type,
/// dates, status, flagged, search) and totals. Every office role can look; editing comes in part 10b.
/// </summary>
public class IndexModel(DocumentLists lists) : PageModel
{
    [BindProperty(SupportsGet = true)] public int? DriverId { get; set; }
    [BindProperty(SupportsGet = true)] public int? VehicleId { get; set; }
    [BindProperty(SupportsGet = true)] public int? TypeId { get; set; }
    [BindProperty(SupportsGet = true)] public DateOnly? From { get; set; }
    [BindProperty(SupportsGet = true)] public DateOnly? To { get; set; }
    [BindProperty(SupportsGet = true)] public ExtractedStatus? Status { get; set; }
    [BindProperty(SupportsGet = true)] public bool Flagged { get; set; }
    [BindProperty(SupportsGet = true, Name = "q")] public string? Search { get; set; }
    [BindProperty(SupportsGet = true, Name = "p")] public int PageNo { get; set; } = 1;

    public DocListView View { get; private set; } = null!;

    public async Task<IActionResult> OnGetAsync(CancellationToken ct)
    {
        if (User.GetCompanyId() is not int companyId)
            return NotFound();
        var filter = new DocFilter(companyId, null, DriverId, VehicleId, TypeId, From, To, Status, Flagged, Search);
        View = new DocListView(
            await lists.PageAsync(filter, PageNo, ct), filter, Office: true, "/company/documents",
            await lists.DriverOptionsAsync(companyId, ct),
            await lists.VehicleOptionsAsync(companyId, null, ct),
            await lists.TypeOptionsAsync(companyId, null, ct));
        return Page();
    }
}
