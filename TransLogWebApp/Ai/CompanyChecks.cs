using Microsoft.EntityFrameworkCore;
using TransLogWebApp.Data;

namespace TransLogWebApp.Ai;

/// <summary>
/// Part 7a2: a company's yes/no photo checks, used by the company page (/company/checks) and the TransLog page
/// (/sysadmin/companies/{id}/checks). A check is for one document type ("doc:5") or one event type ("event:3").
/// Never deleted, only switched off.
/// </summary>
public class CompanyChecks(AppDbContext db)
{
    public record Target(string Value, string Label, string Group);

    public record Row(CompanyCheck Check, string TargetValue, string TargetLabel, bool TargetOff);

    public record View(int? RouteId, string CompanyName, List<Row> Active, List<Row> Off, List<Target> Targets, string Who);

    public async Task<View> LoadAsync(int companyId, int? routeId, string companyName, string who)
    {
        var checks = await db.CompanyChecks.AsNoTracking().Include(c => c.DocumentType).Include(c => c.EventType)
            .Where(c => c.CompanyId == companyId).OrderBy(c => c.Id).ToListAsync();
        var rows = checks.Select(c => new Row(c,
            c.DocumentTypeId is int d ? $"doc:{d}" : $"event:{c.EventTypeId}",
            c.DocumentType is not null ? c.DocumentType.Name : c.EventType?.Name ?? "?",
            c.DocumentType is { IsActive: false } || c.EventType is { IsActive: false })).ToList();

        var targets = new List<Target>();
        foreach (var t in await AiPromptText.ActiveDocTypesAsync(db))
            targets.Add(new Target($"doc:{t.Id}", t.Name, "Document type"));
        foreach (var t in await AiPromptText.EventTypesForAsync(db, companyId))
            targets.Add(new Target($"event:{t.Id}", t.Name, "Event type"));

        return new View(routeId, companyName,
            rows.Where(r => r.Check.IsActive).ToList(),
            rows.Where(r => !r.Check.IsActive).ToList(),
            targets, who);
    }

    /// <summary>Adds a check. Returns an error to show, or null.</summary>
    public async Task<string?> AddAsync(int companyId, string? question, string? target, int? userId)
    {
        var clean = Clean(question);
        if (clean is null)
            return "Type the question first.";
        if (clean.Length > CompanyCheck.MaxQuestion)
            return $"Keep the question short: at most {CompanyCheck.MaxQuestion} characters.";
        var (docId, eventId) = await ParseTargetAsync(companyId, target);
        if (docId is null && eventId is null)
            return "Choose what the check is for.";
        if (await db.CompanyChecks.CountAsync(c => c.CompanyId == companyId && c.IsActive) >= CompanyCheck.MaxActive)
            return $"There are already {CompanyCheck.MaxActive} active checks. Switch one off first (every check goes to the AI with every photo).";
        if (await db.CompanyChecks.AnyAsync(c => c.CompanyId == companyId && c.Question == clean &&
                                                 c.DocumentTypeId == docId && c.EventTypeId == eventId))
            return "This check is already in the list (maybe switched off).";

        var now = DateTime.UtcNow;
        db.CompanyChecks.Add(new CompanyCheck
        {
            CompanyId = companyId,
            Question = clean,
            DocumentTypeId = docId,
            EventTypeId = eventId,
            IsActive = true,
            CreatedAt = now,
            CreatedById = userId,
            UpdatedAt = now,
            UpdatedById = userId,
        });
        await db.SaveChangesAsync();
        return null;
    }

    /// <summary>Changes a check's question, target or on/off. Returns an error to show, or null.</summary>
    public async Task<string?> SaveAsync(int companyId, int id, string? question, string? target, bool active, int? userId)
    {
        var check = await db.CompanyChecks.FirstOrDefaultAsync(c => c.Id == id && c.CompanyId == companyId);
        if (check is null)
            return "That check was not found.";
        var clean = Clean(question);
        if (clean is null)
            return "A check cannot be empty. Switch it off instead.";
        if (clean.Length > CompanyCheck.MaxQuestion)
            return $"Keep the question short: at most {CompanyCheck.MaxQuestion} characters.";
        var (docId, eventId) = await ParseTargetAsync(companyId, target);
        if (docId is null && eventId is null)
        {
            // The old target may be switched off now: keep it as it was.
            docId = check.DocumentTypeId;
            eventId = check.EventTypeId;
        }
        if (active && !check.IsActive &&
            await db.CompanyChecks.CountAsync(c => c.CompanyId == companyId && c.IsActive) >= CompanyCheck.MaxActive)
            return $"There are already {CompanyCheck.MaxActive} active checks. Switch one off first.";

        check.Question = clean;
        check.DocumentTypeId = docId;
        check.EventTypeId = eventId;
        check.IsActive = active;
        check.UpdatedAt = DateTime.UtcNow;
        check.UpdatedById = userId;
        await db.SaveChangesAsync();
        return null;
    }

    private async Task<(int? DocId, int? EventId)> ParseTargetAsync(int companyId, string? target)
    {
        var parts = (target ?? "").Split(':', 2);
        if (parts.Length != 2 || !int.TryParse(parts[1], out var id))
            return (null, null);
        if (parts[0] == "doc" && await db.DocumentTypes.AnyAsync(t => t.Id == id && t.IsActive))
            return (id, null);
        if (parts[0] == "event" && (await AiPromptText.EventTypesForAsync(db, companyId)).Any(t => t.Id == id))
            return (null, id);
        return (null, null);
    }

    private static string? Clean(string? text)
    {
        var clean = string.Join(' ', (text ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return clean.Length == 0 ? null : clean;
    }
}
