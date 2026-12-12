using System.Globalization;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.EntityFrameworkCore;
using TransLogWebApp.Ai;
using TransLogWebApp.Capture;
using TransLogWebApp.Data;
using TransLogWebApp.Security;
using TransLogWebApp.Timeline;

namespace TransLogWebApp.Documents;

/// <summary>Part 10b: one line of the edit form. Numbers come as typed ("1 234,50" is fine). Remove = take the line out.</summary>
public sealed class DocLineInput
{
    public long? Id { get; set; }
    public string? Description { get; set; }
    public string? Code { get; set; }
    public string? Qty { get; set; }
    public string? Unit { get; set; }
    public string? UnitPrice { get; set; }
    public string? Discount { get; set; }
    public string? Vat { get; set; }
    public string? LineTotal { get; set; }
    public string? Category { get; set; }
    public string? Note { get; set; }
    public bool Remove { get; set; }
}

/// <summary>Part 10b: the edit form of a document: its fields by name (as typed), lines, vehicle and driver.</summary>
public sealed class DocEditInput
{
    /// <summary>The document's stamp when the page was opened (someone else saved in between when it differs).</summary>
    public long Stamp { get; set; }

    public Dictionary<string, string?> Fields { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public List<DocLineInput> Lines { get; set; } = [];

    /// <summary>Empty = no vehicle.</summary>
    public int? VehicleId { get; set; }

    public int DriverId { get; set; }

    /// <summary>The form filled with the document as it is now.</summary>
    public static DocEditInput From(Document d, DocTypeDefinition? def)
    {
        var input = new DocEditInput { Stamp = d.Stamp, VehicleId = d.VehicleId, DriverId = d.DriverId };
        foreach (var f in def?.Fields ?? new List<DocField>())
            input.Fields[f.Name] = FormValue(DocumentSlots.Get(d, f.Slot), f.Slot);
        foreach (var l in d.Lines.OrderBy(l => l.LineNo))
        {
            input.Lines.Add(new DocLineInput
            {
                Id = l.Id,
                Description = l.Description,
                Code = l.Code,
                Qty = l.Qty?.ToString("0.###", CultureInfo.InvariantCulture),
                Unit = l.Unit,
                UnitPrice = l.UnitPrice?.ToString("0.00##", CultureInfo.InvariantCulture),
                Discount = l.Discount?.ToString("0.00", CultureInfo.InvariantCulture),
                Vat = l.Vat?.ToString("0.00", CultureInfo.InvariantCulture),
                LineTotal = l.LineTotal?.ToString("0.00", CultureInfo.InvariantCulture),
                Category = l.Category,
                Note = l.Note,
            });
        }
        return input;
    }

    /// <summary>A slot's value as the form shows it (a date as yyyy-MM-ddTHH:mm for the date-and-time box).</summary>
    public static string? FormValue(object? value, string slot) => value switch
    {
        null => null,
        decimal n => n.ToString(slot.StartsWith("Money", StringComparison.Ordinal) ? "0.00" : "0.###", CultureInfo.InvariantCulture),
        DateTime t => t.ToString("yyyy-MM-ddTHH:mm", CultureInfo.InvariantCulture),
        bool b => b ? "yes" : "no",
        _ => value.ToString(),
    };
}

/// <summary>Part 10b: how an editor action went. Stamp = the document's new stamp (for "Save &amp; verify").</summary>
public sealed record DocEditResult(string? Error, string? Message = null, long Stamp = 0)
{
    public bool Ok => Error is null;
}

/// <summary>Part 10b: one row of a document's history, for the page.</summary>
public sealed record DocLogView(DateTime At, string Who, DocumentLogAction Action, string? Note, List<DocChange> Changes);

/// <summary>
/// Part 10b: the office's changes to a document: edit (fields, lines, vehicle, driver), Verify, Reopen, Reject,
/// Restore and "Read again" (the AI, maybe with another type). Everything is written to the document's history.
/// A verified document is locked until Reopen; a rejected one until Restore. While the AI is still to read a document
/// again it cannot be changed. When the date or place, or the vehicle, changes, the timeline places its photos again.
/// </summary>
public class DocumentEditor(AppDbContext db, TimelineBuilder builder, TimelineState timeline, AiQueueState aiQueue,
    MediaStorage storage, ILogger<DocumentEditor> log)
{
    public const string ChangedMessage = "Someone else changed this document after you opened it. It has been reloaded: check it and try again.";

    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    /// <summary>Names in the history for the document's own vehicle and driver (a type may have fields called Vehicle or Driver).</summary>
    private const string VehicleKey = "Vehicle (TransLog)";
    private const string DriverKey = "Driver (TransLog)";

    /// <summary>Owner, Admin, Manager and Capturer may edit, verify, reject and read again.</summary>
    public static bool CanEdit(System.Security.Claims.ClaimsPrincipal u) =>
        u.IsInRole(Roles.Owner) || u.IsInRole(Roles.Admin) || u.IsInRole(Roles.Manager) || u.IsInRole(Roles.Capturer);

    /// <summary>Only Owner, Admin and Manager may reopen a verified document (like Unlock on the timeline).</summary>
    public static bool CanReopen(System.Security.Claims.ClaimsPrincipal u) =>
        u.IsInRole(Roles.Owner) || u.IsInRole(Roles.Admin) || u.IsInRole(Roles.Manager);

    // ---- What the page needs ----

    /// <summary>The type the AI is still to read the document as, "" when it reads it with no type forced, null when nothing waits.</summary>
    public async Task<string?> PendingReadAsync(Document d, CancellationToken ct = default)
    {
        var job = await db.MediaJobs.AsNoTracking()
            .Where(j => j.MediaId == d.MediaId && j.JobType == MediaJobType.Analyse &&
                        (j.State == MediaJobState.Waiting || j.State == MediaJobState.Running))
            .Select(j => new { j.ForceDocType })
            .FirstOrDefaultAsync(ct);
        if (job is null)
            return null;
        if (job.ForceDocType is null)
            return "";
        return await db.DocumentTypes.AsNoTracking().Where(t => t.Key == job.ForceDocType).Select(t => t.Name).FirstOrDefaultAsync(ct)
               ?? job.ForceDocType;
    }

    public async Task<List<DocLogView>> HistoryAsync(int companyId, long documentId, CancellationToken ct = default)
    {
        var rows = await db.DocumentLogs.AsNoTracking()
            .Where(l => l.DocumentId == documentId && l.CompanyId == companyId)
            .OrderByDescending(l => l.Id)
            .Take(200)
            .ToListAsync(ct);
        return rows.Select(l => new DocLogView(l.CreatedAt, l.UserId is null ? "AI" : l.UserName ?? "?", l.Action, l.Note,
            DocumentChanges.FromJson(l.Changes))).ToList();
    }

    /// <summary>Document types the office can choose for "Read again" (active ones, plus the document's own).</summary>
    public async Task<List<SelectListItem>> TypeChoicesAsync(int? currentTypeId, CancellationToken ct = default) =>
        await db.DocumentTypes.AsNoTracking()
            .Where(t => t.IsActive || t.Id == currentTypeId)
            .OrderBy(t => t.SortOrder).ThenBy(t => t.Name)
            .Select(t => new SelectListItem(t.Name, t.Id.ToString(), t.Id == currentTypeId))
            .ToListAsync(ct);

    /// <summary>
    /// Part 11b: a document with no vehicle (an office upload, a photo sent with no truck linked) whose registration
    /// (a RegOn... field read from the document) matches one of the company's active vehicles: that vehicle. Spaces,
    /// dashes and capitals do not matter.
    /// </summary>
    public async Task<(int Id, string Registration)?> SuggestVehicleAsync(Document d, DocTypeDefinition? def, int companyId, CancellationToken ct = default)
    {
        if (d.VehicleId is not null || def is null)
            return null;
        var regs = def.Fields
            .Where(f => f.Name.StartsWith("RegOn", StringComparison.OrdinalIgnoreCase) && f.Slot.StartsWith("Text", StringComparison.Ordinal))
            .Select(f => Compact(DocumentSlots.Get(d, f.Slot) as string))
            .Where(r => r.Length >= 4)
            .ToList();
        if (regs.Count == 0)
            return null;
        var vehicles = await db.Vehicles.AsNoTracking()
            .Where(v => v.CompanyId == companyId && v.IsActive)
            .Select(v => new { v.Id, v.RegistrationNo })
            .ToListAsync(ct);
        foreach (var reg in regs)
        {
            if (vehicles.FirstOrDefault(v => Compact(v.RegistrationNo) == reg) is { } match)
                return (match.Id, match.RegistrationNo);
        }
        return null;
    }

    private static string Compact(string? text) =>
        text is null ? "" : new string(text.Where(char.IsLetterOrDigit).ToArray()).ToUpperInvariant();

    /// <summary>The company's vehicles (active ones, plus the document's own).</summary>
    public async Task<List<SelectListItem>> VehicleChoicesAsync(int companyId, int? current, CancellationToken ct = default) =>
        await db.Vehicles.AsNoTracking()
            .Where(v => v.CompanyId == companyId && (v.IsActive || v.Id == current))
            .OrderBy(v => v.RegistrationNo)
            .Select(v => new SelectListItem(v.RegistrationNo, v.Id.ToString(), v.Id == current))
            .ToListAsync(ct);

    /// <summary>The company's drivers (active ones, plus the document's own).</summary>
    public async Task<List<SelectListItem>> DriverChoicesAsync(int companyId, int current, CancellationToken ct = default) =>
        await (from u in db.Users.AsNoTracking()
               join ur in db.UserRoles on u.Id equals ur.UserId
               join r in db.Roles on ur.RoleId equals r.Id
               where u.CompanyId == companyId && r.Name == Roles.Driver && (u.IsActive || u.Id == current)
               orderby u.FullName
               select new SelectListItem(u.FullName, u.Id.ToString(), u.Id == current))
            .ToListAsync(ct);

    /// <summary>A name for "verified by" / "edited by".</summary>
    public async Task<string?> UserNameAsync(int? userId, CancellationToken ct = default) =>
        userId is int id ? await db.Users.AsNoTracking().Where(u => u.Id == id).Select(u => u.FullName).FirstOrDefaultAsync(ct) : null;

    // ---- Edit ----

    public async Task<DocEditResult> SaveAsync(int companyId, long id, DocEditInput input, int userId, string userName, CancellationToken ct)
    {
        var (d, error) = await LoadAsync(companyId, id, input.Stamp, ct);
        if (d is null)
            return new(error);
        if (StatusProblem(d) is string problem)
            return new(problem);
        if (await PendingReadAsync(d, ct) is not null)
            return new("The AI is still to read this document again. Wait for it, then make your changes.");

        var type = d.DocumentTypeId is int typeId ? await db.DocumentTypes.AsNoTracking().FirstOrDefaultAsync(t => t.Id == typeId, ct) : null;
        var def = type is null ? null : DocTypeDefinitions.Parse(type.Definition, out _);
        var typeName = type?.Name ?? d.DocType;

        var before = DocumentChanges.Snapshot(d, typeName, def);
        before[VehicleKey] = await VehicleNameAsync(d.VehicleId, ct);
        before[DriverKey] = await UserNameAsync(d.DriverId, ct);
        var oldVehicle = d.VehicleId;
        var oldDate = d.DocDate;

        // Fields: every field of the type, as typed.
        var errors = new List<string>();
        var values = new Dictionary<string, object?>();
        foreach (var f in def?.Fields ?? new List<DocField>())
        {
            var text = input.Fields.GetValueOrDefault(f.Name)?.Trim();
            if (string.IsNullOrEmpty(text))
            {
                values[f.Slot] = null;
                continue;
            }
            if (Parse(f.Slot, text, out var value, out var why))
                values[f.Slot] = f == def!.CategoryField && value is string cat ? ExpenseCategoryList.Canonical(cat, def.Categories) : value;
            else
                errors.Add($"{f.Name}: {why}");
        }

        // Vehicle and driver: only the company's own.
        if (input.VehicleId is int vehicleId && vehicleId != d.VehicleId &&
            !await db.Vehicles.AnyAsync(v => v.Id == vehicleId && v.CompanyId == companyId, ct))
            errors.Add("That vehicle is not one of the company's.");
        if (input.DriverId != d.DriverId &&
            !(await DriverChoicesAsync(companyId, d.DriverId, ct)).Any(x => x.Value == input.DriverId.ToString(Inv)))
            errors.Add("That driver is not one of the company's drivers.");

        // Lines: empty ones are left out.
        var oldLines = d.Lines.ToDictionary(l => l.Id);
        var lines = new List<DocumentLine>();
        var no = 0;
        foreach (var li in input.Lines)
        {
            if (li.Remove)
                continue;
            var line = new DocumentLine { DocumentId = d.Id };
            var label = $"Line {no + 1}";
            line.Description = Short(li.Description, 300, label + " item", errors);
            line.Code = Short(li.Code, 60, label + " code", errors);
            line.Unit = Short(li.Unit, 20, label + " unit", errors);
            line.Category = ExpenseCategoryList.Canonical(Short(li.Category, 60, label + " category", errors), def?.LineCategories ?? new List<string>());
            line.Note = Short(li.Note, 1000, label + " note", errors);
            line.Qty = Number(li.Qty, 3, label + " qty", errors);
            line.UnitPrice = Number(li.UnitPrice, 4, label + " price", errors);
            line.Discount = Number(li.Discount, 2, label + " discount", errors);
            line.Vat = Number(li.Vat, 2, label + " VAT", errors);
            line.LineTotal = Number(li.LineTotal, 2, label + " total", errors);
            if (line.Description is null && line.Code is null && line.Qty is null && line.UnitPrice is null && line.LineTotal is null &&
                line.Category is null && line.Note is null)
                continue;
            if (li.Id is long lineId && oldLines.TryGetValue(lineId, out var old))
                line.ExtraJson = old.ExtraJson;
            line.LineNo = ++no;
            lines.Add(line);
        }

        if (errors.Count > 0)
            return new(string.Join(" ", errors.Take(8)) + (errors.Count > 8 ? $" (and {errors.Count - 8} more)" : ""));

        var photoIds = await PhotoIdsAsync(d, ct);
        var vehicleChanged = input.VehicleId != oldVehicle;
        if (vehicleChanged && await InLockedEventAsync(photoIds, ct))
            return new("A photo of this document is in an event the office locked on the timeline. Unlock that event first, then change the vehicle.");

        // Apply.
        foreach (var (slot, value) in values)
            typeof(Document).GetProperty(slot)!.SetValue(d, value);
        if (def?.Date is string dateField && def.Fields.FirstOrDefault(f => string.Equals(f.Name, dateField, StringComparison.OrdinalIgnoreCase)) is { } df)
            d.DocDate = DocumentSlots.Get(d, df.Slot) as DateTime?;
        d.VehicleId = input.VehicleId;
        d.DriverId = input.DriverId;
        db.DocumentLines.RemoveRange(d.Lines.ToList());
        d.Lines.Clear();
        foreach (var l in lines)
            d.Lines.Add(l);

        var after = DocumentChanges.Snapshot(d, typeName, def);
        after[VehicleKey] = await VehicleNameAsync(d.VehicleId, ct);
        after[DriverKey] = await UserNameAsync(d.DriverId, ct);
        var changes = DocumentChanges.Diff(before, after);
        if (changes.Count == 0)
        {
            db.ChangeTracker.Clear();
            return new(null, "Nothing changed.", d.Stamp);
        }

        await RecheckAsync(d, type, def, ct);
        var now = DateTime.UtcNow;
        d.EditedAt = now;
        d.EditedByUserId = userId;
        d.UpdatedAt = now;
        Log(d, userId, userName, DocumentLogAction.Edited, null, changes);

        // The photo's analysis carries the time and place the timeline uses: keep it in step with the document.
        var timeChanged = def is not null && changes.Any(c =>
            (def.Date is not null && string.Equals(c.F, def.Date, StringComparison.OrdinalIgnoreCase)) ||
            (def.Place is not null && string.Equals(c.F, def.Place, StringComparison.OrdinalIgnoreCase)));
        if (timeChanged)
        {
            var analysis = await db.MediaAnalyses.FirstOrDefaultAsync(a => a.MediaId == d.MediaId && a.IsCurrent, ct);
            if (analysis is not null)
            {
                if (d.DocDate is DateTime newDate)
                    analysis.EventTime = newDate;
                if (def!.Place is string placeField && def.Fields.FirstOrDefault(f => string.Equals(f.Name, placeField, StringComparison.OrdinalIgnoreCase)) is { } pf &&
                    DocumentSlots.Get(d, pf.Slot) is string place)
                    analysis.EventPlace = DocumentSlots.Cut(place, 300);
            }
        }
        await db.SaveChangesAsync(ct);
        var stamp = d.Stamp;

        var note = await TimelineAfterEditAsync(d, photoIds, oldVehicle, vehicleChanged, timeChanged, oldDate, ct);
        return new(null, "Saved." + (note is null ? "" : " " + note), stamp);
    }

    // ---- Status ----

    public async Task<DocEditResult> VerifyAsync(int companyId, long id, long stamp, int userId, string userName, CancellationToken ct)
    {
        var (d, error) = await LoadAsync(companyId, id, stamp, ct);
        if (d is null)
            return new(error);
        if (d.Status == ExtractedStatus.Verified)
            return new(null, "It was already verified.", d.Stamp);
        if (d.Status == ExtractedStatus.Rejected)
            return new("A rejected document cannot be verified. Put it back first.");
        if (await PendingReadAsync(d, ct) is not null)
            return new("The AI is still to read this document again. Wait for it, then verify.");
        var reasons = d.ReviewReasons;
        var now = DateTime.UtcNow;
        d.Status = ExtractedStatus.Verified;
        d.VerifiedAt = now;
        d.VerifiedByUserId = userId;
        d.NeedsReview = false;
        d.ReviewReasons = null;
        d.UpdatedAt = now;
        Log(d, userId, userName, DocumentLogAction.Verified,
            reasons is null ? null : "Flag cleared: " + reasons.Replace("\n", "; "), []);
        await db.SaveChangesAsync(ct);
        return new(null, "Verified. It is locked now.", d.Stamp);
    }

    public async Task<DocEditResult> ReopenAsync(int companyId, long id, long stamp, string? reason, int userId, string userName, CancellationToken ct)
    {
        var (d, error) = await LoadAsync(companyId, id, stamp, ct);
        if (d is null)
            return new(error);
        if (d.Status != ExtractedStatus.Verified)
            return new(null, "It was not verified.", d.Stamp);
        d.Status = ExtractedStatus.Extracted;
        d.VerifiedAt = null;
        d.VerifiedByUserId = null;
        d.UpdatedAt = DateTime.UtcNow;
        Log(d, userId, userName, DocumentLogAction.Reopened, Clean(reason), []);
        await db.SaveChangesAsync(ct);
        return new(null, "Reopened. It can be changed again.", d.Stamp);
    }

    public async Task<DocEditResult> RejectAsync(int companyId, long id, long stamp, string? reason, int userId, string userName, CancellationToken ct)
    {
        reason = Clean(reason);
        if (reason is null)
            return new("Say why it is rejected.");
        var (d, error) = await LoadAsync(companyId, id, stamp, ct);
        if (d is null)
            return new(error);
        if (d.Status == ExtractedStatus.Verified)
            return new("A verified document is locked. Reopen it first.");
        if (d.Status == ExtractedStatus.Rejected)
            return new(null, "It was already rejected.", d.Stamp);
        d.Status = ExtractedStatus.Rejected;
        d.RejectReason = DocumentSlots.Cut(reason, Document.MaxReason);
        d.UpdatedAt = DateTime.UtcNow;
        Log(d, userId, userName, DocumentLogAction.Rejected, reason, []);
        await db.SaveChangesAsync(ct);
        return new(null, "Rejected. It no longer counts in totals and reports.", d.Stamp);
    }

    public async Task<DocEditResult> RestoreAsync(int companyId, long id, long stamp, int userId, string userName, CancellationToken ct)
    {
        var (d, error) = await LoadAsync(companyId, id, stamp, ct);
        if (d is null)
            return new(error);
        if (d.Status != ExtractedStatus.Rejected)
            return new(null, "It was not rejected.", d.Stamp);
        var was = d.RejectReason;
        d.Status = ExtractedStatus.Extracted;
        d.RejectReason = null;
        d.UpdatedAt = DateTime.UtcNow;
        Log(d, userId, userName, DocumentLogAction.Restored, was is null ? null : "It was rejected: " + was, []);
        await db.SaveChangesAsync(ct);
        return new(null, "Put back. It counts again.", d.Stamp);
    }

    // ---- Delete ----

    /// <summary>
    /// Part 10c: deletes the document and its photos for good (rows, files, GPS fixes), for a duplicate. The timeline
    /// of the vehicle is rebuilt from the photos' time. Refused while verified, while the AI is busy with it, or while a
    /// photo is in a locked event. A photo that is also in another document stays.
    /// </summary>
    public async Task<DocEditResult> DeleteAsync(int companyId, long id, long stamp, int userId, string userName, CancellationToken ct)
    {
        var (d, error) = await LoadAsync(companyId, id, stamp, ct);
        if (d is null)
            return new(error);
        if (d.Status == ExtractedStatus.Verified)
            return new("A verified document is locked. Reopen it first.");

        var all = await PhotoIdsAsync(d, ct);
        var shared = await db.DocumentMedia.AsNoTracking()
            .Where(l => all.Contains(l.MediaId) && l.DocumentId != d.Id).Select(l => l.MediaId)
            .Union(db.Documents.AsNoTracking().Where(x => all.Contains(x.MediaId) && x.Id != d.Id).Select(x => x.MediaId))
            .ToListAsync(ct);
        var ids = all.Except(shared).ToList();

        if (await db.MediaJobs.AnyAsync(j => ids.Contains(j.MediaId) && j.State == MediaJobState.Running, ct))
            return new("The AI is busy with this document. Try again in a minute.");
        if (await InLockedEventAsync(ids, ct))
            return new("A photo of this document is in an event the office locked on the timeline. Unlock that event first, then delete.");

        var photos = await db.Media.Where(m => m.CompanyId == companyId && ids.Contains(m.Id)).ToListAsync(ct);
        var found = photos.Select(m => m.Id).ToList();

        // Where each vehicle's timeline must be rebuilt from: worked out while the links still exist.
        var links = await db.EventMedia.AsNoTracking()
            .Where(l => found.Contains(l.MediaId))
            .Select(l => new { l.MediaId, l.Event!.VehicleId, l.Event.FirstAt, l.Event.StartAt })
            .ToListAsync(ct);
        var rebuild = new Dictionary<int, DateTime>();
        void From(int vehicleId, DateTime at) =>
            rebuild[vehicleId] = rebuild.TryGetValue(vehicleId, out var had) ? Min(had, at) : at;
        foreach (var m in photos)
        {
            var at = Min(m.TimelineAt ?? m.CapturedAt, m.CapturedAt);
            foreach (var l in links.Where(x => x.MediaId == m.Id))
            {
                if (l.VehicleId is int eventVehicle)
                    From(eventVehicle, Min(at, Min(l.FirstAt, l.StartAt ?? l.FirstAt)));
            }
            if (m.VehicleId is int own && m.Status == MediaStatus.Matched)
                From(own, at);
        }

        await using (var tx = await db.Database.BeginTransactionAsync(ct))
        {
            // The links first (a photo in a document cannot be deleted), then the rows, then the photos' GPS fixes.
            await db.DocumentMedia.Where(l => l.DocumentId == d.Id).ExecuteDeleteAsync(ct);
            Log(d, userId, userName, DocumentLogAction.Deleted,
                $"Deleted for good with {found.Count} photo{(found.Count == 1 ? "" : "s")}.", []);
            db.DocumentLines.RemoveRange(d.Lines.ToList());
            db.Documents.Remove(d);
            await db.SaveChangesAsync(ct);
            db.Media.RemoveRange(photos);
            await db.SaveChangesAsync(ct);
            await db.GpsFixes
                .Where(g => g.CompanyId == companyId && g.MediaId != null && found.Contains(g.MediaId.Value))
                .ExecuteDeleteAsync(ct);

            // Documents that were flagged as a duplicate of this one are no longer one.
            // The reason ends with "." (older) or " (why)." (part 10d).
            var reason = $"Possible duplicate of document {d.Id}.";
            var reasonStart = $"Possible duplicate of document {d.Id} (";
            var others = await db.Documents
                .Where(x => x.CompanyId == companyId && x.ReviewReasons != null &&
                            (x.ReviewReasons.Contains(reason) || x.ReviewReasons.Contains(reasonStart)))
                .ToListAsync(ct);
            foreach (var other in others)
            {
                var left = other.ReviewReasons!.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Where(r => r != reason && !r.StartsWith(reasonStart, StringComparison.Ordinal)).ToList();
                other.NeedsReview = left.Count > 0;
                other.ReviewReasons = left.Count == 0 ? null : string.Join("\n", left);
            }
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
        }

        // Files after the rows are gone: a left-over file only wastes space.
        foreach (var m in photos)
            storage.DeleteAllFiles(m);
        log.LogWarning("Document {Document} and media {Ids} deleted for good by user {User}.", id, string.Join(",", found), userId);

        foreach (var (vehicleId, from) in rebuild)
            await builder.RebuildVehicleFromAsync(vehicleId, from, $"Document {id} was deleted by the office.", ct);
        if (rebuild.Count > 0)
            timeline.Wake();

        return new(null, $"Document {id} was deleted for good." + (rebuild.Count > 0 ? " The timeline is being rebuilt." : ""));
    }

    // ---- Read again ----

    /// <summary>
    /// Queues the document's main photo for the AI with the type forced (the router is skipped; all the document's photos
    /// are sent). The document keeps its id; its fields and lines are replaced, also any made by hand.
    /// </summary>
    public async Task<DocEditResult> ReadAgainAsync(int companyId, long id, long stamp, int typeId, int userId, string userName, CancellationToken ct)
    {
        var (d, error) = await LoadAsync(companyId, id, stamp, ct);
        if (d is null)
            return new(error);
        if (StatusProblem(d) is string problem)
            return new(problem);
        var type = await db.DocumentTypes.AsNoTracking().FirstOrDefaultAsync(t => t.Id == typeId && (t.IsActive || t.Id == d.DocumentTypeId), ct);
        if (type is null)
            return new("Pick a document type.");
        var media = await db.Media.AsNoTracking()
            .Where(m => m.Id == d.MediaId && m.CompanyId == companyId)
            .Select(m => new { m.Id, m.Kind, m.FilePath, m.CapturedAt })
            .FirstOrDefaultAsync(ct);
        if (media is null || media.Kind != MediaKind.Photo || media.FilePath is null)
            return new("The document's main photo is missing, so it cannot be read again.");

        var now = DateTime.UtcNow;
        var job = await db.MediaJobs.FirstOrDefaultAsync(j => j.MediaId == media.Id && j.JobType == MediaJobType.Analyse, ct);
        if (job?.State is MediaJobState.Running or MediaJobState.Waiting)
            return new("The AI is already busy with this document. Wait for it first.");
        if (job is null)
        {
            job = new MediaJob
            {
                MediaId = media.Id,
                JobType = MediaJobType.Analyse,
                CompanyId = companyId,
                CapturedAt = media.CapturedAt,
                CreatedAt = now,
            };
            db.MediaJobs.Add(job);
        }
        job.State = MediaJobState.Waiting;
        job.Tries = 0;
        job.NextTryAt = null;
        job.StartedAt = null;
        job.FinishedAt = null;
        job.LastError = null;
        job.ForceDocType = type.Key;

        var oldName = d.DocumentTypeId is int oldId && oldId != type.Id
            ? await db.DocumentTypes.AsNoTracking().Where(t => t.Id == oldId).Select(t => t.Name).FirstOrDefaultAsync(ct)
            : null;
        d.UpdatedAt = now;
        Log(d, userId, userName, DocumentLogAction.ReadAgainAsked,
            $"Read again as {type.Name}" + (oldName is null ? "." : $" (was {oldName}).") +
            (d.EditedAt is not null ? " Changes made by hand will be replaced." : ""), []);
        await db.SaveChangesAsync(ct);
        aiQueue.Wake();

        var off = !string.Equals(await db.GetSettingAsync(AiQueue.EnabledKey), "true", StringComparison.OrdinalIgnoreCase);
        return new(null, off
            ? "Queued, but the AI is switched off at the moment: it is read when TransLog switches it on."
            : "Queued for the AI. It is usually done within a minute or two.", d.Stamp);
    }

    // ---- Helpers ----

    private async Task<(Document? Doc, string? Error)> LoadAsync(int companyId, long id, long stamp, CancellationToken ct)
    {
        var d = await db.Documents.Include(x => x.Lines).FirstOrDefaultAsync(x => x.Id == id && x.CompanyId == companyId, ct);
        if (d is null)
            return (null, "That document was not found.");
        if (d.Stamp != stamp)
            return (null, ChangedMessage);
        return (d, null);
    }

    private static string? StatusProblem(Document d) => d.Status switch
    {
        ExtractedStatus.Verified => "A verified document is locked. Reopen it first.",
        ExtractedStatus.Rejected => "A rejected document cannot be changed. Put it back first.",
        _ => null,
    };

    private void Log(Document d, int userId, string userName, DocumentLogAction action, string? note, List<DocChange> changes) =>
        db.DocumentLogs.Add(new DocumentLog
        {
            DocumentId = d.Id,
            CompanyId = d.CompanyId,
            UserId = userId,
            UserName = DocumentSlots.Cut(userName, 150),
            Action = action,
            Note = DocumentSlots.Cut(note, DocumentLog.MaxNote),
            Changes = DocumentChanges.ToJson(changes),
            CreatedAt = DateTime.UtcNow,
        });

    /// <summary>
    /// After a save: the needed fields, the possible duplicate and the line categories are checked again, so reasons
    /// that were fixed go away. The AI's own remarks stay until the document is verified.
    /// </summary>
    private async Task RecheckAsync(Document d, DocumentType? type, DocTypeDefinition? def, CancellationToken ct)
    {
        var filled = (def?.Fields ?? new List<DocField>())
            .Where(f => DocumentSlots.Get(d, f.Slot) is not null)
            .Select(f => f.Name)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var reasons = (d.ReviewReasons ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(r => !r.StartsWith("Needed field ", StringComparison.Ordinal) &&
                        !r.StartsWith("Possible duplicate of document ", StringComparison.Ordinal) &&
                        !(r.StartsWith("Line ", StringComparison.Ordinal) && r.Contains(": category ", StringComparison.Ordinal)) &&
                        !(r.StartsWith("Category ", StringComparison.Ordinal) && r.EndsWith(" is not in the list.", StringComparison.Ordinal)) &&
                        !filled.Any(name => r.StartsWith(name + " could not be read", StringComparison.OrdinalIgnoreCase)))
            .ToList();

        if (def is not null)
        {
            foreach (var f in def.Fields.Where(f => f.Required && !filled.Contains(f.Name)))
                reasons.Add($"Needed field {f.Name} not found.");
            if (def.CategoryField is { } cf && DocumentSlots.Get(d, cf.Slot) is string category &&
                !def.Categories.Contains(category, StringComparer.OrdinalIgnoreCase))
                reasons.Add($"Category {category} is not in the list.");
            if (def.LineCategories.Count > 0)
            {
                foreach (var l in d.Lines.Where(l => l.Category is not null && !def.LineCategories.Contains(l.Category, StringComparer.OrdinalIgnoreCase)))
                    reasons.Add($"Line {l.LineNo}: category {l.Category} is not in the list.");
            }
            if (type is not null && await DuplicateCheck.FindAsync(db, d, type, def, ct) is { } dup)
                reasons.Add(dup.Reason);
        }

        // Values the AI could not read are no longer "unread" once the office filled them in.
        if (!string.IsNullOrWhiteSpace(d.ExtraJson))
        {
            try
            {
                if (JsonNode.Parse(d.ExtraJson) is JsonObject extra && extra["unreadFields"] is JsonObject unread)
                {
                    foreach (var name in unread.Select(p => p.Key).Where(filled.Contains).ToList())
                        unread.Remove(name);
                    if (unread.Count == 0)
                        extra.Remove("unreadFields");
                    d.ExtraJson = extra.Count == 0 ? null : extra.ToJsonString();
                }
            }
            catch (System.Text.Json.JsonException)
            {
            }
        }

        d.NeedsReview = reasons.Count > 0;
        d.ReviewReasons = reasons.Count == 0 ? null : DocumentSlots.Cut(string.Join("\n", reasons), 1000);
    }

    /// <summary>The main photo and every other photo of the document.</summary>
    private async Task<List<long>> PhotoIdsAsync(Document d, CancellationToken ct)
    {
        var ids = await db.DocumentMedia.AsNoTracking().Where(l => l.DocumentId == d.Id).Select(l => l.MediaId).ToListAsync(ct);
        if (!ids.Contains(d.MediaId))
            ids.Add(d.MediaId);
        return ids;
    }

    private Task<bool> InLockedEventAsync(List<long> mediaIds, CancellationToken ct) =>
        db.EventMedia.AnyAsync(l => mediaIds.Contains(l.MediaId) && l.Event!.IsLocked, ct);

    /// <summary>
    /// The timeline after a save. A new vehicle: the photos leave the old vehicle's timeline (it is rebuilt from their
    /// time) and go to the new one. A new date or place: the vehicle's timeline is rebuilt from the earlier of the old
    /// and new times, so the photo is placed again. A photo in a locked event stays where it is. Returns a note for the page.
    /// </summary>
    private async Task<string?> TimelineAfterEditAsync(Document d, List<long> photoIds, int? oldVehicle, bool vehicleChanged,
        bool timeChanged, DateTime? oldDate, CancellationToken ct)
    {
        if (!vehicleChanged && !timeChanged)
            return null;

        var photos = await db.Media.Where(m => photoIds.Contains(m.Id)).ToListAsync(ct);
        var firstAt = await db.EventMedia.AsNoTracking()
            .Where(l => photoIds.Contains(l.MediaId))
            .Select(l => new { l.MediaId, l.Event!.FirstAt, l.Event.StartAt, l.Event.IsLocked })
            .ToListAsync(ct);

        if (vehicleChanged)
        {
            var placed = photos.Where(m => m.Status == MediaStatus.Matched).ToList();
            DateTime? fromAt = null;
            foreach (var m in placed)
            {
                var at = Min(m.TimelineAt ?? m.CapturedAt, m.CapturedAt);
                foreach (var e in firstAt.Where(x => x.MediaId == m.Id))
                    at = Min(at, Min(e.FirstAt, e.StartAt ?? e.FirstAt));
                fromAt = fromAt is DateTime f ? Min(f, at) : at;
            }

            await using (var tx = await db.Database.BeginTransactionAsync(ct))
            {
                // Out of the old vehicle's events (none of them is locked: that was checked before the save).
                await db.EventMedia.Where(l => photoIds.Contains(l.MediaId) && !l.Event!.IsLocked).ExecuteDeleteAsync(ct);
                foreach (var m in photos)
                {
                    m.VehicleId = d.VehicleId;
                    if (m.Status == MediaStatus.Matched)
                    {
                        m.Status = MediaStatus.Analysed;
                        m.TimelineAt = null;
                    }
                }
                await db.SaveChangesAsync(ct);
                await db.Readings.Where(r => photoIds.Contains(r.MediaId))
                    .ExecuteUpdateAsync(s => s.SetProperty(r => r.VehicleId, d.VehicleId), ct);
                await tx.CommitAsync(ct);
            }

            if (oldVehicle is int old && fromAt is DateTime start)
                await builder.RebuildVehicleFromAsync(old, start, $"Document {d.Id} was moved to another vehicle by the office.", ct);
            timeline.Wake();
            return d.VehicleId is null
                ? "Its photos left the timeline (no vehicle)."
                : "Its photos move to the other vehicle's timeline in a moment.";
        }

        // Only the date or place changed: place the main photo again.
        var cover = photos.FirstOrDefault(m => m.Id == d.MediaId);
        if (cover is null || d.VehicleId is not int vehicleId || cover.VehicleId != vehicleId)
            return null;
        if (firstAt.Any(x => x.MediaId == cover.Id && x.IsLocked))
            return "Its event on the timeline is locked, so it stays where it is. Unlock the event to let the timeline place it again.";
        if (cover.Status != MediaStatus.Matched)
            return null; // not on the timeline yet: it is placed with the new date

        var from2 = Min(cover.TimelineAt ?? cover.CapturedAt, cover.CapturedAt);
        foreach (var e in firstAt.Where(x => x.MediaId == cover.Id))
            from2 = Min(from2, Min(e.FirstAt, e.StartAt ?? e.FirstAt));
        // The old and new document dates (South African time), but never more than 30 days before the photo.
        var floor = cover.CapturedAt.AddDays(-30);
        foreach (var sa in new[] { oldDate, d.DocDate })
        {
            if (sa is DateTime t)
            {
                var utc = DateTime.SpecifyKind(t.AddHours(-2), DateTimeKind.Utc);
                if (utc >= floor)
                    from2 = Min(from2, utc);
            }
        }
        await builder.RebuildVehicleFromAsync(vehicleId, from2, $"Document {d.Id}: date or place changed by the office.", ct);
        timeline.Wake();
        return "The timeline places it again in a moment.";
    }

    private async Task<string?> VehicleNameAsync(int? vehicleId, CancellationToken ct) =>
        vehicleId is int id ? await db.Vehicles.AsNoTracking().Where(v => v.Id == id).Select(v => v.RegistrationNo).FirstOrDefaultAsync(ct) : null;

    private static DateTime Min(DateTime a, DateTime b) => a <= b ? a : b;

    private static string? Clean(string? text)
    {
        text = text?.Trim();
        return string.IsNullOrEmpty(text) ? null : text;
    }

    /// <summary>A typed value for a slot, or why it cannot be one.</summary>
    private static bool Parse(string slot, string text, out object? value, out string why)
    {
        value = null;
        why = "";
        if (slot.StartsWith("Money", StringComparison.Ordinal) || slot.StartsWith("Num", StringComparison.Ordinal))
        {
            if (DocumentSlots.Decimal(JsonValue.Create(text)) is not decimal n || Math.Abs(n) >= 1_000_000_000_000m)
            {
                why = "not a number.";
                return false;
            }
            value = Math.Round(n, slot.StartsWith("Money", StringComparison.Ordinal) ? 2 : 3, MidpointRounding.AwayFromZero);
            return true;
        }
        if (slot.StartsWith("Text", StringComparison.Ordinal) || slot.StartsWith("Note", StringComparison.Ordinal))
        {
            var max = slot.StartsWith("Text", StringComparison.Ordinal) ? 200 : 1000;
            if (text.Length > max)
            {
                why = $"at most {max} characters.";
                return false;
            }
            value = text;
            return true;
        }
        if (slot.StartsWith("Date", StringComparison.Ordinal))
        {
            if (DocumentSlots.Date(JsonValue.Create(text)) is not DateTime t)
            {
                why = "not a date (2000 to 2100).";
                return false;
            }
            value = t;
            return true;
        }
        if (slot.StartsWith("Bool", StringComparison.Ordinal))
        {
            if (DocumentSlots.Bool(JsonValue.Create(text)) is not bool b)
            {
                why = "pick Yes or No.";
                return false;
            }
            value = b;
            return true;
        }
        why = "unknown field.";
        return false;
    }

    private static string? Short(string? text, int max, string label, List<string> errors)
    {
        text = Clean(text);
        if (text is not null && text.Length > max)
        {
            errors.Add($"{label}: at most {max} characters.");
            return null;
        }
        return text;
    }

    private static decimal? Number(string? text, int places, string label, List<string> errors)
    {
        text = Clean(text);
        if (text is null)
            return null;
        if (DocumentSlots.Decimal(JsonValue.Create(text)) is not decimal n || Math.Abs(n) >= 1_000_000_000_000m)
        {
            errors.Add($"{label}: not a number.");
            return null;
        }
        return Math.Round(n, places, MidpointRounding.AwayFromZero);
    }
}
