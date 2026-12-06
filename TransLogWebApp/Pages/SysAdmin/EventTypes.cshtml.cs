using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using TransLogWebApp.Data;

namespace TransLogWebApp.Pages.SysAdmin;

/// <summary>
/// The event groups and event types. One global list kept by TransLog (system admin) only; a company cannot change it.
/// A type belongs to exactly one group, is a Span or a Moment (can be changed), may have a distance of its own (Spans only), and may be limited to certain
/// companies. Nothing is deleted, only switched off. The locked type (Unknown) always stays on and for every company.
/// </summary>
public class EventTypesModel(AppDbContext db) : PageModel
{
    public const int MaxName = 60;
    public const int MaxCode = 30;
    public const int MaxDescription = 200;

    private static readonly Regex CodePattern = new("^[A-Za-z][A-Za-z0-9]*$", RegexOptions.Compiled);

    public record TypeRow(EventType Type, HashSet<int> CompanyIds);

    public record GroupRow(EventGroup Group, List<TypeRow> Types, bool HasLockedType);

    public List<GroupRow> Groups { get; private set; } = [];

    public List<TransLogWebApp.Data.Company> Companies { get; private set; } = [];

    /// <summary>The global distance cut-off in metres, shown as the hint on types that have none of their own.</summary>
    public int GlobalCutoff { get; private set; }

    public async Task OnGetAsync() => await LoadAsync();

    // ---- Groups ----

    public async Task<IActionResult> OnPostAddGroupAsync(string? name)
    {
        var clean = (name ?? "").Trim();
        if (clean.Length is 0 or > MaxName)
            return Fail($"Type a group name of 1 to {MaxName} characters.");
        if (await db.EventGroups.AnyAsync(g => g.Name == clean))
            return Fail($"There is already a group called {clean}.");

        var next = (await db.EventGroups.MaxAsync(g => (int?)g.SortOrder) ?? 0) + 1;
        db.EventGroups.Add(new EventGroup { Name = clean, SortOrder = next, IsActive = true, CreatedAt = DateTime.UtcNow });
        await db.SaveChangesAsync();
        return Done($"{clean} added.");
    }

    public async Task<IActionResult> OnPostSaveGroupAsync(int id, string? name, bool active)
    {
        var clean = (name ?? "").Trim();
        if (clean.Length is 0 or > MaxName)
            return Fail($"Type a group name of 1 to {MaxName} characters.");

        var group = await db.EventGroups.FirstOrDefaultAsync(g => g.Id == id);
        if (group is null)
            return NotFound();
        if (await db.EventGroups.AnyAsync(g => g.Name == clean && g.Id != id))
            return Fail($"There is already a group called {clean}.");
        if (!active && await db.EventTypes.AnyAsync(t => t.GroupId == id && t.IsLocked))
            return Fail($"{group.Name} holds a type that must stay on, so the group cannot be switched off.");

        group.Name = clean;
        group.IsActive = active;
        await db.SaveChangesAsync();
        return Done($"{clean} saved.");
    }

    // ---- Types ----

    public async Task<IActionResult> OnPostAddTypeAsync(int groupId, string? code, string? name, string? description, bool isMoment)
    {
        var cleanCode = (code ?? "").Trim();
        var cleanName = (name ?? "").Trim();
        var cleanDescription = CleanDescription(description);

        if (cleanCode.Length is 0 or > MaxCode || !CodePattern.IsMatch(cleanCode))
            return Fail($"The code must be 1 to {MaxCode} letters and digits, starting with a letter (for example TrafficDelay).");
        if (cleanName.Length is 0 or > MaxName)
            return Fail($"Type a name of 1 to {MaxName} characters.");
        if (cleanDescription is not null && cleanDescription.Length > MaxDescription)
            return Fail($"The description can be at most {MaxDescription} characters.");
        if (!await db.EventGroups.AnyAsync(g => g.Id == groupId))
            return NotFound();
        if (await db.EventTypes.AnyAsync(t => t.Code == cleanCode))
            return Fail($"There is already an event type with the code {cleanCode}.");
        if (await db.EventTypes.AnyAsync(t => t.Name == cleanName))
            return Fail($"There is already an event type called {cleanName}.");

        var next = (await db.EventTypes.MaxAsync(t => (int?)t.SortOrder) ?? 0) + 1;
        db.EventTypes.Add(new EventType
        {
            GroupId = groupId,
            Code = cleanCode,
            Name = cleanName,
            Description = cleanDescription,
            IsMoment = isMoment,
            IsActive = true,
            SortOrder = next,
            CreatedAt = DateTime.UtcNow,
        });
        await db.SaveChangesAsync();
        return Done($"{cleanName} added.");
    }

