using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using TransLogWebApp.Capture;
using TransLogWebApp.Data;

namespace TransLogWebApp.Ai;

/// <summary>How one try of a job ended.</summary>
public enum JobOutcomeKind
{
    Done = 0,

    /// <summary>Not ready yet (waiting for the address of the photo's GPS position): try again shortly, no try used.</summary>
    Later = 1,

    /// <summary>The provider failed (down, no balance, no prompt or provider set up): the queue pauses.</summary>
    Provider = 2,

    /// <summary>The photo's own fault (bad answer, error): tried again later.</summary>
    OwnFault = 3,

    /// <summary>The provider refused this photo: not tried again.</summary>
    Refused = 4,

    /// <summary>Nothing to do (the item or its file is gone, or it is not a photo).</summary>
    Gone = 5,
}

public sealed record JobOutcome(JobOutcomeKind Kind, string? Error = null, TimeSpan? Wait = null);

/// <summary>
/// Part 7a3: one photo through the AI. Builds the hints from the media row, calls the PhotoAnalyser (classifier, then
/// one extractor) and saves what it found: the analysis (whole answer, prompts, tokens and cost), the document with
/// its lines, the readings and the answers to the company's checks. A new analysis of the same photo replaces the
/// documents, readings and check answers of the old one; the old analysis itself is kept (IsCurrent = false).
/// </summary>
public class PhotoJob(AppDbContext db, PhotoAnalyser analyser, MediaStorage storage)
{
    /// <summary>How long a new photo waits for the address of its GPS position before it goes without one.</summary>
    public static readonly TimeSpan AddressWait = TimeSpan.FromMinutes(3);

    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public Task<JobOutcome> RunAsync(long mediaId, CancellationToken ct) => RunAsync(mediaId, null, ct);

    /// <summary>Part 10b: forceDocType = "Read again as …" from the office (the router is skipped).</summary>
    public async Task<JobOutcome> RunAsync(long mediaId, string? forceDocType, CancellationToken ct)
    {
        var m = await db.Media.AsNoTracking().Include(x => x.Vehicle).FirstOrDefaultAsync(x => x.Id == mediaId, ct);
        if (m is null)
            return new(JobOutcomeKind.Gone, "The media item no longer exists.");
        if (m.Kind != MediaKind.Photo || string.IsNullOrEmpty(m.FilePath))
            return new(JobOutcomeKind.Gone, "Only photos are analysed for now.");

        // Place: the address of the capture position when it is known; a brand-new photo waits a little for it.
        string? place = null;
        if (m.CaptureGpsFixId is long fixId)
        {
            var address = await db.GpsFixAddresses.AsNoTracking()
                .Where(a => a.GpsFixId == fixId)
                .Select(a => new { a.Status, a.Address })
                .FirstOrDefaultAsync(ct);
            if (address is { Status: GpsAddressStatus.Found } && !string.IsNullOrWhiteSpace(address.Address))
                place = address.Address;
            else if ((address is null || address.Status == GpsAddressStatus.Pending) && DateTime.UtcNow - m.UploadedAt < AddressWait)
                return new(JobOutcomeKind.Later, "Waiting for the address of the GPS position.", TimeSpan.FromSeconds(30));
        }
        if (place is null && m.CapturedLat is double lat && m.CapturedLng is double lng)
            place = string.Create(Inv, $"GPS {lat:0.00000}, {lng:0.00000} (no address)");

        var path = storage.FullPath(m.FilePath);
        if (!File.Exists(path))
            return new(JobOutcomeKind.Gone, "The photo file is missing.");
        var bytes = await File.ReadAllBytesAsync(path, ct);

        // A gallery photo's own date is closer to the truth than the moment it was picked.
        var taken = m.Source == MediaSource.Gallery && m.ExifTime is DateTime exif ? exif : Sast.FromUtc(m.CapturedAt);
        var hints = new PhotoHints(
            DriverHint: m.QuickPickText,
            Caption: m.ContextText,
            CapturedAt: taken.ToString("yyyy-MM-ddTHH:mm", Inv),
            Place: place,
            Vehicle: VehicleText(m.Vehicle));

        // Part 10a: when this photo is the cover of a document that has more photos (retakes, pages), the AI reads them
        // all together. A verified document is not read again, so its other photos are not sent.
        var photos = new List<byte[]> { bytes };
        var coverOf = await db.DocumentMedia.AsNoTracking()
            .Where(l => l.MediaId == m.Id && l.Role == DocumentMediaRole.Cover && l.Document!.CompanyId == m.CompanyId
                        && l.Document.Status != ExtractedStatus.Verified)
            .Select(l => (long?)l.DocumentId)
            .FirstOrDefaultAsync(ct);
        if (coverOf is long docId)
        {
            var others = await db.DocumentMedia.AsNoTracking()
                .Where(l => l.DocumentId == docId && l.MediaId != m.Id && l.Media!.Kind == MediaKind.Photo && l.Media.FilePath != null)
                .OrderBy(l => l.Seq).ThenBy(l => l.Id)
                .Select(l => l.Media!.FilePath!)
                .Take(PhotoAnalyser.MaxPhotos - 1)
                .ToListAsync(ct);
            foreach (var file in others)
            {
                var other = storage.FullPath(file);
                if (File.Exists(other))
                    photos.Add(await File.ReadAllBytesAsync(other, ct));
            }
        }

        var result = await analyser.AnalyseAsync(photos, hints, m.CompanyId, m.Id, forceDocType, ct);
        if (!result.Ok)
        {
            return result.Failure switch
            {
                AiFailure.Provider => new(JobOutcomeKind.Provider, result.Error),
                AiFailure.Refused => new(JobOutcomeKind.Refused, result.Error),
                _ => new(JobOutcomeKind.OwnFault, result.Error ?? "The AI gave no usable answer."),
            };
        }

        await SaveAsync(m, result, forceDocType, ct);
        return new(JobOutcomeKind.Done);
    }

