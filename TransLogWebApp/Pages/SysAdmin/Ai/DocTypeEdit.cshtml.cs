using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using TransLogWebApp.Ai;
using TransLogWebApp.Data;
using TransLogWebApp.Security;

namespace TransLogWebApp.Pages.SysAdmin.Ai;

/// <summary>
/// Part 7a2: add or change a document type. One text box with the json definition; it is checked on save and refused
/// when it cannot be used. Key, name, group and event hint are taken from the json. The key never changes. Every saved
/// change of the definition makes a new version; the old one is kept in the history.
/// </summary>
public class DocTypeEditModel(AppDbContext db) : PageModel
{
    public const int MaxDefinition = 30_000;

    public record HistoryRow(int Version, DateTime SavedAt, string? By, string Definition);

    [BindProperty(SupportsGet = true)]
    public int? Id { get; set; }

    /// <summary>?from=3 loads an older version into the box (not saved until Save).</summary>
    [BindProperty(SupportsGet = true, Name = "from")]
    public int? From { get; set; }

    public DocumentType? DocType { get; private set; }

    [BindProperty]
    public string? Definition { get; set; }

    [BindProperty]
    public bool Active { get; set; } = true;

    public List<string> Errors { get; private set; } = [];

    public List<HistoryRow> History { get; private set; } = [];

    /// <summary>This type as the extractor gets it in {{DocType}}.</summary>
    public string AiText { get; private set; } = "";

    public async Task<IActionResult> OnGetAsync()
    {
        if (Id is int id)
        {
            DocType = await db.DocumentTypes.AsNoTracking().FirstOrDefaultAsync(t => t.Id == id);
            if (DocType is null)
                return NotFound();
            Definition = DocType.Definition;
            Active = DocType.IsActive;
            if (From is int from)
            {
                var old = await db.DocumentTypeHistories.AsNoTracking()
                    .FirstOrDefaultAsync(h => h.DocumentTypeId == id && h.Version == from);
                if (old is not null)
                    Definition = old.Definition;
            }
        }
        else
        {
            Definition = StarterDefinition;
        }
        await LoadExtrasAsync();
        return Page();
    }

    /// <summary>Lays the json out neatly without saving.</summary>
    public async Task<IActionResult> OnPostTidyAsync()
    {
        if (!await LoadTypeAsync())
            return NotFound();
        if (DocTypeDefinitions.Parse(Definition, out var errors) is null)
            Errors = errors;
        else
            Definition = DocTypeDefinitions.Pretty(Definition!);
        await LoadExtrasAsync();
        return Page();
    }

