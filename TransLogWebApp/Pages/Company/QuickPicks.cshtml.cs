using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using TransLogWebApp.Data;
using TransLogWebApp.Security;

namespace TransLogWebApp.Pages.Company;

/// <summary>
/// Part 6d: the company's quick picks, one list per kind (photo, video, text). Owner, Admin and Manager (see Program.cs).
/// Picks are never deleted: Retire takes one off the phones, Bring back puts it on again.
/// </summary>
public class QuickPicksModel(AppDbContext db) : PageModel
{
    public record Row(int Id, string Text, bool IsActive, int Uses, DateTime? LastUsedAt);

    [BindProperty(SupportsGet = true)]
    public string Kind { get; set; } = "photo";

    public MediaKind MediaKind { get; private set; }

    public List<Row> Active { get; private set; } = [];

    public List<Row> Retired { get; private set; } = [];

    public string? Error { get; private set; }

    [BindProperty]
    public string? NewText { get; set; }

    public static string KindName(MediaKind k) => k switch
    {
        MediaKind.Video => "video",
        MediaKind.Text => "text",
        _ => "photo",
    };

    public static string KindLabel(MediaKind k) => k switch
    {
        MediaKind.Video => "Video",
        MediaKind.Text => "Text note",
        _ => "Photo",
    };

    private static MediaKind? ParseKind(string? s) => s?.ToLowerInvariant() switch
    {
        "photo" => MediaKind.Photo,
        "video" => MediaKind.Video,
        "text" => MediaKind.Text,
        _ => null,
    };

    public async Task<IActionResult> OnGetAsync()
    {
        if (User.GetCompanyId() is not int companyId)
            return NotFound();
        if (ParseKind(Kind) is not MediaKind kind)
            return LocalRedirect("/company/quickpicks");
        MediaKind = kind;
        await LoadAsync(companyId);
        return Page();
    }

    public async Task<IActionResult> OnPostAddAsync()
    {
        if (User.GetCompanyId() is not int companyId || ParseKind(Kind) is not MediaKind kind)
            return NotFound();
        MediaKind = kind;

        var text = Clean(NewText);
        if (text is null)
            return await Fail(companyId, "Type a quick pick first.");
        if (text.Length > QuickPick.MaxText)
            return await Fail(companyId, $"Keep it short: at most {QuickPick.MaxText} characters.");

        // The database compares without case, so "refuel" finds "Refuel".
        var existing = await db.QuickPicks.FirstOrDefaultAsync(q => q.CompanyId == companyId && q.Kind == kind && q.Text == text);
        if (existing is { IsActive: true })
            return await Fail(companyId, $"\"{existing.Text}\" is already in the list.");
        if (await ActiveCount(companyId, kind) >= QuickPick.MaxActivePerKind)
            return await Fail(companyId, $"The list is full ({QuickPick.MaxActivePerKind}). Retire one first.");

        if (existing is not null)
        {
            // Retired with the same name: bring it back instead of making a second one.
            existing.IsActive = true;
            await db.SaveChangesAsync();
            TempData["Message"] = $"\"{existing.Text}\" was retired and is back on the phones.";
        }
        else
        {
            db.QuickPicks.Add(new QuickPick
            {
                CompanyId = companyId,
                Kind = kind,
                Text = text,
                IsActive = true,
                CreatedAt = DateTime.UtcNow,
                CreatedById = User.GetUserId(),
            });
            try
            {
                await db.SaveChangesAsync();
            }
            catch (DbUpdateException)
            {
                return await Fail(companyId, $"\"{text}\" is already in the list.");
            }
            TempData["Message"] = $"\"{text}\" added. Phones get it the next time the app opens with signal.";
        }
        return Back(kind);
    }

