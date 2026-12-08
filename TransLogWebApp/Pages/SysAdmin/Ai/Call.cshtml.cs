using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using TransLogWebApp.Data;

namespace TransLogWebApp.Pages.SysAdmin.Ai;

/// <summary>Read-only view of AI results already stored by TransLog. Does not capture or persist prompts.</summary>
public class CallModel(AppDbContext db) : PageModel
{
    public long MediaId { get; private set; }
    public List<MediaAnalysis> Analyses { get; private set; } = [];
    public List<AiCall> Calls { get; private set; } = [];

    public async Task<IActionResult> OnGetAsync(long mediaId, CancellationToken ct)
    {
        MediaId = mediaId;
        Analyses = await db.MediaAnalyses.AsNoTracking()
            .Where(a => a.MediaId == mediaId)
            .OrderByDescending(a => a.Id)
            .ToListAsync(ct);
        Calls = await db.AiCalls.AsNoTracking()
            .Where(c => c.MediaId == mediaId)
            .OrderBy(c => c.Id)
            .ToListAsync(ct);

        if (Analyses.Count == 0 && Calls.Count == 0)
            return NotFound();

        return Page();
    }
}
