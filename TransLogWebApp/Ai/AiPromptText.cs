using System.Text;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using TransLogWebApp.Data;

namespace TransLogWebApp.Ai;

/// <summary>
/// Everything about turning a stored prompt into the text the AI gets. The placeholders are filled in by code; the
/// answer format (json shape) per prompt key is fixed HERE and added after the prompt text, so a prompt pasted on the
/// page can never break the code that reads the answer.
///
/// A photo goes through two prompts: the router (media.classify: what kind of photo is it) and then ONE extractor
/// chosen by the router's answer (media.extract.document, media.extract.reading or media.extract.scene). The extractor
/// also gives the event hints, because it sees the photo, the scene and the extracted fields together.
/// </summary>
public static partial class AiPromptText
{
    /// <summary>The router: looks at the photo only and says document (with its type), reading, scene or other.</summary>
    public const string MediaClassify = "media.classify";

    /// <summary>The extractor for a document photo; gets only the one document type the router found.</summary>
    public const string MediaDocument = "media.extract.document";

    /// <summary>The extractor for a gauge or display photo.</summary>
    public const string MediaReading = "media.extract.reading";

    /// <summary>The extractor for any other photo (also used when the router cannot tell).</summary>
    public const string MediaScene = "media.extract.scene";

    public const string NoteText = "note.text";

    /// <summary>Part 8b: the timeline asks where an unclear item belongs (attach to an event, a new event, or unsure). Text only, no photo.</summary>
    public const string EventMatch = "event.match";

    /// <summary>The placeholders the code fills in, with what they hold (shown on the prompt page).</summary>
    public static readonly (string Name, string Meaning)[] Placeholders =
    [
        ("DocTypeList", "router: the active document types, one line each: key and when to use it"),
        ("DocType", "extractor: the one document type the router found: its fields with hints, lines, categories and its own rules"),
        ("Router", "extractor: the router's answer (kind, docType, confidence) as json"),
        ("RouterConfidence", "extractor: the router's confidence, 0 to 1"),
        ("EventTypes", "the event types for the company: code, Span/Moment and description"),
        ("Checks", "the company's active yes/no photo checks that fit this photo, each with its id and what it applies to"),
        ("DriverHint", "the quick pick the driver tapped, if any"),
        ("Caption", "the driver's caption on a photo, or the text of a text note"),
        ("CapturedAt", "when the item was captured (South African time)"),
        ("Place", "the place from the GPS position"),
        ("Vehicle", "the vehicle linked at capture time"),
        ("Item", "event.match: the unclear item, from its saved analysis (kind, summary, its own time and place, hints, fields)"),
        ("Candidates", "event.match: the vehicle's events within 12 hours of the item (at most 8), one line each with its eventId"),
        ("Why", "event.match: why the timeline's rules could not place the item"),
    ];

    /// <summary>The answer shape per prompt key. A key without one gets no format (for later keys).</summary>
    private static readonly Dictionary<string, string> AnswerFormats = new(StringComparer.Ordinal)
    {
        [MediaClassify] = """
            { "kind": "document|reading|scene|other", "docType": "FuelSlip", "confidence": 0.9 }
            """,
        [MediaDocument] = """
            {
              "summary": "one line",
              "documents": [ { "docType": "FuelSlip", "fields": { "Amount": 2345.60 }, "lines": [ { "description": "", "code": "", "qty": 0, "unit": "", "unitPrice": 0, "discount": 0, "vat": 0, "lineTotal": 0, "category": "", "note": "" } ], "extra": { }, "confidence": 0.9, "flags": [] } ],
              "scene": { "description": "", "visible": [], "state": [], "textSeen": [] },
              "checks": [ { "checkId": 14, "answer": "yes|no|unclear" } ],
              "eventHints": [ { "type": "Refuel", "confidence": 0.9 } ],
              "eventTime": "2026-12-06T14:51",
              "eventPlace": "",
              "confidence": 0.9,
              "flags": []
            }
            """,
        [MediaReading] = """
            {
              "summary": "one line",
              "readings": [ { "type": "odometer|trip|engineHours|hubometer|fuelGauge", "value": 0, "unit": "km|h|%", "rawText": "", "confidence": 0.9, "note": "" } ],
              "scene": { "description": "", "visible": [], "state": [], "textSeen": [] },
              "checks": [ { "checkId": 14, "answer": "yes|no|unclear" } ],
              "eventHints": [ { "type": "Stop", "confidence": 0.5 } ],
              "eventTime": null,
              "eventPlace": null,
              "confidence": 0.9,
              "flags": []
            }
            """,
        [MediaScene] = """
            {
              "summary": "one line",
              "scene": { "description": "", "visible": [], "state": [], "textSeen": [] },
              "checks": [ { "checkId": 14, "answer": "yes|no|unclear" } ],
              "eventHints": [ { "type": "Refuel", "confidence": 0.9 } ],
              "eventTime": null,
              "eventPlace": null,
              "confidence": 0.9,
              "flags": []
            }
            """,
        [EventMatch] = """
            { "decision": "attach|new|unsure", "eventId": 123, "eventType": "Refuel", "confidence": 0.8, "reason": "one short line" }
            """,
        [NoteText] = """
            { "summary": "", "eventHints": [ { "type": "", "confidence": 0 } ], "eventTime": null, "eventPlace": null, "confidence": 0.8, "flags": [] }
            """,
    };

