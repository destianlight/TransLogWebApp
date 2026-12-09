using System.ComponentModel.DataAnnotations;

namespace TransLogWebApp.Data;

/// <summary>
/// Part 7a2: one version of an AI prompt. Prompts are plain text written (often with another AI) and pasted in by a
/// system admin. Saving makes a NEW version; old versions are kept. One version per Key is active (the one the AI
/// uses); going back = make an older version active. The answer format (json shape) is NOT part of the text: the code
/// adds it after the text, so a pasted prompt can never break the reader of the answer.
/// </summary>
public class AiPrompt
{
    public const int MaxKey = 60;
    public const int MaxNote = 300;

    public int Id { get; set; }

    /// <summary>What the prompt is for: "media.photo", "note.text". Lower case letters, digits and dots.</summary>
    [MaxLength(MaxKey)]
    public string Key { get; set; } = "";

    /// <summary>1, 2, 3 ... per Key.</summary>
    public int Version { get; set; }

    /// <summary>The prompt itself, with {{Placeholders}} the code fills in.</summary>
    public string Text { get; set; } = "";

    /// <summary>Switch on the provider's thinking mode for calls with this prompt (off for photos and text notes).</summary>
    public bool Think { get; set; }

    /// <summary>The version the AI uses. Exactly one per Key.</summary>
    public bool IsActive { get; set; }

    /// <summary>What changed in this version (optional).</summary>
    [MaxLength(MaxNote)]
    public string? Note { get; set; }

    /// <summary>UTC.</summary>
    public DateTime CreatedAt { get; set; }

    /// <summary>Empty for the starting versions added by TransLog.</summary>
    public int? CreatedById { get; set; }
}

/// <summary>
/// Part 7a2: a document type (Fuel Slip, Delivery Note / POD, ...). One global list kept by TransLog (system admin).
/// The whole type is described by ONE plain-text json Definition (fields with their slots and hints, lines,
/// categories, checks, duplicate rule); Key, Name, Group and DefaultEventHint are copied from it on save so the code
/// and the lists can use them. The Key never changes. Never deleted, only switched off.
/// </summary>
public class DocumentType
{
    public const int MaxKey = 40;
    public const int MaxName = 60;
    public const int MaxGroup = 60;

    public int Id { get; set; }

    /// <summary>"FuelSlip". Letters and digits only. Never changes.</summary>
    [MaxLength(MaxKey)]
    public string Key { get; set; } = "";

    [MaxLength(MaxName)]
    public string Name { get; set; } = "";

    /// <summary>A label only (Expenses, Cargo &amp; Logistics, General).</summary>
    [MaxLength(MaxGroup)]
    public string? Group { get; set; }

    /// <summary>An event type Code ("Refuel"), only a hint for the AI. Empty = no hint.</summary>
    [MaxLength(30)]
    public string? DefaultEventHint { get; set; }

    /// <summary>The json definition, as typed or pasted.</summary>
    public string Definition { get; set; } = "";

    /// <summary>1, 2, 3 ... goes up on every save; older definitions are in DocumentTypeHistory.</summary>
    public int Version { get; set; } = 1;

    public bool IsActive { get; set; } = true;

    /// <summary>Lowest first.</summary>
    public int SortOrder { get; set; }

    /// <summary>UTC.</summary>
    public DateTime UpdatedAt { get; set; }

    public int? UpdatedById { get; set; }
}

/// <summary>Part 7a2: an older definition of a document type, kept when a new one is saved. Never changed.</summary>
public class DocumentTypeHistory
{
    public int Id { get; set; }

    public int DocumentTypeId { get; set; }

    public int Version { get; set; }

    public string Definition { get; set; } = "";

    /// <summary>UTC, when this version was saved (it was the current one until the next save).</summary>
    public DateTime SavedAt { get; set; }

    public int? SavedById { get; set; }
}

/// <summary>Part 9a: what a company check asks for. Stored as a number; only add new values at the end.</summary>
public enum CheckKind
{
    /// <summary>A yes/no question the AI answers on each photo (part 7a2). For a document type or an event type.</summary>
    PhotoQuestion = 0,

    /// <summary>The event must hold a document of <see cref="CompanyCheck.NeedDocumentTypeId"/>. Event types only.</summary>
    HasDocument = 1,

    /// <summary>The event must hold a reading of <see cref="CompanyCheck.NeedReadingType"/> (odometer …). Event types only.</summary>
    HasReading = 2,

    /// <summary>The event must have a photo or a video (<see cref="CompanyCheck.NeedMediaKind"/>). Event types only.</summary>
    HasMedia = 3,
}

/// <summary>
/// Part 7a2: a company's yes/no photo check, asked to the AI on every photo, e.g. "Is an open diesel tank or filler
/// neck visible?" for Fuel Slip. Linked to ONE document type OR ONE event type. Managed by the company (Owner, Admin,
/// Manager) and by TransLog (system admin). Never deleted, only switched off, so answers already given keep their
/// question.
/// </summary>
public class CompanyCheck
{
    public const int MaxQuestion = 200;

    /// <summary>Active photo questions per company; all of them go into every photo call, so the list is kept short.</summary>
    public const int MaxActive = 40;

    /// <summary>Part 9a: active event checks (document, reading, photo or video) per company. Code works these out, not the AI.</summary>
    public const int MaxActiveEvent = 100;

    /// <summary>Part 9a: reading types an event check can ask for (as the AI writes them in the Reading table).</summary>
    public static readonly string[] ReadingTypes = ["odometer", "trip", "enginehours", "hubometer", "fuelgauge"];

    /// <summary>Part 9a: what the check asks for. Photo questions go to the AI; the other kinds are worked out from the event.</summary>
    public CheckKind Kind { get; set; }

    public int Id { get; set; }

    public int CompanyId { get; set; }

    public Company? Company { get; set; }

    /// <summary>A question the AI can answer yes or no from a photo. Part 9a: for the other kinds, the label shown on the event.</summary>
    [MaxLength(MaxQuestion)]
    public string Question { get; set; } = "";

    /// <summary>Part 9a, HasDocument: the document type the event must hold.</summary>
    public int? NeedDocumentTypeId { get; set; }

    public DocumentType? NeedDocumentType { get; set; }

    /// <summary>Part 9a, HasReading: one of <see cref="ReadingTypes"/>.</summary>
    [MaxLength(30)]
    public string? NeedReadingType { get; set; }

    /// <summary>Part 9a, HasMedia: Photo or Video.</summary>
    public MediaKind? NeedMediaKind { get; set; }

    /// <summary>Set when the check is for a document type (the other one is empty).</summary>
    public int? DocumentTypeId { get; set; }

    public DocumentType? DocumentType { get; set; }

    /// <summary>Set when the check is for an event type (the other one is empty).</summary>
    public int? EventTypeId { get; set; }

    public EventType? EventType { get; set; }

    public bool IsActive { get; set; } = true;

    /// <summary>UTC.</summary>
    public DateTime CreatedAt { get; set; }

    public int? CreatedById { get; set; }

    /// <summary>UTC.</summary>
    public DateTime UpdatedAt { get; set; }

    public int? UpdatedById { get; set; }
}
