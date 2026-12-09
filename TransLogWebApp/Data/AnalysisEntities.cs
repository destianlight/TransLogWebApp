using System.ComponentModel.DataAnnotations;

namespace TransLogWebApp.Data;

/// <summary>What a job does to a media item. Stored as a number; only add new values at the end (video frames, sound later).</summary>
public enum MediaJobType
{
    /// <summary>Part 7a3: the AI looks at the item (classifier, then one extractor).</summary>
    Analyse = 0,
}

/// <summary>Where a job is. Stored as a number; never reorder.</summary>
public enum MediaJobState
{
    Waiting = 0,

    Running = 1,

    Done = 2,

    /// <summary>Given up (its own fault, or too many tries). "Run again" puts it back to Waiting.</summary>
    Failed = 3,

    /// <summary>Not worth doing (for example the file is gone).</summary>
    Skipped = 4,
}

/// <summary>
/// Part 7a3: work still to do on one media item. One row per item and job type (unique); "Run again" re-uses the row.
/// CompanyId and CapturedAt are copies from the media row, so the queue can be sorted and filtered without a join.
/// </summary>
public class MediaJob
{
    public const int MaxError = 1000;

    public long Id { get; set; }

    public long MediaId { get; set; }

    public Media? Media { get; set; }

    public MediaJobType JobType { get; set; }

    public MediaJobState State { get; set; }

    public int CompanyId { get; set; }

    /// <summary>UTC, copied from the media: the queue works oldest capture first.</summary>
    public DateTime CapturedAt { get; set; }

    /// <summary>Tries that failed for the item's own reasons (a provider failure does not count).</summary>
    public int Tries { get; set; }

    /// <summary>UTC. Empty = as soon as possible.</summary>
    public DateTime? NextTryAt { get; set; }

    [MaxLength(MaxError)]
    public string? LastError { get; set; }

    /// <summary>
    /// Part 10b: "Read again" from the office with a document type forced: the router is skipped and the photo is read
    /// as this type (a DocumentType key). Cleared when the job is done.
    /// </summary>
    [MaxLength(DocumentType.MaxKey)]
    public string? ForceDocType { get; set; }

    /// <summary>UTC.</summary>
    public DateTime CreatedAt { get; set; }

    /// <summary>UTC, when the last try started.</summary>
    public DateTime? StartedAt { get; set; }

    /// <summary>UTC, when it was done or given up.</summary>
    public DateTime? FinishedAt { get; set; }
}

/// <summary>
/// Part 7a3: one AI analysis of one media item (stage 1). Every run is kept; the newest is the current one (IsCurrent).
/// ResultJson is the whole answer, so documents, readings and check answers can be rebuilt from it without a new AI
/// call. Costs are TransLog only (system admin pages), never shown to a company.
/// </summary>
public class MediaAnalysis
{
    public long Id { get; set; }

    public long MediaId { get; set; }

    public Media? Media { get; set; }

    public int CompanyId { get; set; }

    /// <summary>The newest analysis of the item. Exactly one per item.</summary>
    public bool IsCurrent { get; set; }

    /// <summary>document, reading or scene (what the extractor was).</summary>
    [MaxLength(20)]
    public string Kind { get; set; } = "";

    /// <summary>The document type key the router found ("FuelSlip"), for a document.</summary>
    [MaxLength(DocumentType.MaxKey)]
    public string? DocType { get; set; }

    /// <summary>The router's own confidence, 0 to 1.</summary>
    public double? RouterConfidence { get; set; }

    /// <summary>The extractor's overall confidence, 0 to 1.</summary>
    public double? Confidence { get; set; }

    [MaxLength(500)]
    public string? Summary { get; set; }

    /// <summary>scene.description.</summary>
    [MaxLength(2000)]
    public string? Description { get; set; }

    /// <summary>The event hint with the highest confidence (an event type code).</summary>
    [MaxLength(30)]
    public string? TopEventHint { get; set; }

    /// <summary>"documentType" when the top hint came from the document type, not from the AI.</summary>
    [MaxLength(30)]
    public string? TopEventHintSource { get; set; }

    /// <summary>When it happened, as the AI or the document gave it: South African time, no zone.</summary>
    public DateTime? EventTime { get; set; }

