using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using TransLogWebApp.Data;
using TransLogWebApp.Documents;
using TransLogWebApp.Security;

namespace TransLogWebApp.Pages.Driver.Documents;

/// <summary>
/// Part 10a: the driver's own documents, read-only and online only (not part of the offline app). Same list as the
/// office without the driver filter, the flags and the AI's review reasons.
/// </summary>
public class IndexModel(DocumentLists lists) : PageModel
{
    [BindProperty(SupportsGet = true)] public int? VehicleId { get; set; }
    [BindProperty(SupportsGet = true)] public int? TypeId { get; set; }
    [BindProperty(SupportsGet = true)] public DateOnly? From { get; set; }
    [BindProperty(SupportsGet = true)] public DateOnly? To { get; set; }
    [BindProperty(SupportsGet = true)] public ExtractedStatus? Status { get; set; }
    [BindProperty(SupportsGet = true, Name = "q")] public string? Search { get; set; }
    [BindProperty(SupportsGet = true, Name = "p")] public int PageNo { get; set; } = 1;

    public DocListView View { get; private set; } = null!;

    public async Task<IActionResult> OnGetAsync(CancellationToken ct)
    {
        if (User.GetCompanyId() is not int companyId || User.GetUserId() is not int me)
            return NotFound();
        Response.Headers.CacheControl = "no-store";
        var filter = new DocFilter(companyId, me, null, VehicleId, TypeId, From, To, Status, false, Search);
        View = new DocListView(
            await lists.PageAsync(filter, PageNo, ct), filter, Office: false, "/driver/documents",
            [],
            await lists.VehicleOptionsAsync(companyId, me, ct),
            await lists.TypeOptionsAsync(companyId, me, ct));
        return Page();
    }
}
