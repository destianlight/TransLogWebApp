using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using TransLogWebApp.Data;
using TransLogWebApp.Documents;
using TransLogWebApp.Security;

namespace TransLogWebApp.Pages.Driver.Documents;

/// <summary>Part 10a: one of the driver's own documents, read-only. Part 10b: all its photos are shown (the office may have moved it to him).</summary>
public class DetailsModel(DocumentLists lists) : PageModel
{
    [BindProperty(SupportsGet = true)] public int? VehicleId { get; set; }
    [BindProperty(SupportsGet = true)] public int? TypeId { get; set; }
    [BindProperty(SupportsGet = true)] public DateOnly? From { get; set; }
    [BindProperty(SupportsGet = true)] public DateOnly? To { get; set; }
    [BindProperty(SupportsGet = true)] public ExtractedStatus? Status { get; set; }
    [BindProperty(SupportsGet = true, Name = "q")] public string? Search { get; set; }

    public DocDetailView View { get; private set; } = null!;

    public async Task<IActionResult> OnGetAsync(long id, CancellationToken ct)
    {
        if (User.GetCompanyId() is not int companyId || User.GetUserId() is not int me)
            return NotFound();
        Response.Headers.CacheControl = "no-store";
        var filter = new DocFilter(companyId, me, null, VehicleId, TypeId, From, To, Status, false, Search);
        if (await lists.DetailAsync(filter, id, ct) is not { } detail)
            return NotFound();
        View = new DocDetailView(detail, filter, Office: false, "/driver/documents");
        return Page();
    }
}