    [MaxLength(300)]
    public string? EventPlace { get; set; }

    /// <summary>Something for the office to look at (a flag, a missing needed field, a failed check, a possible duplicate).</summary>
    public bool NeedsReview { get; set; }

    /// <summary>Why, one reason per line.</summary>
    [MaxLength(2000)]
    public string? ReviewReasons { get; set; }

    /// <summary>The whole answer, with "kind" and "router" added by the code.</summary>
    public string ResultJson { get; set; } = "";

    public int? AiProviderId { get; set; }

    [MaxLength(100)]
    public string? Model { get; set; }

    /// <summary>Versions of the prompts used, "media.classify v2, media.extract.document v3".</summary>
    [MaxLength(200)]
    public string? Prompts { get; set; }

    /// <summary>AI calls made for this run (router, extractor and any retry of a bad answer).</summary>
    public int Calls { get; set; }

    public int InputTokens { get; set; }

    public int CachedTokens { get; set; }

    public int OutputTokens { get; set; }

    /// <summary>Sum of the calls' costs. Empty when no call had a price.</summary>
    public decimal? CostUsd { get; set; }

    public decimal? CostZar { get; set; }

    /// <summary>Time spent in AI calls.</summary>
    public int DurationMs { get; set; }

    /// <summary>UTC.</summary>
    public DateTime CreatedAt { get; set; }
}

/// <summary>Where a document or reading stands with the office. Stored as a number; never reorder.</summary>
public enum ExtractedStatus
{
    Extracted = 0,

    Verified = 1,

    Rejected = 2,
}

/// <summary>
/// Part 7a3: one document read from a photo (header). Fields are saved in generic typed slots; the document type's
/// definition says which field is in which slot (DefinitionVersion = the definition used). Fields the definition does
/// not know go to ExtraJson. Belongs to one analysis: a new analysis of the photo replaces its documents.
/// </summary>
public class Document
{
    public long Id { get; set; }

    public long MediaAnalysisId { get; set; }

    public MediaAnalysis? MediaAnalysis { get; set; }

    /// <summary>Copy of the analysis' media (no database link: the analysis already has one).</summary>
    public long MediaId { get; set; }

    public int CompanyId { get; set; }

    /// <summary>0, 1, 2 … within one photo (one for now).</summary>
    public int DocIndex { get; set; }

    [MaxLength(DocumentType.MaxKey)]
    public string DocType { get; set; } = "";

    public int? DocumentTypeId { get; set; }

    public int DefinitionVersion { get; set; }

    public int? VehicleId { get; set; }

    public int DriverId { get; set; }

    /// <summary>The document's own date (its date field), South African time as printed.</summary>
    public DateTime? DocDate { get; set; }

    public ExtractedStatus Status { get; set; }

    public bool NeedsReview { get; set; }

    [MaxLength(1000)]
    public string? ReviewReasons { get; set; }

    public double? Confidence { get; set; }

    public decimal? Money1 { get; set; }
    public decimal? Money2 { get; set; }
    public decimal? Money3 { get; set; }
    public decimal? Money4 { get; set; }
    public decimal? Money5 { get; set; }
    public decimal? Money6 { get; set; }

    public decimal? Num1 { get; set; }
    public decimal? Num2 { get; set; }
    public decimal? Num3 { get; set; }
    public decimal? Num4 { get; set; }
    public decimal? Num5 { get; set; }
    public decimal? Num6 { get; set; }
    public decimal? Num7 { get; set; }
    public decimal? Num8 { get; set; }

    [MaxLength(200)] public string? Text1 { get; set; }
    [MaxLength(200)] public string? Text2 { get; set; }
    [MaxLength(200)] public string? Text3 { get; set; }
    [MaxLength(200)] public string? Text4 { get; set; }
    [MaxLength(200)] public string? Text5 { get; set; }
    [MaxLength(200)] public string? Text6 { get; set; }
    [MaxLength(200)] public string? Text7 { get; set; }
    [MaxLength(200)] public string? Text8 { get; set; }
    [MaxLength(200)] public string? Text9 { get; set; }
    [MaxLength(200)] public string? Text10 { get; set; }
    [MaxLength(200)] public string? Text11 { get; set; }
    [MaxLength(200)] public string? Text12 { get; set; }