    /// <summary>The fixed words put between the prompt and the answer shape.</summary>
    public const string AnswerIntro =
        "ANSWER FORMAT:\nReply with ONE json object only, no other text and no ``` marks, in exactly this shape. " +
        "Leave out what you do not find; use null or [] for an empty part.";

    [GeneratedRegex(@"\{\{\s*([A-Za-z]+)\s*\}\}")]
    private static partial Regex PlaceholderPattern();

    [GeneratedRegex(@"^[a-z][a-z0-9]*(\.[a-z0-9]+)*$")]
    private static partial Regex KeyPattern();

    public static bool IsValidKey(string key) => key.Length <= AiPrompt.MaxKey && KeyPattern().IsMatch(key);

    public static string? AnswerFormat(string key) => AnswerFormats.GetValueOrDefault(key);

    /// <summary>The keys the code knows today (they have an answer format).</summary>
    public static IEnumerable<string> KnownKeys => AnswerFormats.Keys;

    /// <summary>Placeholders in the text that the code does not fill in (likely typing mistakes).</summary>
    public static List<string> UnknownPlaceholders(string text)
    {
        var known = Placeholders.Select(p => p.Name).ToHashSet(StringComparer.Ordinal);
        return PlaceholderPattern().Matches(text).Select(m => m.Groups[1].Value)
            .Where(n => !known.Contains(n)).Distinct().ToList();
    }

    /// <summary>The prompt with its placeholders filled, then the answer format. Missing values become "(none)".</summary>
    public static string Compose(string key, string text, IReadOnlyDictionary<string, string?> values)
    {
        var filled = PlaceholderPattern().Replace(text, m =>
            values.TryGetValue(m.Groups[1].Value, out var v) && !string.IsNullOrWhiteSpace(v) ? v.Trim() : "(none)");
        var format = AnswerFormat(key);
        return format is null ? filled : $"{filled.TrimEnd()}\n\n{AnswerIntro}\n{format.Trim()}";
    }

    // ---- The lists ----

    /// <summary>{{DocTypeList}} (router): one line per active type, "- FuelSlip: when to use it". Fields are never sent here.</summary>
    public static string DocTypeListText(IEnumerable<DocumentType> types)
    {
        var sb = new StringBuilder();
        foreach (var t in types)
        {
            var def = DocTypeDefinitions.Parse(t.Definition, out _);
            if (def is null)
                continue;
            sb.Append("- ").Append(def.Key).Append(": ").AppendLine(def.UseWhen ?? def.Name);
        }
        return sb.ToString().TrimEnd();
    }

    /// <summary>{{DocType}} (extractor): the one type the router found, with fields, lines, categories and its own rules.</summary>
    public static string DocTypeText(DocumentType type)
    {
        var def = DocTypeDefinitions.Parse(type.Definition, out _);
        return def is null ? "" : DocTypeText(def);
    }

    public static string DocTypeText(DocTypeDefinition def)
    {
        var sb = new StringBuilder();
        sb.Append("DOCUMENT TYPE: ").Append(def.Key).Append(" (").Append(def.Name).AppendLine(")");
        sb.AppendLine("Fields (extract if printed, leave out if not; \"needed\" = look for it first):");
        foreach (var f in def.Fields)
        {
            sb.Append("  ").Append(f.Name);
            if (f.Hint is not null)
                sb.Append(": ").Append(f.Hint);
            if (f.Required)
                sb.Append(" (needed)");
            sb.AppendLine();
        }
        if (def.Categories.Count > 0)
            sb.Append("Category, one of: ").AppendLine(string.Join(", ", def.Categories));
        if (def.UseLines)
        {
            sb.Append("Lines: one line per product or item");
            if (def.LineCategories.Count > 0)
                sb.Append("; line category one of: ").Append(string.Join(", ", def.LineCategories));
            if (def.LinesNote is not null)
                sb.Append(". ").Append(def.LinesNote);
            sb.AppendLine();
        }
        else
        {
            sb.AppendLine("Lines: none");
        }
        if (def.EventHint is not null)
            sb.Append("Usual event for this document: ").Append(def.EventHint).AppendLine(" (a hint only; the photo wins if it shows otherwise).");
        if (def.Date is not null)
            sb.Append("eventTime comes from the field ").Append(def.Date).AppendLine(".");
        if (def.Place is not null)
            sb.Append("eventPlace comes from the field ").Append(def.Place).AppendLine(".");
        if (def.Rules is not null)
        {
            sb.AppendLine("Rules for this document type:");
            sb.AppendLine(def.Rules);
        }
        return sb.ToString().TrimEnd();
    }