    /// <summary>"ND 123-456 (Mercedes-Benz Actros 2645)".</summary>
    public static string? VehicleText(Vehicle? v)
    {
        if (v is null)
            return null;
        var model = string.Join(' ', new[] { v.Make, v.Model, v.Variant }.Where(x => !string.IsNullOrWhiteSpace(x)));
        var text = v.RegistrationNo + (model.Length > 0 ? $" ({model})" : "");
        return string.IsNullOrWhiteSpace(v.FleetNo) ? text : $"{text}, fleet no. {v.FleetNo}";
    }

    // ---- Saving ----

    private async Task SaveAsync(Media m, PhotoResult result, string? forceDocType, CancellationToken ct)
    {
        var root = JsonNode.Parse(result.Json!) as JsonObject ?? new JsonObject();
        var now = DateTime.UtcNow;
        var reasons = new List<string>();
        foreach (var f in Strings(root["flags"]))
            reasons.Add("AI: " + f);

        var analysis = new MediaAnalysis
        {
            MediaId = m.Id,
            CompanyId = m.CompanyId,
            IsCurrent = true,
            Kind = result.Kind ?? "scene",
            DocType = result.DocType,
            RouterConfidence = DocumentSlots.Double(root["router"]?["confidence"]),
            Confidence = DocumentSlots.Double(root["confidence"]),
            Summary = DocumentSlots.Cut(DocumentSlots.Text(root["summary"]), 500),
            Description = DocumentSlots.Cut(DocumentSlots.Text((root["scene"] as JsonObject)?["description"]), 2000),
            EventTime = DocumentSlots.Date(root["eventTime"]),
            EventPlace = DocumentSlots.Cut(DocumentSlots.Text(root["eventPlace"]), 300),
            ResultJson = result.Json!,
            AiProviderId = result.Provider?.Id,
            Model = DocumentSlots.Cut(result.Calls.LastOrDefault(c => c.Model != null)?.Model ?? result.Provider?.Model, 100),
            Prompts = DocumentSlots.Cut(result.Prompts, 200),
            Calls = result.Calls.Count,
            InputTokens = result.Calls.Sum(c => c.InputTokens),
            CachedTokens = result.Calls.Sum(c => c.CachedTokens),
            OutputTokens = result.Calls.Sum(c => c.OutputTokens),
            CostUsd = result.Calls.Any(c => c.CostUsd != null) ? result.Calls.Sum(c => c.CostUsd ?? 0m) : null,
            CostZar = result.Calls.Any(c => c.CostZar != null) ? result.Calls.Sum(c => c.CostZar ?? 0m) : null,
            DurationMs = result.Calls.Sum(c => c.DurationMs),
            CreatedAt = now,
        };

        // The strongest event hint.
        if (root["eventHints"] is JsonArray hintList)
        {
            var best = hintList.OfType<JsonObject>()
                .Select(h => new { Type = DocumentSlots.Text(h["type"]), Confidence = DocumentSlots.Double(h["confidence"]) ?? 0, Source = DocumentSlots.Text(h["source"]) })
                .Where(h => h.Type is not null)
                .OrderByDescending(h => h.Confidence)
                .FirstOrDefault();
            analysis.TopEventHint = DocumentSlots.Cut(best?.Type, 30);
            analysis.TopEventHintSource = DocumentSlots.Cut(best?.Source, 30);
        }

        // Part 10a: the documents already read from this photo (it is their cover), and whether the photo is a retake or
        // page of another document. A verified document is locked: it stays as it is and no new one is made. A photo
        // that is part of another document makes no document of its own (that document is read from its cover).
        var mine = await db.Documents.Include(d => d.Lines)
            .Where(d => d.CompanyId == m.CompanyId && d.MediaId == m.Id)
            .OrderBy(d => d.DocIndex).ThenBy(d => d.Id)
            .ToListAsync(ct);
        var locked = mine.Any(d => d.Status == ExtractedStatus.Verified);
        var partOfOther = await db.DocumentMedia.AnyAsync(l => l.MediaId == m.Id && l.Role != DocumentMediaRole.Cover, ct);

        // The document (one per photo; the router's type is enforced).
        Document? doc = null;
        DocumentType? type = null;
        DocTypeDefinition? def = null;
        if (analysis.Kind == "document" && result.DocType is string docTypeKey && !locked && !partOfOther)
        {
            type = await db.DocumentTypes.AsNoTracking().FirstOrDefaultAsync(t => t.Key == docTypeKey, ct);
            def = type is null ? null : DocTypeDefinitions.Parse(type.Definition, out _);
            var docs = (root["documents"] as JsonArray)?.OfType<JsonObject>().ToList() ?? [];
            if (docs.Count > 1)
                reasons.Add($"The AI returned {docs.Count} documents; only the first was saved.");
            if (type is not null && def is not null && docs.Count > 0)
                doc = await BuildDocumentAsync(m, type, def, docs[0], ct);
            else
                reasons.Add("The AI found a document but returned no fields for it.");
            if (doc?.NeedsReview == true)
                reasons.Add("Document: " + doc.ReviewReasons!.Replace("\n", "; "));
        }

        // Readings.
        var readings = new List<Reading>();
        if (root["readings"] is JsonArray readingList)
        {
            var seq = 0;
            foreach (var r in readingList.OfType<JsonObject>())
            {
                var kind = DocumentSlots.Text(r["type"]);
                var value = DocumentSlots.Decimal(r["value"]);
                if (kind is null && value is null)
                    continue;
                readings.Add(new Reading
                {
                    MediaId = m.Id,
                    CompanyId = m.CompanyId,
                    Seq = seq++,
                    VehicleId = m.VehicleId,
                    DriverId = m.DriverId,
                    ReadAt = m.CapturedAt,
                    ReadingType = DocumentSlots.Cut(kind ?? "unknown", 30)!,
                    Value = value is decimal v ? Math.Round(v, 3, MidpointRounding.AwayFromZero) : null,
                    Unit = DocumentSlots.Cut(DocumentSlots.Text(r["unit"]), 10),
                    RawText = DocumentSlots.Cut(DocumentSlots.Text(r["rawText"]), 60),
                    Confidence = DocumentSlots.Double(r["confidence"]),
                    Note = DocumentSlots.Cut(DocumentSlots.Text(r["note"]), 500),
                    Status = ExtractedStatus.Extracted,
                });
            }
        }

        // Answers to the company's checks (only checks of this company; a failed or unclear one needs a look).
        var answers = new List<CheckAnswer>();
        if (root["checks"] is JsonArray checkList && checkList.Count > 0)
        {
            var questions = await db.CompanyChecks.AsNoTracking()
                .Where(c => c.CompanyId == m.CompanyId && c.Kind == CheckKind.PhotoQuestion)
                .ToDictionaryAsync(c => c.Id, c => c.Question, ct);
            var seen = new HashSet<int>();
            foreach (var c in checkList.OfType<JsonObject>())
            {
                var id = DocumentSlots.Decimal(c["checkId"]);
                if (id is null || id != Math.Floor(id.Value) || id < 1 || id > int.MaxValue)
                    continue;
                var checkId = (int)id.Value;
                if (!questions.TryGetValue(checkId, out var question) || !seen.Add(checkId))
                    continue;
                CheckResult? answer = DocumentSlots.Text(c["answer"])?.ToLowerInvariant() switch
                {
                    "yes" or "true" => CheckResult.Yes,
                    "no" or "false" => CheckResult.No,
                    "unclear" => CheckResult.Unclear,
                    _ => null,
                };
                if (answer is null)
                    continue;
                answers.Add(new CheckAnswer
                {
                    MediaId = m.Id,
                    CompanyId = m.CompanyId,
                    CompanyCheckId = checkId,
                    Question = question,
                    Answer = answer.Value,
                });
                if (answer != CheckResult.Yes)
                    reasons.Add($"Check {(answer == CheckResult.No ? "failed" : "unclear")}: {question}");
            }
        }

        analysis.NeedsReview = reasons.Count > 0;
        analysis.ReviewReasons = reasons.Count == 0 ? null : DocumentSlots.Cut(string.Join("\n", reasons), 2000);

        // All or nothing: the old analysis stops being current and loses its documents, readings and answers.
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var oldIds = await db.MediaAnalyses.Where(a => a.MediaId == m.Id && a.IsCurrent).Select(a => a.Id).ToListAsync(ct);
        if (oldIds.Count > 0)
        {
            // Part 10a: the photo's own documents are handled below (kept, read again in place, or removed).
            var mineIds = mine.Select(d => d.Id).ToList();
            await db.Documents
                .Where(d => oldIds.Contains(d.MediaAnalysisId) && !mineIds.Contains(d.Id) && d.Status != ExtractedStatus.Verified)
                .ExecuteDeleteAsync(ct);
            await db.Readings.Where(r => oldIds.Contains(r.MediaAnalysisId)).ExecuteDeleteAsync(ct);
            await db.CheckAnswers.Where(c => oldIds.Contains(c.MediaAnalysisId)).ExecuteDeleteAsync(ct);
            await db.MediaAnalyses.Where(a => oldIds.Contains(a.Id))
                .ExecuteUpdateAsync(s => s.SetProperty(a => a.IsCurrent, false), ct);
        }

        db.MediaAnalyses.Add(analysis);

        // Part 10a: verified documents move to the new analysis unchanged. An unverified one is read again in place: it
        // keeps its id, its photos and its first date; its fields and lines are replaced. Any other is removed.
        // Part 10b: when the AI now finds no document, a document the office asked to read again or edited by hand is
        // kept as it is (it moves to the new analysis) instead of being removed.
        var keepAll = doc is null && mine.Count > 0 && (forceDocType is not null || mine.Any(d => d.EditedAt is not null));
        if (keepAll)
        {
            analysis.NeedsReview = true;
            analysis.ReviewReasons = DocumentSlots.Cut(string.Join("\n", reasons.Append("The AI found no document this time; the document was kept as it was.")), 2000);
        }
        var target = doc is null ? null : mine.FirstOrDefault(d => d.Status != ExtractedStatus.Verified);
        foreach (var d in mine)
        {
            if (d.Status == ExtractedStatus.Verified || keepAll)
                d.MediaAnalysis = analysis;
            else if (d != target)
                db.Documents.Remove(d);
        }
        if (doc is not null && target is not null)
        {
            // Part 10b: the old values go to the document's history before they are replaced.
            var oldType = target.DocumentTypeId is int oldTypeId
                ? await db.DocumentTypes.AsNoTracking().FirstOrDefaultAsync(t => t.Id == oldTypeId, ct)
                : null;
            var before = TransLogWebApp.Documents.DocumentChanges.Snapshot(target, oldType?.Name ?? target.DocType,
                oldType is null ? null : DocTypeDefinitions.Parse(oldType.Definition, out _));
            var after = TransLogWebApp.Documents.DocumentChanges.Snapshot(doc, type?.Name ?? doc.DocType, def);
            var changes = TransLogWebApp.Documents.DocumentChanges.Diff(before, after);
            db.DocumentLogs.Add(new DocumentLog
            {
                DocumentId = target.Id,
                CompanyId = target.CompanyId,
                Action = DocumentLogAction.ReadByAi,
                Note = (forceDocType is not null ? $"Read again as {type?.Name ?? forceDocType}." : "Read again by the AI.")
                       + (target.EditedAt is not null ? " Changes made by hand were replaced." : "")
                       + (changes.Count == 0 ? " Nothing changed." : ""),
                Changes = TransLogWebApp.Documents.DocumentChanges.ToJson(changes),
                CreatedAt = now,
            });

            doc.Id = target.Id;
            doc.DocIndex = target.DocIndex;
            doc.CreatedAt = target.CreatedAt;
            doc.MediaAnalysisId = target.MediaAnalysisId;
            // Part 10b: what the office decided stays: the driver and vehicle it gave, and a rejection.
            doc.DriverId = target.DriverId;
            doc.VehicleId = target.VehicleId;
            if (target.Status == ExtractedStatus.Rejected)
            {
                doc.Status = ExtractedStatus.Rejected;
                doc.RejectReason = target.RejectReason;
            }
            doc.UpdatedAt = now;
            db.Entry(target).CurrentValues.SetValues(doc);
            target.MediaAnalysis = analysis;
            db.DocumentLines.RemoveRange(target.Lines.ToList());
            foreach (var line in doc.Lines)
            {
                line.DocumentId = target.Id;
                db.DocumentLines.Add(line);
            }
        }
        else if (doc is not null)
        {
            doc.UpdatedAt = now;
            doc.MediaAnalysis = analysis;
            db.Documents.Add(doc);
            db.DocumentMedia.Add(new DocumentMedia
            {
                Document = doc,
                MediaId = m.Id,
                Seq = 0,
                Role = DocumentMediaRole.Cover,
                AddedBy = DocumentMediaBy.Ai,
                AddedAt = now,
            });
        }
        foreach (var r in readings)
        {
            r.MediaAnalysis = analysis;
            db.Readings.Add(r);
        }
        foreach (var a in answers)
        {
            a.MediaAnalysis = analysis;
            db.CheckAnswers.Add(a);
        }
        await db.SaveChangesAsync(ct);

        // Part 8a: also a photo already on the timeline goes back to Analysed, so the timeline places it again
        // with its new analysis (it rebuilds from the photo's time).
        await db.Media.Where(x => x.Id == m.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, MediaStatus.Analysed), ct);
        await tx.CommitAsync(ct);
    }

    /// <summary>
    /// Maps the AI's document (logical field names) onto the slots of the type's definition. Fields the definition
    /// does not know, values that cannot be read, "extra" and the document's flags go to ExtraJson.
    /// </summary>
    private async Task<Document> BuildDocumentAsync(Media m, DocumentType type, DocTypeDefinition def, JsonObject src, CancellationToken ct)
    {
        var doc = new Document
        {
            MediaId = m.Id,
            CompanyId = m.CompanyId,
            DocIndex = 0,
            DocType = type.Key,
            DocumentTypeId = type.Id,
            DefinitionVersion = type.Version,
            VehicleId = m.VehicleId,
            DriverId = m.DriverId,
            Status = ExtractedStatus.Extracted,
            Confidence = DocumentSlots.Double(src["confidence"]),
            CreatedAt = DateTime.UtcNow,
        };
        var reasons = new List<string>();
        var unknown = new JsonObject();
        var unread = new JsonObject();
        var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (src["fields"] is JsonObject fields)
        {
            foreach (var (name, value) in fields)
            {
                if (value is null)
                    continue;
                var field = def.Fields.FirstOrDefault(f => string.Equals(f.Name, name, StringComparison.OrdinalIgnoreCase));
                if (field is null)
                {
                    unknown[name] = value.DeepClone();
                    continue;
                }
                if (DocumentSlots.Set(doc, field.Slot, value))
                    found.Add(field.Name);
                else if (DocumentSlots.Text(value) is not null)
                {
                    unread[field.Name] = value.DeepClone();
                    reasons.Add($"{field.Name} could not be read ({DocumentSlots.Cut(DocumentSlots.Text(value), 40)}).");
                }
            }
        }

        foreach (var f in def.Fields.Where(f => f.Required && !found.Contains(f.Name)))
            reasons.Add($"Needed field {f.Name} not found.");
        foreach (var flag in Strings(src["flags"]))
            reasons.Add("AI: " + flag);

        if (def.Date is string dateField && def.Fields.FirstOrDefault(f => string.Equals(f.Name, dateField, StringComparison.OrdinalIgnoreCase)) is { } df)
            doc.DocDate = DocumentSlots.Get(doc, df.Slot) as DateTime?;

        // Lines: one per product or item; empty template lines are skipped.
        if (src["lines"] is JsonArray lines)
        {
            var no = 0;
            foreach (var l in lines.OfType<JsonObject>())
            {
                var line = new DocumentLine
                {
                    Description = DocumentSlots.Cut(DocumentSlots.Text(l["description"]), 300),
                    Code = DocumentSlots.Cut(DocumentSlots.Text(l["code"]), 60),
                    Qty = Round(DocumentSlots.Decimal(l["qty"]), 3),
                    Unit = DocumentSlots.Cut(DocumentSlots.Text(l["unit"]), 20),
                    UnitPrice = Round(DocumentSlots.Decimal(l["unitPrice"]), 4),
                    Discount = Round(DocumentSlots.Decimal(l["discount"]), 2),
                    Vat = Round(DocumentSlots.Decimal(l["vat"]), 2),
                    LineTotal = Round(DocumentSlots.Decimal(l["lineTotal"]), 2),
                    Category = DocumentSlots.Cut(DocumentSlots.Text(l["category"]), 60),
                    Note = DocumentSlots.Cut(DocumentSlots.Text(l["note"]), 1000),
                };
                if (line.Description is null && line.Code is null && (line.Qty ?? 0) == 0 && (line.LineTotal ?? 0) == 0)
                    continue;
                var other = new JsonObject();
                foreach (var (k, v) in l)
                {
                    if (v is not null && k is not ("description" or "code" or "qty" or "unit" or "unitPrice" or "discount" or "vat" or "lineTotal" or "category" or "note"))
                        other[k] = v.DeepClone();
                }
                line.ExtraJson = other.Count == 0 ? null : other.ToJsonString();
                line.LineNo = ++no;
                if (line.Category is string cat && def.LineCategories.Count > 0 &&
                    !def.LineCategories.Contains(cat, StringComparer.OrdinalIgnoreCase))
                    reasons.Add($"Line {line.LineNo}: category {cat} is not in the list.");
                doc.Lines.Add(line);
            }
        }

        // Possible duplicate: another document of the company with the same values in the type's "duplicate" fields.
        if (await DuplicateOfAsync(db, doc, type, def, ct) is long dupId)
            reasons.Add($"Possible duplicate of document {dupId}.");

        var extra = new JsonObject();
        if (src["extra"] is JsonObject x && x.Count > 0)
            extra["extra"] = x.DeepClone();
        if (unknown.Count > 0)
            extra["unknownFields"] = unknown;
        if (unread.Count > 0)
            extra["unreadFields"] = unread;
        if (src["flags"] is JsonArray flags && flags.Count > 0)
            extra["flags"] = flags.DeepClone();
        doc.ExtraJson = extra.Count == 0 ? null : extra.ToJsonString();
        doc.NeedsReview = reasons.Count > 0;
        doc.ReviewReasons = reasons.Count == 0 ? null : DocumentSlots.Cut(string.Join("\n", reasons), 1000);
        return doc;
    }

    /// <summary>The id of an earlier document that matches on all the type's "duplicate" fields, or null.</summary>
    /// <remarks>Part 10b: also used by the office editor after a save.</remarks>
    public static async Task<long?> DuplicateOfAsync(AppDbContext db, Document doc, DocumentType type, DocTypeDefinition def, CancellationToken ct)
    {
        var names = DuplicateFields(type.Definition);
        var slots = names
            .Select(n => def.Fields.FirstOrDefault(f => string.Equals(f.Name, n, StringComparison.OrdinalIgnoreCase))?.Slot)
            .Where(s => s is not null).Select(s => s!).ToList();
        if (slots.Count == 0 || slots.Any(s => DocumentSlots.Get(doc, s) is null))
            return null;

        // Candidates: same company and type, around the same date (or recent when there is none).
        var q = db.Documents.AsNoTracking().Where(d => d.CompanyId == doc.CompanyId && d.DocType == doc.DocType && d.MediaId != doc.MediaId && d.Id != doc.Id);
        if (doc.DocDate is DateTime day)
            q = q.Where(d => d.DocDate >= day.AddDays(-2) && d.DocDate <= day.AddDays(2));
        else
            q = q.Where(d => d.CreatedAt >= DateTime.UtcNow.AddDays(-90));
        var candidates = await q.OrderByDescending(d => d.Id).Take(500).ToListAsync(ct);
        return candidates.FirstOrDefault(c => slots.All(s => Equals(DocumentSlots.Get(c, s), DocumentSlots.Get(doc, s))))?.Id;
    }

    /// <summary>The "duplicate" list of a definition (field names).</summary>
    private static List<string> DuplicateFields(string definition)
    {
        try
        {
            var node = JsonNode.Parse(definition, documentOptions: new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            return Strings(node?["duplicate"]);
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private static List<string> Strings(JsonNode? node) =>
        node is JsonArray list ? list.Select(DocumentSlots.Text).Where(s => s is not null).Select(s => s!).ToList() : [];

    private static decimal? Round(decimal? n, int places) => n is decimal v ? Math.Round(v, places, MidpointRounding.AwayFromZero) : null;
}