    [MaxLength(1000)] public string? Note1 { get; set; }
    [MaxLength(1000)] public string? Note2 { get; set; }
    [MaxLength(1000)] public string? Note3 { get; set; }

    /// <summary>South African time as printed.</summary>
    public DateTime? Date1 { get; set; }
    public DateTime? Date2 { get; set; }
    public DateTime? Date3 { get; set; }
    public DateTime? Date4 { get; set; }

    public bool? Bool1 { get; set; }
    public bool? Bool2 { get; set; }
    public bool? Bool3 { get; set; }
    public bool? Bool4 { get; set; }

    /// <summary>Fields the definition does not know, the document's "extra" and its flags, as json.</summary>
    public string? ExtraJson { get; set; }

    /// <summary>UTC.</summary>
    public DateTime CreatedAt { get; set; }

    /// <summary>Part 10b: UTC, the last change of any kind (AI read, edit, verify …). The edit page uses it to see that someone else saved in between.</summary>
    public DateTime? UpdatedAt { get; set; }

    /// <summary>Part 10b: UTC, the last time the office changed fields or lines by hand (a re-read by the AI clears it).</summary>
    public DateTime? EditedAt { get; set; }

    public int? EditedByUserId { get; set; }

    /// <summary>Part 10b: UTC, when it was verified (empty when it is not verified).</summary>
    public DateTime? VerifiedAt { get; set; }

    public int? VerifiedByUserId { get; set; }

    /// <summary>Part 10b: why the office rejected it.</summary>
    [MaxLength(MaxReason)]
    public string? RejectReason { get; set; }

    public const int MaxReason = 500;

    /// <summary>Part 10b: the stamp the edit page sends back: someone else saved in between when it no longer matches.</summary>
    public long Stamp => (UpdatedAt ?? CreatedAt).Ticks;

    public List<DocumentLine> Lines { get; set; } = [];

    /// <summary>Part 10a: the photos of this document (the cover first, then retakes and pages).</summary>
    public List<DocumentMedia> Photos { get; set; } = [];
}

/// <summary>Part 10a: what a photo is to its document. Stored as a number; only add new values at the end.</summary>
public enum DocumentMediaRole
{
    /// <summary>The photo the document was first read from (= Document.MediaId).</summary>
    Cover = 0,

    /// <summary>Another photo of the same document (a better shot for the AI).</summary>
    Retake = 1,

    /// <summary>Another page of the same document.</summary>
    Page = 2,
}

/// <summary>Part 10a: who linked a photo to a document. Stored as a number; only add new values at the end.</summary>
public enum DocumentMediaBy
{
    Ai = 0,

    Office = 1,

    Driver = 2,
}

/// <summary>
/// Part 10a: a photo of a document. A document can have several photos (retakes, pages); the AI reads them together.
/// The cover row is the document's own photo (Document.MediaId). A photo is in a document at most once.
/// </summary>
public class DocumentMedia
{
    public long Id { get; set; }

    public long DocumentId { get; set; }

    public Document? Document { get; set; }

    public long MediaId { get; set; }

    public Media? Media { get; set; }

    /// <summary>0 for the cover, then 1, 2 … in the order the photos were added.</summary>
    public int Seq { get; set; }

    public DocumentMediaRole Role { get; set; }

    public DocumentMediaBy AddedBy { get; set; }

    /// <summary>The office user who linked it (empty for the AI).</summary>
    public int? AddedByUserId { get; set; }

    /// <summary>UTC.</summary>
    public DateTime AddedAt { get; set; }
}

/// <summary>Part 7a3: one product or item on a document. Fixed columns; anything else readable goes in Note or ExtraJson.</summary>
public class DocumentLine
{
    public long Id { get; set; }

    public long DocumentId { get; set; }

    public Document? Document { get; set; }

    /// <summary>1, 2, 3 …</summary>
    public int LineNo { get; set; }

    [MaxLength(300)]
    public string? Description { get; set; }

    [MaxLength(60)]
    public string? Code { get; set; }

