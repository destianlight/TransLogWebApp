using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using TransLogWebApp.Ai;
using TransLogWebApp.Data;
using TransLogWebApp.Security;

namespace TransLogWebApp.Pages.SysAdmin.Ai;

/// <summary>
/// Part 7a2: one prompt key. A big text box with the active version (or the one asked for with ?v=), Copy and Save.
/// Saving always makes a new version and makes it active. Any older version can be made active again.
/// </summary>
public class PromptEditModel(AppDbContext db) : PageModel
{
    public const int MaxText = 50_000;

    public record VersionRow(AiPrompt Prompt, string? By);

    [BindProperty(SupportsGet = true)]
    public string Key { get; set; } = "";

    [BindProperty(SupportsGet = true, Name = "v")]
    public int? V { get; set; }

    public List<VersionRow> Versions { get; private set; } = [];

    /// <summary>The version in the text box (null for a new key).</summary>
    public AiPrompt? Shown { get; private set; }

    public string? AnswerFormat { get; private set; }

    /// <summary>The whole text as the AI gets it, with the lists filled in and the item details left as markers.</summary>
    public string Preview { get; private set; } = "";

    public async Task<IActionResult> OnGetAsync()
    {
        if (!AiPromptText.IsValidKey(Key))
            return NotFound();
        await LoadAsync();
        return Page();
    }

    public async Task<IActionResult> OnPostSaveAsync(string? text, bool think, string? note)
    {
        if (!AiPromptText.IsValidKey(Key))
            return NotFound();

        var clean = (text ?? "").Replace("\r\n", "\n").Trim();
        if (clean.Length == 0)
            return Fail("The prompt is empty.");
        if (clean.Length > MaxText)
            return Fail($"The prompt is too long ({clean.Length:N0} characters, at most {MaxText:N0}).");
        var cleanNote = (note ?? "").Trim();
        if (cleanNote.Length > AiPrompt.MaxNote)
            return Fail($"The note can be at most {AiPrompt.MaxNote} characters.");

        var active = await db.AiPrompts.FirstOrDefaultAsync(p => p.Key == Key && p.IsActive);
        if (active is not null && active.Text == clean && active.Think == think)
        {
            TempData["Message"] = $"Nothing changed: v{active.Version} stays active.";
            return RedirectToPage(new { key = Key });
        }

        var next = (await db.AiPrompts.Where(p => p.Key == Key).MaxAsync(p => (int?)p.Version) ?? 0) + 1;

        // Two steps in one transaction: only one version per key may be active at any moment.
        await using var tx = await db.Database.BeginTransactionAsync();
        if (active is not null)
        {
            active.IsActive = false;
            await db.SaveChangesAsync();
        }
        db.AiPrompts.Add(new AiPrompt
        {
            Key = Key,
            Version = next,
            Text = clean,
            Think = think,
            IsActive = true,
            Note = cleanNote.Length == 0 ? null : cleanNote,
            CreatedAt = DateTime.UtcNow,
            CreatedById = User.GetUserId(),
        });
        await db.SaveChangesAsync();
        await tx.CommitAsync();

        var message = $"Saved as v{next}, now active.";
        var unknown = AiPromptText.UnknownPlaceholders(clean);
        if (unknown.Count > 0)
            message += $" Note: TransLog does not fill in {string.Join(", ", unknown.Select(u => "{{" + u + "}}"))}; it will be sent as \"(none)\".";
        TempData["Message"] = message;
        return RedirectToPage(new { key = Key });
    }

    public async Task<IActionResult> OnPostActivateAsync(int version)
    {
        if (!AiPromptText.IsValidKey(Key))
            return NotFound();
        var wanted = await db.AiPrompts.FirstOrDefaultAsync(p => p.Key == Key && p.Version == version);
        if (wanted is null)
            return NotFound();
        if (wanted.IsActive)
            return RedirectToPage(new { key = Key });

        await using var tx = await db.Database.BeginTransactionAsync();
        var active = await db.AiPrompts.FirstOrDefaultAsync(p => p.Key == Key && p.IsActive);
        if (active is not null)
        {
            active.IsActive = false;
            await db.SaveChangesAsync();
        }
        wanted.IsActive = true;
        await db.SaveChangesAsync();
        await tx.CommitAsync();

        TempData["Message"] = $"v{version} is active again. Items analysed from now on use it.";
        return RedirectToPage(new { key = Key });
    }

    private IActionResult Fail(string message)
    {
        TempData["Error"] = message;
        return RedirectToPage(new { key = Key, v = V });
    }

    private async Task LoadAsync()
    {
        var versions = await db.AiPrompts.AsNoTracking().Where(p => p.Key == Key)
            .OrderByDescending(p => p.Version).ToListAsync();
        var userIds = versions.Where(p => p.CreatedById is not null).Select(p => p.CreatedById!.Value).Distinct().ToList();
        var names = await db.Users.AsNoTracking().Where(u => userIds.Contains(u.Id))
            .ToDictionaryAsync(u => u.Id, u => u.FullName);
        Versions = versions.Select(p => new VersionRow(p,
            p.CreatedById is int id ? names.GetValueOrDefault(id) : "TransLog")).ToList();

        Shown = V is int v ? versions.FirstOrDefault(p => p.Version == v) : null;
        Shown ??= versions.FirstOrDefault(p => p.IsActive) ?? versions.FirstOrDefault();
        AnswerFormat = AiPromptText.AnswerFormat(Key);

        if (Shown is not null)
        {
            var values = new Dictionary<string, string?>
            {
                ["DocTypeList"] = AiPromptText.DocTypeListText(await AiPromptText.ActiveDocTypesAsync(db)),
                ["DocType"] = "[the document type the router found: its fields, lines and rules]",
                ["Router"] = "[the router's answer]",
                ["RouterConfidence"] = "[the router's confidence]",
                ["EventTypes"] = AiPromptText.EventTypesText(await AiPromptText.EventTypesForAsync(db, null)),
                ["Checks"] = "[the company's active checks]",
                ["DriverHint"] = "[the driver's quick pick]",
                ["Caption"] = "[the caption or the note]",
                ["CapturedAt"] = "[capture time]",
                ["Place"] = "[place from GPS]",
                ["Vehicle"] = "[vehicle]",
                ["Item"] = "[event.match: the unclear item from its saved analysis]",
                ["Candidates"] = "[event.match: the vehicle's events within 12 hours, one line each with its eventId]",
                ["Why"] = "[event.match: why the rules could not place the item]",
            };
            Preview = AiPromptText.Compose(Key, Shown.Text, values);
        }
    }
}
