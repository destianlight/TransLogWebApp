using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using TransLogWebApp.Documents;
using TransLogWebApp.Security;

namespace TransLogWebApp.Pages.Company;

/// <summary>
/// Part 11b: the expense report for the office (every office role): totals per category or Group, filtered by period,
/// driver and vehicle ("No vehicle" too), the documents behind a row, and a CSV export that opens in Excel.
/// </summary>
public class ExpensesModel(ExpenseReport report, DocumentLists lists) : PageModel
{
    [BindProperty(SupportsGet = true)] public int? DriverId { get; set; }
    [BindProperty(SupportsGet = true)] public string? VehicleId { get; set; }
    [BindProperty(SupportsGet = true)] public DateOnly? From { get; set; }
    [BindProperty(SupportsGet = true)] public DateOnly? To { get; set; }
    [BindProperty(SupportsGet = true)] public string? By { get; set; }
    [BindProperty(SupportsGet = true)] public string? Pick { get; set; }

    public ExpenseView View { get; private set; } = null!;

    public async Task<IActionResult> OnGetAsync(CancellationToken ct)
    {
        if (User.GetCompanyId() is not int companyId)
            return NotFound();
        Response.Headers.CacheControl = "no-store";
        var filter = ExpenseQuery.Read(companyId, null, DriverId, VehicleId, From, To, By, Pick);
        View = new ExpenseView(
            await report.RunAsync(filter, ct), filter, Office: true, "/company/expenses", "/company/documents",
            await lists.DriverOptionsAsync(companyId, ct),
            await lists.VehicleOptionsAsync(companyId, null, ct));
        return Page();
    }

    public async Task<IActionResult> OnGetCsvAsync(CancellationToken ct)
    {
        if (User.GetCompanyId() is not int companyId)
            return NotFound();
        var filter = ExpenseQuery.Read(companyId, null, DriverId, VehicleId, From, To, By, Pick);
        var result = await report.RunAsync(filter, ct);
        return File(ExpenseReport.Csv(result, filter, withDriver: true), "text/csv; charset=utf-8", ExpenseQuery.FileName(filter));
    }
}
