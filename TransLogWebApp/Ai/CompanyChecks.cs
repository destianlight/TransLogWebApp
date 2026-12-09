using Microsoft.EntityFrameworkCore;
using TransLogWebApp.Data;
using TransLogWebApp.Timeline;

namespace TransLogWebApp.Ai;

/// <summary>Part 9a: what the check form sends (add and save use the same fields).</summary>
public class CheckForm
{
    /// <summary>A <see cref="CheckKind"/> number.</summary>
    public int Kind { get; set; }

    public string? Question { get; set; }

    /// <summary>"doc:5" or "event:3".</summary>
    public string? Target { get; set; }

    public int? NeedDoc { get; set; }

    public string? NeedReading { get; set; }

    /// <summary>"Photo" or "Video".</summary>
    public string? NeedMedia { get; set; }

    /// <summary>Save only: an unticked box sends nothing, so false.</summary>
    public bool Active { get; set; }
}

/// <summary>
/// Part 7a2: a company's checks, used by the company page (/company/checks) and the TransLog page
/// (/sysadmin/companies/{id}/checks). A check is for one document type ("doc:5") or one event type ("event:3").
/// Never deleted, only switched off.
/// Part 9a: besides the yes/no photo questions (asked to the AI), an event type can have event checks worked out from
/// what the event holds: a document of a type, a reading, a photo or a video. All of them show as a checklist on the
/// event in the timeline; a document type's photo questions show on whichever event the document lands in.
/// </summary>
public class CompanyChecks(AppDbContext db, TimelineState timeline)
{
    public record Target(string Value, string Label, string Group);

    public record Row(CompanyCheck Check, string TargetValue, string TargetLabel, bool TargetOff, string What);

    /// <summary>The active checks of one event type or one document type.</summary>
    public record Section(string Title, bool IsEvent, List<Row> Rows);

    public record View(int? RouteId, string CompanyName, List<Section> Sections, int ActiveCount, List<Row> Off,
        List<Target> Targets, List<(int Id, string Name)> DocTypes, string Who);

    public static readonly (CheckKind Kind, string Label)[] Kinds =
    [
        (CheckKind.PhotoQuestion, "Photo question (the AI answers yes or no)"),
        (CheckKind.HasDocument, "Event must have a document"),
        (CheckKind.HasReading, "Event must have a reading"),
        (CheckKind.HasMedia, "Event must have a photo or video"),
    ];

    public static string ReadingLabel(string? type) => (type ?? "").Trim().ToLowerInvariant() switch
    {
        "odometer" => "Odometer",
        "trip" => "Trip meter",
        "enginehours" => "Engine hours",
        "hubometer" => "Hubometer",
        "fuelgauge" => "Fuel gauge",
        var other => other,
    };

    /// <summary>What a check asks for, in a few words.</summary>
    public static string What(CompanyCheck c) => c.Kind switch
    {
        CheckKind.HasDocument => $"Has a document: {c.NeedDocumentType?.Name ?? "?"}",
        CheckKind.HasReading => $"Has a reading: {ReadingLabel(c.NeedReadingType)}",
        CheckKind.HasMedia => c.NeedMediaKind == MediaKind.Video ? "Has a video" : "Has a photo",
        _ => "Photo question",
    };