    public async Task<IActionResult> OnPostRenameAsync(int id, string? text)
    {
        if (User.GetCompanyId() is not int companyId || ParseKind(Kind) is not MediaKind kind)
            return NotFound();
        MediaKind = kind;
        var pick = await db.QuickPicks.FirstOrDefaultAsync(q => q.Id == id && q.CompanyId == companyId && q.Kind == kind);
        if (pick is null)
            return NotFound();

        var clean = Clean(text);
        if (clean is null)
            return await Fail(companyId, "A quick pick cannot be empty. Use Retire to take it off the phones.");
        if (clean.Length > QuickPick.MaxText)
            return await Fail(companyId, $"Keep it short: at most {QuickPick.MaxText} characters.");
        if (clean == pick.Text)
            return Back(kind);
        // A change of capitals only ("refuel" to "Refuel") is the same pick.
        if (!string.Equals(clean, pick.Text, StringComparison.OrdinalIgnoreCase) &&
            await db.QuickPicks.AnyAsync(q => q.CompanyId == companyId && q.Kind == kind && q.Text == clean && q.Id != id))
            return await Fail(companyId, $"\"{clean}\" is already in the list (maybe retired).");

        var old = pick.Text;
        pick.Text = clean;
        await db.SaveChangesAsync();
        TempData["Message"] = $"\"{old}\" is now \"{clean}\". Items already sent keep the old name.";
        return Back(kind);
    }

    public async Task<IActionResult> OnPostRetireAsync(int id) => await SetActive(id, false);

    public async Task<IActionResult> OnPostRestoreAsync(int id) => await SetActive(id, true);

    private async Task<IActionResult> SetActive(int id, bool active)
    {
        if (User.GetCompanyId() is not int companyId || ParseKind(Kind) is not MediaKind kind)
            return NotFound();
        MediaKind = kind;
        var pick = await db.QuickPicks.FirstOrDefaultAsync(q => q.Id == id && q.CompanyId == companyId && q.Kind == kind);
        if (pick is null)
            return NotFound();
        if (active && !pick.IsActive && await ActiveCount(companyId, kind) >= QuickPick.MaxActivePerKind)
            return await Fail(companyId, $"The list is full ({QuickPick.MaxActivePerKind}). Retire one first.");

        pick.IsActive = active;
        await db.SaveChangesAsync();
        TempData["Message"] = active ? $"\"{pick.Text}\" is back on the phones." : $"\"{pick.Text}\" retired. It stays on items already sent.";
        return Back(kind);
    }

    private Task<int> ActiveCount(int companyId, MediaKind kind) =>
        db.QuickPicks.CountAsync(q => q.CompanyId == companyId && q.Kind == kind && q.IsActive);

    private async Task<IActionResult> Fail(int companyId, string message)
    {
        Error = message;
        await LoadAsync(companyId);
        return Page();
    }

    private LocalRedirectResult Back(MediaKind kind) => LocalRedirect("/company/quickpicks?kind=" + KindName(kind));

    /// <summary>Trimmed, inner spaces squeezed to one. Null when nothing is left.</summary>
    private static string? Clean(string? s)
    {
        if (string.IsNullOrWhiteSpace(s))
            return null;
        return string.Join(' ', s.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }

    private async Task LoadAsync(int companyId)
    {
        var kind = MediaKind;
        var rows = await db.QuickPicks.AsNoTracking()
            .Where(q => q.CompanyId == companyId && q.Kind == kind)
            .Select(q => new Row(
                q.Id,
                q.Text,
                q.IsActive,
                db.QuickPickUsages.Where(u => u.QuickPickId == q.Id).Sum(u => (int?)u.Count) ?? 0,
                db.QuickPickUsages.Where(u => u.QuickPickId == q.Id).Max(u => (DateTime?)u.LastUsedAt)))
            .ToListAsync();
        // Same order as a new driver's phone: most used first, then by name.
        Active = rows.Where(r => r.IsActive).OrderByDescending(r => r.Uses).ThenBy(r => r.Text, StringComparer.OrdinalIgnoreCase).ToList();
        Retired = rows.Where(r => !r.IsActive).OrderBy(r => r.Text, StringComparer.OrdinalIgnoreCase).ToList();
    }
}