    public async Task<IActionResult> OnPostSaveAsync()
    {
        if (!await LoadTypeAsync())
            return NotFound();

        var text = (Definition ?? "").Replace("\r\n", "\n").Trim();
        if (text.Length > MaxDefinition)
            return await Refuse($"The definition is too long ({text.Length:N0} characters, at most {MaxDefinition:N0}).");

        var def = DocTypeDefinitions.Parse(text, out var errors);
        if (def is null)
            return await Refuse(errors.ToArray());

        if (DocType is not null && !string.Equals(def.Key, DocType.Key, StringComparison.Ordinal))
            return await Refuse($"The key cannot change: keep \"key\": \"{DocType.Key}\" (make a new type for a new key).");
        var otherId = DocType?.Id ?? 0;
        if (await db.DocumentTypes.AnyAsync(t => t.Key == def.Key && t.Id != otherId))
            return await Refuse($"There is already a document type with key {def.Key}.");
        if (await db.DocumentTypes.AnyAsync(t => t.Name == def.Name && t.Id != otherId))
            return await Refuse($"There is already a document type called {def.Name}.");
        if (def.EventHint is not null && !await db.EventTypes.AnyAsync(e => e.Code == def.EventHint))
            return await Refuse($"\"eventHint\" {def.EventHint} is not an event type code (see Event types), or use null.");

        var userId = User.GetUserId();
        var now = DateTime.UtcNow;

        if (DocType is null)
        {
            var next = (await db.DocumentTypes.MaxAsync(t => (int?)t.SortOrder) ?? 0) + 1;
            var added = new DocumentType
            {
                Key = def.Key,
                Name = def.Name,
                Group = def.Group,
                DefaultEventHint = def.EventHint,
                Definition = text,
                Version = 1,
                IsActive = Active,
                SortOrder = next,
                UpdatedAt = now,
                UpdatedById = userId,
            };
            db.DocumentTypes.Add(added);
            await db.SaveChangesAsync();
            TempData["Message"] = $"{def.Name} added.";
            return Redirect($"/sysadmin/ai/doc-types/edit/{added.Id}");
        }

        var tracked = await db.DocumentTypes.FirstAsync(t => t.Id == DocType.Id);
        var definitionChanged = tracked.Definition != text;
        if (!definitionChanged && tracked.IsActive == Active)
        {
            TempData["Message"] = "Nothing changed.";
            return Redirect($"/sysadmin/ai/doc-types/edit/{tracked.Id}");
        }

        if (definitionChanged)
        {
            db.DocumentTypeHistories.Add(new DocumentTypeHistory
            {
                DocumentTypeId = tracked.Id,
                Version = tracked.Version,
                Definition = tracked.Definition,
                SavedAt = tracked.UpdatedAt,
                SavedById = tracked.UpdatedById,
            });
            tracked.Version++;
            tracked.Definition = text;
            tracked.Name = def.Name;
            tracked.Group = def.Group;
            tracked.DefaultEventHint = def.EventHint;
        }
        tracked.IsActive = Active;
        tracked.UpdatedAt = now;
        tracked.UpdatedById = userId;
        await db.SaveChangesAsync();

        TempData["Message"] = definitionChanged
            ? $"{def.Name} saved as v{tracked.Version}{(Active ? "" : " (off)")}."
            : $"{def.Name} switched {(Active ? "on" : "off")}.";
        return Redirect($"/sysadmin/ai/doc-types/edit/{tracked.Id}");
    }

    private async Task<bool> LoadTypeAsync()
    {
        if (Id is not int id)
            return true;
        DocType = await db.DocumentTypes.AsNoTracking().FirstOrDefaultAsync(t => t.Id == id);
        return DocType is not null;
    }

    private async Task<IActionResult> Refuse(params string[] errors)
    {
        Errors = errors.ToList();
        await LoadExtrasAsync();
        return Page();
    }

    private async Task LoadExtrasAsync()
    {
        if (DocType is not null)
        {
            var rows = await db.DocumentTypeHistories.AsNoTracking().Where(h => h.DocumentTypeId == DocType.Id)
                .OrderByDescending(h => h.Version).ToListAsync();
            var ids = rows.Where(h => h.SavedById is not null).Select(h => h.SavedById!.Value).Distinct().ToList();
            var names = await db.Users.AsNoTracking().Where(u => ids.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.FullName);
            History = rows.Select(h => new HistoryRow(h.Version, h.SavedAt,
                h.SavedById is int uid ? names.GetValueOrDefault(uid) : "TransLog", h.Definition)).ToList();
        }

        if (DocTypeDefinitions.Parse(Definition, out _) is not null)
            AiText = AiPromptText.DocTypeText(new DocumentType { Definition = Definition! });
    }

    private const string StarterDefinition = """
        {
          "key": "NewType",
          "name": "New document type",
          "group": "General",
          "eventHint": null,
          "useWhen": "When the AI should pick this type.",
          "place": "Supplier",
          "date": "DocAt",
          "fields": [
            { "name": "Total", "slot": "Money1", "hint": "Total incl. VAT", "req": true },
            { "name": "Supplier", "slot": "Text1", "hint": "Business name and town" },
            { "name": "DocAt", "slot": "Date1", "hint": "Date and time on the document" }
          ],
          "lines": { "use": false }
        }
        """;
}
