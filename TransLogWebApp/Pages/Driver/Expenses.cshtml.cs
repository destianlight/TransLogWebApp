using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using TransLogWebApp.Documents;
using TransLogWebApp.Security;

namespace TransLogWebApp.Pages.Driver;

/// <summary>
/// Part 11b: the driver's own expenses, read-only and online only. Same report as the office, locked to the driver
/// (no driver filter; a driver id in the link is ignored).
/// </summary>
public class ExpensesModel(ExpenseReport report, DocumentLists lists) : PageModel
{
    [BindProperty(SupportsGet = true)] public string? VehicleId { get; set; }
    [BindProperty(SupportsGet = true)] public DateOnly? From { get; set; }
    [BindProperty(SupportsGet = true)] public DateOnly? To { get; set; }
    [BindProperty(SupportsGet = true)] public string? By { get; set; }
    [BindProperty(SupportsGet = true)] public string? Pick { get; set; }

    public ExpenseView View { get; private set; } = null!;

    public async Task<IActionResult> OnGetAsync(CancellationToken ct)
    {
        if (User.GetCompanyId() is not int companyId || User.GetUserId() is not int me)
            return NotFound();
        Response.Headers.CacheControl = "no-store";
        var filter = ExpenseQuery.Read(companyId, me, null, VehicleId, From, To, By, Pick);
        View = new ExpenseView(
            await report.RunAsync(filter, ct), filter, Office: false, "/driver/expenses", "/driver/documents",
            [],
            await lists.VehicleOptionsAsync(companyId, me, ct));
        return Page();
    }

    public async Task<IActionResult> OnGetCsvAsync(CancellationToken ct)
    {
        if (User.GetCompanyId() is not int companyId || User.GetUserId() is not int me)
            return NotFound();
        var filter = ExpenseQuery.Read(companyId, me, null, VehicleId, From, To, By, Pick);
        var result = await report.RunAsync(filter, ct);
        return File(ExpenseReport.Csv(result, filter, withDriver: false), "text/csv; charset=utf-8", ExpenseQuery.FileName(filter));
    }
}
