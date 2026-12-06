using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using TransLogWebApp.Ai;
using TransLogWebApp.Security;

namespace TransLogWebApp.Pages.Company;

/// <summary>Part 7a2: the company's yes/no photo checks. Owner, Admin and Manager (see Program.cs). TransLog can help from its own page.</summary>
public class ChecksModel(CompanyChecks checks) : PageModel
{
    public CompanyChecks.View ChecksView { get; private set; } = null!;

    public async Task<IActionResult> OnGetAsync()
    {
        if (User.GetCompanyId() is not int companyId)
            return NotFound();
        ChecksView = await checks.LoadAsync(companyId, null, User.GetCompanyName(), "company");
        return Page();
    }

    public async Task<IActionResult> OnPostAddAsync(string? question, string? target)
    {
        if (User.GetCompanyId() is not int companyId)
            return NotFound();
        var error = await checks.AddAsync(companyId, question, target, User.GetUserId());
        TempData[error is null ? "Message" : "Error"] = error ?? "Check added. The AI asks it from the next photo.";
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostSaveAsync(int checkId, string? question, string? target, bool active)
    {
        if (User.GetCompanyId() is not int companyId)
            return NotFound();
        var error = await checks.SaveAsync(companyId, checkId, question, target, active, User.GetUserId());
        TempData[error is null ? "Message" : "Error"] = error ?? (active ? "Check saved." : "Check switched off.");
        return RedirectToPage();
    }
}
