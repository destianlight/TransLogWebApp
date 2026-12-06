using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using TransLogWebApp.Ai;
using TransLogWebApp.Data;
using TransLogWebApp.Security;

namespace TransLogWebApp.Pages.SysAdmin;

/// <summary>Part 7a2: a company's yes/no photo checks, seen and managed by TransLog to monitor and help.</summary>
public class CompanyChecksModel(AppDbContext db, CompanyChecks checks) : PageModel
{
    public int Id { get; private set; }

    public CompanyChecks.View ChecksView { get; private set; } = null!;

    public async Task<IActionResult> OnGetAsync(int id)
    {
        var name = await db.Companies.AsNoTracking().Where(c => c.Id == id).Select(c => c.Name).FirstOrDefaultAsync();
        if (name is null)
            return NotFound();
        Id = id;
        ChecksView = await checks.LoadAsync(id, id, name, "sysadmin");
        return Page();
    }

    public async Task<IActionResult> OnPostAddAsync(int id, string? question, string? target)
    {
        if (!await db.Companies.AnyAsync(c => c.Id == id))
            return NotFound();
        var error = await checks.AddAsync(id, question, target, User.GetUserId());
        TempData[error is null ? "Message" : "Error"] = error ?? "Check added.";
        return RedirectToPage(new { id });
    }

    public async Task<IActionResult> OnPostSaveAsync(int id, int checkId, string? question, string? target, bool active)
    {
        if (!await db.Companies.AnyAsync(c => c.Id == id))
            return NotFound();
        var error = await checks.SaveAsync(id, checkId, question, target, active, User.GetUserId());
        TempData[error is null ? "Message" : "Error"] = error ?? (active ? "Check saved." : "Check switched off.");
        return RedirectToPage(new { id });
    }
}