    public async Task<View> LoadAsync(int companyId, int? routeId, string companyName, string who)
    {
        var checks = await db.CompanyChecks.AsNoTracking()
            .Include(c => c.DocumentType).Include(c => c.EventType).Include(c => c.NeedDocumentType)
            .Where(c => c.CompanyId == companyId).OrderBy(c => c.Id).ToListAsync();
        var rows = checks.Select(c => new Row(c,
            c.DocumentTypeId is int d ? $"doc:{d}" : $"event:{c.EventTypeId}",
            c.DocumentType is not null ? c.DocumentType.Name : c.EventType?.Name ?? "?",
            c.DocumentType is { IsActive: false } || c.EventType is { IsActive: false },
            What(c))).ToList();

        var targets = new List<Target>();
        var eventTypes = await AiPromptText.EventTypesForAsync(db, companyId);
        foreach (var t in eventTypes)
            targets.Add(new Target($"event:{t.Id}", t.Name, "Event type"));
        var docTypes = await AiPromptText.ActiveDocTypesAsync(db);
        foreach (var t in docTypes)
            targets.Add(new Target($"doc:{t.Id}", t.Name, "Document type"));

        // Active checks grouped: event types first (in list order), then document types.
        var order = targets.Select((t, i) => (t.Value, i)).ToDictionary(x => x.Value, x => x.i);
        var active = rows.Where(r => r.Check.IsActive).ToList();
        var sections = active
            .GroupBy(r => r.TargetValue)
            .OrderBy(g => order.GetValueOrDefault(g.Key, int.MaxValue))
            .Select(g => new Section(g.First().TargetLabel, g.Key.StartsWith("event:"),
                g.OrderBy(r => r.Check.Kind == CheckKind.PhotoQuestion ? 1 : 0).ThenBy(r => r.Check.Id).ToList()))
            .ToList();

        return new View(routeId, companyName, sections, active.Count, rows.Where(r => !r.Check.IsActive).ToList(),
            targets, docTypes.Select(t => (t.Id, t.Name)).ToList(), who);
    }

    /// <summary>Adds a check. Returns an error to show, or null.</summary>
    public async Task<string?> AddAsync(int companyId, CheckForm form, int? userId)
    {
        var (check, error) = await ReadAsync(companyId, form, null);
        if (error is not null)
            return error;
        if (await TooManyAsync(companyId, check!.Kind, null) is string full)
            return full;
        if (await SameAsync(companyId, check, null))
            return "This check is already in the list (maybe switched off).";

        var now = DateTime.UtcNow;
        check.CompanyId = companyId;
        check.IsActive = true;
        check.CreatedAt = now;
        check.CreatedById = userId;
        check.UpdatedAt = now;
        check.UpdatedById = userId;
        db.CompanyChecks.Add(check);
        await db.SaveChangesAsync();
        await ChangedAsync(companyId);
        return null;
    }

    /// <summary>Changes a check (what it asks, what it is for, on/off). Returns an error to show, or null.</summary>
    public async Task<string?> SaveAsync(int companyId, int id, CheckForm form, int? userId)
    {
        var check = await db.CompanyChecks.FirstOrDefaultAsync(c => c.Id == id && c.CompanyId == companyId);
        if (check is null)
            return "That check was not found.";
        var (read, error) = await ReadAsync(companyId, form, check);
        if (error is not null)
            return error;
        if (form.Active && (!check.IsActive || check.Kind != read!.Kind) &&
            await TooManyAsync(companyId, read!.Kind, check.Id) is string full)
            return full;
        if (await SameAsync(companyId, read!, check.Id))
            return "Another check already asks the same.";

        check.Kind = read.Kind;
        check.Question = read.Question;
        check.DocumentTypeId = read.DocumentTypeId;
        check.EventTypeId = read.EventTypeId;
        check.NeedDocumentTypeId = read.NeedDocumentTypeId;
        check.NeedReadingType = read.NeedReadingType;
        check.NeedMediaKind = read.NeedMediaKind;
        check.IsActive = form.Active;
        check.UpdatedAt = DateTime.UtcNow;
        check.UpdatedById = userId;
        await db.SaveChangesAsync();
        await ChangedAsync(companyId);
        return null;
    }

