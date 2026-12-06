using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using TransLogWebApp.Ai;
using TransLogWebApp.Data;

namespace TransLogWebApp.Pages.SysAdmin.Ai;

/// <summary>Part 7a2: the AI prompts, one row per key with its active version. A new key is made by opening it.</summary>
public class PromptsModel(AppDbContext db) : PageModel
{
    public record Row(string Key, int? ActiveVersion, int Versions, bool Think, DateTime LastSaved, bool HasFormat);

    public List<Row> Rows { get; private set; } = [];

    public async Task OnGetAsync()
    {
        var all = await db.AiPrompts.AsNoTracking()
            .Select(p => new { p.Key, p.Version, p.IsActive, p.Think, p.CreatedAt })
            .ToListAsync();
        Rows = all.GroupBy(p => p.Key)
            .Select(g =>
            {
                var active = g.FirstOrDefault(p => p.IsActive);
                return new Row(g.Key, active?.Version, g.Count(), active?.Think ?? false, g.Max(p => p.CreatedAt),
                    AiPromptText.AnswerFormat(g.Key) is not null);
            })
            .OrderBy(r => r.Key)
            .ToList();
    }

    public IActionResult OnPostNew(string? key)
    {
        var clean = (key ?? "").Trim().ToLowerInvariant();
        if (!AiPromptText.IsValidKey(clean))
        {
            TempData["Error"] = $"A key is lower case letters and digits, parts joined by dots (e.g. event.match), at most {AiPrompt.MaxKey} characters.";
            return RedirectToPage();
        }
        return Redirect($"/sysadmin/ai/prompts/{clean}");
    }
}
