using Microsoft.EntityFrameworkCore;
using TransLogWebApp.Data;

namespace TransLogWebApp.Timeline;

/// <summary>
/// Part 9a: works out the company checks on events, from what is in each event:
/// - a photo question for the event's type: met when any photo of the event answered Yes;
/// - a photo question for a document type: shown on every event holding that document, met when the document's photo
///   answered Yes;
/// - "has a document / reading / photo / video": met when the event holds one (a video counts when the same truck
///   recorded one during the event, because videos are not on the timeline yet).
/// Not met: Waiting while the event is open, Missing once it is over. Unclear (amber) counts as not met until the office
/// decides. The office's "done" / "not needed" marks are kept as they are.
/// The timeline worker runs it for every event changed since it was last checked (Event.ChecksAt older than UpdatedAt).
/// </summary>
public class EventChecker(AppDbContext db)
{
    private sealed record It(long EventId, long MediaId, MediaKind Kind, DateTime At);

    private readonly record struct Outcome(EventCheckStatus Status, long? By, string? Detail);

    private static readonly Outcome NotYet = new(EventCheckStatus.Waiting, null, null);

    public const int PerLook = 200;

    /// <summary>A video this long before the event's start or after its end still counts for it.</summary>
    public static readonly TimeSpan VideoSlack = TimeSpan.FromMinutes(15);

    /// <summary>How far back a changed check list makes events be checked again.</summary>
    public static readonly TimeSpan RecheckBack = TimeSpan.FromDays(30);

    /// <summary>Checks the events that changed since they were last checked. Returns how many were checked.</summary>
    public async Task<int> RunAsync(CancellationToken ct)
    {
        var ids = await db.Events.AsNoTracking()
            .Where(e => e.ChecksAt == null || e.ChecksAt < e.UpdatedAt)
            .OrderBy(e => e.UpdatedAt)
            .Select(e => e.Id)
            .Take(PerLook)
            .ToListAsync(ct);
        if (ids.Count > 0)
            await CheckAsync(ids, ct);
        return ids.Count;
    }

    /// <summary>A company's checks changed: its events of the last 30 days are checked again.</summary>
    public static Task RecheckCompanyAsync(AppDbContext db, int companyId)
    {
        var from = DateTime.UtcNow - RecheckBack;
        return db.Events.Where(e => e.CompanyId == companyId && e.LastAt >= from)
            .ExecuteUpdateAsync(s => s.SetProperty(e => e.ChecksAt, (DateTime?)null));
    }

