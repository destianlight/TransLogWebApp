using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using TransLogWebApp.Ai;
using TransLogWebApp.Security;

namespace TransLogWebApp.Pages.Company;

/// <summary>Part 7a2: the company's checks (9a: photo questions and event checks). Owner, Admin and Manager (see Program.cs). TransLog can help from its own page.</summary>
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

    public async Task<IActionResult> OnPostAddAsync(CheckForm form)
    {
        if (User.GetCompanyId() is not int companyId)
            return NotFound();
        var error = await checks.AddAsync(companyId, form, User.GetUserId());
        TempData[error is null ? "Message" : "Error"] = error ?? "Check added. Photo questions are asked from the next photo; event checks show on the timeline within a minute.";
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostSaveAsync(int checkId, CheckForm form)
    {
        if (User.GetCompanyId() is not int companyId)
            return NotFound();
        var error = await checks.SaveAsync(companyId, checkId, form, User.GetUserId());
        TempData[error is null ? "Message" : "Error"] = error ?? (form.Active ? "Check saved." : "Check switched off.");
        return RedirectToPage();
    }
}