    /// <summary>{{EventTypes}}: code, name when different, Span/Moment and description.</summary>
    public static string EventTypesText(IEnumerable<EventType> types)
    {
        var sb = new StringBuilder();
        foreach (var t in types)
        {
            sb.Append("- ").Append(t.Code).Append(" (");
            if (!string.Equals(t.Code, t.Name, StringComparison.Ordinal))
                sb.Append(t.Name).Append(", ");
            sb.Append(t.IsMoment ? "Moment" : "Span").Append(')');
            if (!string.IsNullOrWhiteSpace(t.Description))
                sb.Append(": ").Append(t.Description.Trim());
            sb.AppendLine();
        }
        return sb.ToString().TrimEnd();
    }

    /// <summary>
    /// The checks that fit one photo. A check for a document type fits only that type. A check for an event type fits
    /// when its code is in eventCodes (null = every event type, used for readings and scenes). A check for neither fits
    /// every photo.
    /// </summary>
    public static List<CompanyCheck> ChecksFor(IEnumerable<CompanyCheck> all, string? docTypeKey, IReadOnlyCollection<string>? eventCodes) =>
        all.Where(c =>
            c.DocumentType is not null ? docTypeKey is not null && c.DocumentType.Key == docTypeKey
            : c.EventType is not null ? eventCodes is null || eventCodes.Contains(c.EventType.Code)
            : true).ToList();

    /// <summary>{{Checks}}: "- 14 | Fuel Slip | Is an open diesel tank visible?". The AI answers by the id.</summary>
    public static string ChecksText(IEnumerable<CompanyCheck> checks)
    {
        var sb = new StringBuilder();
        foreach (var c in checks)
        {
            var target = c.DocumentType is not null ? $"document {c.DocumentType.Key}"
                : c.EventType is not null ? $"event {c.EventType.Code}" : "any";
            sb.Append("- ").Append(c.Id).Append(" | applies to ").Append(target).Append(" | ").AppendLine(c.Question);
        }
        var text = sb.ToString().TrimEnd();
        return text.Length == 0 ? "(no checks)" : text;
    }

    // ---- Loading from the database ----

    /// <summary>Active document types, in list order.</summary>
    public static Task<List<DocumentType>> ActiveDocTypesAsync(AppDbContext db) =>
        db.DocumentTypes.AsNoTracking().Where(t => t.IsActive)
            .OrderBy(t => t.SortOrder).ThenBy(t => t.Name).ToListAsync();

    /// <summary>Active event types in an active group that a company may use (all companies when companyId is empty).</summary>
    public static async Task<List<EventType>> EventTypesForAsync(AppDbContext db, int? companyId)
    {
        var limited = await db.EventTypeCompanies.AsNoTracking().ToListAsync();
        var byType = limited.GroupBy(l => l.EventTypeId).ToDictionary(g => g.Key, g => g.Select(l => l.CompanyId).ToHashSet());
        var types = await db.EventTypes.AsNoTracking().Include(t => t.Group)
            .Where(t => t.IsActive && t.Group!.IsActive)
            .OrderBy(t => t.Group!.SortOrder).ThenBy(t => t.SortOrder).ToListAsync();
        return types.Where(t => t.IsLocked || !byType.TryGetValue(t.Id, out var set) ||
                                (companyId is int id && set.Contains(id))).ToList();
    }

    /// <summary>A company's active photo questions (part 9a: not the event checks) whose document type or event type is still active.</summary>
    public static Task<List<CompanyCheck>> ActiveChecksAsync(AppDbContext db, int companyId) =>
        db.CompanyChecks.AsNoTracking().Include(c => c.DocumentType).Include(c => c.EventType)
            .Where(c => c.CompanyId == companyId && c.IsActive && c.Kind == CheckKind.PhotoQuestion &&
                        (c.DocumentType == null || c.DocumentType.IsActive) &&
                        (c.EventType == null || c.EventType.IsActive))
            .OrderBy(c => c.Id).ToListAsync();

    /// <summary>The active version of a prompt, or null.</summary>
    public static Task<AiPrompt?> ActiveAsync(AppDbContext db, string key) =>
        db.AiPrompts.AsNoTracking().FirstOrDefaultAsync(p => p.Key == key && p.IsActive);
}