    public async Task CheckAsync(IReadOnlyCollection<long> eventIds, CancellationToken ct)
    {
        var events = await db.Events.Include(e => e.Checks)
            .Where(e => eventIds.Contains(e.Id))
            .ToListAsync(ct);
        if (events.Count == 0)
            return;

        var now = DateTime.UtcNow;
        var companyIds = events.Select(e => e.CompanyId).Distinct().ToList();
        var checks = await db.CompanyChecks.AsNoTracking()
            .Where(c => companyIds.Contains(c.CompanyId) && c.IsActive &&
                        (c.DocumentType == null || c.DocumentType.IsActive) &&
                        (c.EventType == null || c.EventType.IsActive))
            .OrderBy(c => c.Id)
            .ToListAsync(ct);

        // What is in the events: items, their current analysis, documents, readings and check answers.
        var ids = events.Select(e => e.Id).ToList();
        var items = await db.EventMedia.AsNoTracking()
            .Where(l => ids.Contains(l.EventId))
            .Select(l => new It(l.EventId, l.MediaId, l.Media!.Kind, l.Media!.TimelineAt ?? l.Media!.CapturedAt))
            .ToListAsync(ct);
        var mediaIds = items.Select(i => i.MediaId).Distinct().ToList();
        var analyses = await db.MediaAnalyses.AsNoTracking()
            .Where(a => mediaIds.Contains(a.MediaId) && a.IsCurrent)
            .Select(a => new { a.Id, a.MediaId })
            .ToListAsync(ct);
        var analysisIds = analyses.Select(a => a.Id).ToList();
        var mediaOf = analyses.GroupBy(a => a.Id).ToDictionary(g => g.Key, g => g.First().MediaId);

        var docs = await db.Documents.AsNoTracking()
            .Where(d => analysisIds.Contains(d.MediaAnalysisId) && d.DocumentTypeId != null)
            .Select(d => new { d.MediaAnalysisId, TypeId = d.DocumentTypeId!.Value })
            .ToListAsync(ct);
        var readings = await db.Readings.AsNoTracking()
            .Where(r => analysisIds.Contains(r.MediaAnalysisId))
            .OrderBy(r => r.Seq)
            .Select(r => new { r.MediaAnalysisId, r.ReadingType, r.Value, r.Unit })
            .ToListAsync(ct);
        var answers = await db.CheckAnswers.AsNoTracking()
            .Where(c => analysisIds.Contains(c.MediaAnalysisId))
            .Select(c => new { c.MediaAnalysisId, c.CompanyCheckId, c.Answer })
            .ToListAsync(ct);

        var docTypesByMedia = docs.GroupBy(d => mediaOf[d.MediaAnalysisId])
            .ToDictionary(g => g.Key, g => g.Select(d => d.TypeId).ToHashSet());
        var readingsByMedia = readings.GroupBy(r => mediaOf[r.MediaAnalysisId]).ToDictionary(g => g.Key, g => g.ToList());
        var answersByMedia = answers.GroupBy(a => mediaOf[a.MediaAnalysisId]).ToDictionary(g => g.Key, g => g.ToList());
        var itemsByEvent = items.GroupBy(i => i.EventId).ToDictionary(g => g.Key, g => g.OrderBy(i => i.At).ThenBy(i => i.MediaId).ToList());

        foreach (var e in events)
        {
            var mine = itemsByEvent.GetValueOrDefault(e.Id) ?? new List<It>();
            var eventDocTypes = mine.SelectMany(i => docTypesByMedia.GetValueOrDefault(i.MediaId) ?? new HashSet<int>()).ToHashSet();
            var open = e.Status == EventStatus.Open;

            // The checks that apply: everything for its event type, plus photo questions of the documents it holds.
            var apply = checks.Where(c => c.CompanyId == e.CompanyId &&
                                          (c.EventTypeId == e.EventTypeId ||
                                           (c.Kind == CheckKind.PhotoQuestion && c.DocumentTypeId is int dt && eventDocTypes.Contains(dt))))
                .ToList();

            foreach (var c in apply)
            {
                Outcome result;
                if (c.Kind == CheckKind.HasMedia && c.NeedMediaKind == MediaKind.Video)
                    result = await VideoAsync(e, ct);
                else
                    result = c.Kind switch
                    {
                        CheckKind.PhotoQuestion => Question(c),
                        CheckKind.HasDocument => FirstItem(i => c.NeedDocumentTypeId is int need &&
                                                                (docTypesByMedia.GetValueOrDefault(i.MediaId)?.Contains(need) ?? false)),
                        CheckKind.HasReading => ReadingOf(c),
                        _ => FirstItem(i => i.Kind == MediaKind.Photo),
                    };
                var status = result.Status;
                if (status == EventCheckStatus.Waiting && !open)
                    status = EventCheckStatus.Missing;

                var row = e.Checks.FirstOrDefault(r => r.CompanyCheckId == c.Id);
                if (row is null)
                {
                    row = new EventCheck { CompanyCheckId = c.Id };
                    e.Checks.Add(row);
                }
                row.Status = status;
                row.MetByMediaId = result.By;
                row.Detail = result.Detail is string detail ? Cut(detail, EventCheck.MaxDetail) : null;
                row.CheckedAt = now;
            }

            // Checks that no longer apply go, unless the office marked them.
            var keep = apply.Select(c => c.Id).ToHashSet();
            foreach (var row in e.Checks.Where(r => !keep.Contains(r.CompanyCheckId) && r.Office == EventCheckOffice.None).ToList())
            {
                e.Checks.Remove(row);
                db.EventChecks.Remove(row);
            }

            e.ChecksMissing = e.Checks.Count(r => r.IsOpen);
            e.ChecksAt = now;

            Outcome Met(It item, string? detail = null) =>
                new(EventCheckStatus.Met, item.MediaId, detail ?? $"photo {TimelineText.Time(item.At)}");

            Outcome FirstItem(Func<It, bool> match)
            {
                foreach (var i in mine)
                {
                    if (match(i))
                        return Met(i);
                }
                return NotYet;
            }

            Outcome Question(CompanyCheck c)
            {
                It? unclear = null;
                foreach (var i in mine)
                {
                    // A document type's question counts only on the photos holding that document.
                    if (c.DocumentTypeId is int dt && !(docTypesByMedia.GetValueOrDefault(i.MediaId)?.Contains(dt) ?? false))
                        continue;
                    var answer = answersByMedia.GetValueOrDefault(i.MediaId)?.FirstOrDefault(a => a.CompanyCheckId == c.Id);
                    if (answer?.Answer == CheckResult.Yes)
                        return Met(i);
                    if (answer?.Answer == CheckResult.Unclear)
                        unclear ??= i;
                }
                return unclear is It u ? new Outcome(EventCheckStatus.Unclear, u.MediaId, $"photo {TimelineText.Time(u.At)}") : NotYet;
            }

            Outcome ReadingOf(CompanyCheck c)
            {
                foreach (var i in mine)
                {
                    var r = readingsByMedia.GetValueOrDefault(i.MediaId)?
                        .FirstOrDefault(x => string.Equals(x.ReadingType?.Trim(), c.NeedReadingType, StringComparison.OrdinalIgnoreCase));
                    if (r is null)
                        continue;
                    var value = r.Value is decimal v
                        ? $"{v.ToString("#,##0.###", System.Globalization.CultureInfo.InvariantCulture).Replace(",", " ")} {r.Unit}".Trim()
                        : null;
                    return Met(i, value);
                }
                return NotYet;
            }
        }

        await db.SaveChangesAsync(ct);
    }

    /// <summary>A video the same truck recorded during the event (videos are not placed on the timeline yet).</summary>
    private async Task<Outcome> VideoAsync(Event e, CancellationToken ct)
    {
        var from = (e.StartAt ?? e.FirstAt) - VideoSlack;
        var to = (e.EndAt ?? (e.Status == EventStatus.Open ? DateTime.UtcNow : e.LastAt)) + VideoSlack;
        var video = await db.Media.AsNoTracking()
            .Where(m => m.VehicleId == e.VehicleId && m.Kind == MediaKind.Video && m.CapturedAt >= from && m.CapturedAt <= to)
            .OrderBy(m => m.CapturedAt)
            .Select(m => new { m.Id, m.CapturedAt })
            .FirstOrDefaultAsync(ct);
        return video is null ? NotYet : new Outcome(EventCheckStatus.Met, video.Id, $"video {TimelineText.Time(video.CapturedAt)}");
    }

    private static string Cut(string text, int max) => text.Length <= max ? text : text[..max];
}
