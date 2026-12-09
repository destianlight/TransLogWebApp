using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using TransLogWebApp.Data;
using TransLogWebApp.Documents;
using TransLogWebApp.Security;

namespace TransLogWebApp.Pages.Company.Documents;

/// <summary>
/// Part 10a: one document: its photos (main photo, retakes, pages), its fields and lines, why it was flagged, and its
/// event. Newer and Older go through the list with the same filters. Read-only until part 10b.
/// </summary>
public class DetailsModel(DocumentLists lists) : PageModel
{
    [BindProperty(SupportsGet = true)] public int? DriverId { get; set; }
    [BindProperty(SupportsGet = true)] public int? VehicleId { get; set; }
    [BindProperty(SupportsGet = true)] public int? TypeId { get; set; }
    [BindProperty(SupportsGet = true)] public DateOnly? From { get; set; }
    [BindProperty(SupportsGet = true)] public DateOnly? To { get; set; }
    [BindProperty(SupportsGet = true)] public ExtractedStatus? Status { get; set; }
    [BindProperty(SupportsGet = true)] public bool Flagged { get; set; }
    [BindProperty(SupportsGet = true, Name = "q")] public string? Search { get; set; }

    public DocDetailView View { get; private set; } = null!;

    public async Task<IActionResult> OnGetAsync(long id, CancellationToken ct)
    {
        if (User.GetCompanyId() is not int companyId)
            return NotFound();
        var filter = new DocFilter(companyId, null, DriverId, VehicleId, TypeId, From, To, Status, Flagged, Search);
        if (await lists.DetailAsync(filter, id, ct) is not { } detail)
            return NotFound();
        View = new DocDetailView(detail, filter, Office: true, "/company/documents");
        return Page();
    }
}