    /// <summary>Turns the form into a check (not saved). "old" = the check being saved, to keep a switched-off target.</summary>
    private async Task<(CompanyCheck? Check, string? Error)> ReadAsync(int companyId, CheckForm form, CompanyCheck? old)
    {
        if (!Enum.IsDefined(typeof(CheckKind), form.Kind))
            return (null, "Choose what kind of check it is.");
        var kind = (CheckKind)form.Kind;
        var text = Clean(form.Question);
        if (text?.Length > CompanyCheck.MaxQuestion)
            return (null, $"Keep it short: at most {CompanyCheck.MaxQuestion} characters.");

        var (docId, eventId) = await ParseTargetAsync(companyId, form.Target);
        if (docId is null && eventId is null && old is not null)
        {
            // The old target may be switched off now: keep it as it was.
            docId = old.DocumentTypeId;
            eventId = old.EventTypeId;
        }
        if (docId is null && eventId is null)
            return (null, "Choose what the check is for.");

        var check = new CompanyCheck { Kind = kind, DocumentTypeId = docId, EventTypeId = eventId };
        switch (kind)
        {
            case CheckKind.PhotoQuestion:
                if (text is null)
                    return (null, "Type the question first.");
                check.Question = text;
                return (check, null);

            case CheckKind.HasDocument:
                if (eventId is null)
                    return (null, "A \"must have\" check is for an event type, not a document type.");
                var oldNeed = old?.NeedDocumentTypeId;
                var doc = form.NeedDoc is int need
                    ? await db.DocumentTypes.AsNoTracking().Where(t => t.Id == need && (t.IsActive || t.Id == oldNeed))
                        .Select(t => new { t.Id, t.Name }).FirstOrDefaultAsync()
                    : null;
                if (doc is null)
                    return (null, "Choose the document the event must have.");
                check.NeedDocumentTypeId = doc.Id;
                check.Question = text ?? doc.Name;
                return (check, null);

            case CheckKind.HasReading:
                if (eventId is null)
                    return (null, "A \"must have\" check is for an event type, not a document type.");
                var reading = CompanyCheck.ReadingTypes.FirstOrDefault(r => string.Equals(r, form.NeedReading, StringComparison.OrdinalIgnoreCase));
                if (reading is null)
                    return (null, "Choose the reading the event must have.");
                check.NeedReadingType = reading;
                check.Question = text ?? $"{ReadingLabel(reading)} reading";
                return (check, null);

            default:
                if (eventId is null)
                    return (null, "A \"must have\" check is for an event type, not a document type.");
                var video = string.Equals(form.NeedMedia, "Video", StringComparison.OrdinalIgnoreCase);
                check.NeedMediaKind = video ? MediaKind.Video : MediaKind.Photo;
                check.Question = text ?? (video ? "A video" : "A photo");
                return (check, null);
        }
    }

    private async Task<string?> TooManyAsync(int companyId, CheckKind kind, int? exceptId)
    {
        var question = kind == CheckKind.PhotoQuestion;
        var active = db.CompanyChecks.Where(c => c.CompanyId == companyId && c.IsActive && c.Id != exceptId);
        var count = question
            ? await active.CountAsync(c => c.Kind == CheckKind.PhotoQuestion)
            : await active.CountAsync(c => c.Kind != CheckKind.PhotoQuestion);
        if (question && count >= CompanyCheck.MaxActive)
            return $"There are already {CompanyCheck.MaxActive} active photo questions. Switch one off first (every question goes to the AI with every photo).";
        if (!question && count >= CompanyCheck.MaxActiveEvent)
            return $"There are already {CompanyCheck.MaxActiveEvent} active event checks. Switch one off first.";
        return null;
    }

    private async Task<bool> SameAsync(int companyId, CompanyCheck c, int? exceptId)
    {
        var same = db.CompanyChecks.Where(x => x.CompanyId == companyId && x.Id != exceptId && x.Kind == c.Kind &&
                                               x.DocumentTypeId == c.DocumentTypeId && x.EventTypeId == c.EventTypeId);
        if (c.Kind == CheckKind.PhotoQuestion)
            return await same.AnyAsync(x => x.Question == c.Question);
        return await same.AnyAsync(x => x.NeedDocumentTypeId == c.NeedDocumentTypeId && x.NeedReadingType == c.NeedReadingType &&
                                        x.NeedMediaKind == c.NeedMediaKind);
    }

    /// <summary>The company's recent events are checked again with the new list.</summary>
    private async Task ChangedAsync(int companyId)
    {
        await EventChecker.RecheckCompanyAsync(db, companyId);
        timeline.Wake();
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