    public decimal? Qty { get; set; }

    [MaxLength(20)]
    public string? Unit { get; set; }

    public decimal? UnitPrice { get; set; }

    public decimal? Discount { get; set; }

    public decimal? Vat { get; set; }

    public decimal? LineTotal { get; set; }

    [MaxLength(60)]
    public string? Category { get; set; }

    [MaxLength(1000)]
    public string? Note { get; set; }

    public string? ExtraJson { get; set; }
}

/// <summary>Part 7a3: one reading from a gauge or display (odometer, trip, engine hours, hubometer, fuel gauge). One per row.</summary>
public class Reading
{
    public long Id { get; set; }

    public long MediaAnalysisId { get; set; }

    public MediaAnalysis? MediaAnalysis { get; set; }

    public long MediaId { get; set; }

    public int CompanyId { get; set; }

    /// <summary>0, 1, 2 … when one photo shows several.</summary>
    public int Seq { get; set; }

    public int? VehicleId { get; set; }

    public int DriverId { get; set; }

    /// <summary>UTC, copied from the media's capture time (for reports).</summary>
    public DateTime ReadAt { get; set; }

    /// <summary>odometer, trip, engineHours, hubometer, fuelGauge … (new kinds need no table change).</summary>
    [MaxLength(30)]
    public string ReadingType { get; set; } = "";

    public decimal? Value { get; set; }

    [MaxLength(10)]
    public string? Unit { get; set; }

    /// <summary>As on the display, "123 456.7".</summary>
    [MaxLength(60)]
    public string? RawText { get; set; }

    public double? Confidence { get; set; }

    [MaxLength(500)]
    public string? Note { get; set; }

    public ExtractedStatus Status { get; set; }
}

/// <summary>The AI's answer to a yes/no check. Stored as a number; never reorder.</summary>
public enum CheckResult
{
    Yes = 0,

    No = 1,

    Unclear = 2,
}

/// <summary>
/// Part 7a3: the AI's answer to one company check on one photo. The question is copied, so a later change of the
/// check's wording never changes an old answer.
/// </summary>
public class CheckAnswer
{
    public long Id { get; set; }

    public long MediaAnalysisId { get; set; }

    public MediaAnalysis? MediaAnalysis { get; set; }

    public long MediaId { get; set; }

    public int CompanyId { get; set; }

    public int CompanyCheckId { get; set; }

    public CompanyCheck? CompanyCheck { get; set; }

    [MaxLength(CompanyCheck.MaxQuestion)]
    public string Question { get; set; } = "";

    public CheckResult Answer { get; set; }
}

/// <summary>Part 10b: what happened to a document. Stored as a number; only add new values at the end.</summary>
public enum DocumentLogAction
{
    /// <summary>The office changed fields, lines, vehicle or driver.</summary>
    Edited = 0,

    Verified = 1,

    Reopened = 2,

    Rejected = 3,

    /// <summary>A rejected document was put back.</summary>
    Restored = 4,

    /// <summary>The office asked the AI to read it again (maybe as another type).</summary>
    ReadAgainAsked = 5,

    /// <summary>The AI read it again: the old values it replaced are in Changes.</summary>
    ReadByAi = 6,

    /// <summary>Part 10c: the document and its photos were deleted for good.</summary>
    Deleted = 7,
}

/// <summary>
/// Part 10b: the history of a document: who did what, when, and every field that changed (old and new value). No
/// database link to the document, so the history stays when a document is removed. Office pages only.
/// </summary>
public class DocumentLog
{
    public const int MaxNote = 1000;

    public long Id { get; set; }

    public long DocumentId { get; set; }

    public int CompanyId { get; set; }

    /// <summary>Empty for the AI.</summary>
    public int? UserId { get; set; }

    [MaxLength(150)]
    public string? UserName { get; set; }

    public DocumentLogAction Action { get; set; }

    [MaxLength(MaxNote)]
    public string? Note { get; set; }

    /// <summary>json list of { "f": field, "o": old value, "n": new value } (values as shown on the page).</summary>
    public string? Changes { get; set; }

    /// <summary>UTC.</summary>
    public DateTime CreatedAt { get; set; }
}