    public async Task<IActionResult> OnPostSaveTypeAsync(
        int id, int groupId, string? name, string? description, bool active, bool isMoment, int? distanceMetres, List<int>? companyIds)
    {
        var cleanName = (name ?? "").Trim();
        var cleanDescription = CleanDescription(description);

        if (cleanName.Length is 0 or > MaxName)
            return Fail($"Type a name of 1 to {MaxName} characters.");
        if (cleanDescription is not null && cleanDescription.Length > MaxDescription)
            return Fail($"The description can be at most {MaxDescription} characters.");

        var type = await db.EventTypes.FirstOrDefaultAsync(t => t.Id == id);
        if (type is null)
            return NotFound();
        if (!await db.EventGroups.AnyAsync(g => g.Id == groupId))
            return NotFound();
        if (await db.EventTypes.AnyAsync(t => t.Name == cleanName && t.Id != id))
            return Fail($"There is already an event type called {cleanName}.");

        // Moment or Span can be changed. The locked type keeps its setting.
        var moment = type.IsLocked ? type.IsMoment : isMoment;

        // A Moment is one point in time, so it has no distance of its own (switching to Moment clears it).
        int? distance = moment ? null : distanceMetres;
        if (distance is not null && (distance < SettingKeys.MinDistanceMetres || distance > SettingKeys.MaxDistanceMetres))
            return Fail($"The distance must be between {SettingKeys.MinDistanceMetres} and {SettingKeys.MaxDistanceMetres} metres, or empty to use the global one.");

        // The locked type always stays on and is always for every company.
        var wantedCompanies = type.IsLocked ? new List<int>() : (companyIds ?? new List<int>()).Distinct().ToList();
        if (wantedCompanies.Count > 0)
        {
            var known = await db.Companies.Where(c => wantedCompanies.Contains(c.Id)).Select(c => c.Id).ToListAsync();
            wantedCompanies = known;
        }

        type.GroupId = groupId;
        type.Name = cleanName;
        type.Description = cleanDescription;
        type.IsActive = type.IsLocked || active;
        type.IsMoment = moment;
        type.DistanceMetres = distance;

        var existing = await db.EventTypeCompanies.Where(l => l.EventTypeId == id).ToListAsync();
        db.EventTypeCompanies.RemoveRange(existing.Where(l => !wantedCompanies.Contains(l.CompanyId)));
        var have = existing.Select(l => l.CompanyId).ToHashSet();
        foreach (var companyId in wantedCompanies.Where(c => !have.Contains(c)))
            db.EventTypeCompanies.Add(new EventTypeCompany { EventTypeId = id, CompanyId = companyId });

        await db.SaveChangesAsync();
        return Done($"{cleanName} saved.");
    }

    // ---- Helpers ----

    private static string? CleanDescription(string? description)
    {
        var clean = (description ?? "").Trim();
        return clean.Length == 0 ? null : clean;
    }

    private IActionResult Fail(string message)
    {
        TempData["Error"] = message;
        return RedirectToPage();
    }

    private IActionResult Done(string message)
    {
        TempData["Message"] = message;
        return RedirectToPage();
    }

    private async Task LoadAsync()
    {
        GlobalCutoff = await db.GetIntSettingAsync(SettingKeys.DistanceCutoffMetres, SettingKeys.DefaultDistanceCutoffMetres);
        Companies = await db.Companies.AsNoTracking().OrderBy(c => c.Name).ToListAsync();

        var links = await db.EventTypeCompanies.AsNoTracking().ToListAsync();
        var byType = links.GroupBy(l => l.EventTypeId).ToDictionary(g => g.Key, g => g.Select(l => l.CompanyId).ToHashSet());

        var groups = await db.EventGroups.AsNoTracking().OrderBy(g => g.SortOrder).ThenBy(g => g.Name).ToListAsync();
        var types = await db.EventTypes.AsNoTracking()
            .OrderByDescending(t => t.IsActive).ThenBy(t => t.SortOrder).ThenBy(t => t.Name).ToListAsync();

        Groups = groups.Select(g =>
        {
            var rows = types.Where(t => t.GroupId == g.Id)
                .Select(t => new TypeRow(t, byType.TryGetValue(t.Id, out var set) ? set : new HashSet<int>()))
                .ToList();
            return new GroupRow(g, rows, rows.Any(r => r.Type.IsLocked));
        }).ToList();
    }
}
