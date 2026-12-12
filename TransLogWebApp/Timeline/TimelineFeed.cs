using Microsoft.EntityFrameworkCore;
using TransLogWebApp.Ai;
using TransLogWebApp.Data;
using TransLogWebApp.Places;

namespace TransLogWebApp.Timeline;

/// <summary>Part 8c: one media item on an event card.</summary>
public sealed record FeedItem(
    long MediaId, int DriverId, MediaKind Kind, MarkerType? Marker, bool HasFile, bool HasThumb, DateTime At,
    string? Text, string? Pick, string? Summary, MatchMethod Method, double? Confidence)
{
    /// <summary>Documents read from this photo (usually one).</summary>
    public List<FeedDocument> Documents { get; init; } = [];

    /// <summary>Readings from this photo (odometer, fuel gauge …).</summary>
    public List<(string Type, string Value)> Readings { get; init; } = [];

    /// <summary>Company checks the AI answered No or Unclear (office only).</summary>
    public List<(string Question, CheckResult Answer)> FailedChecks { get; init; } = [];
}

/// <summary>Part 8c: a document on an event card: its type, its fields (by the type's definition) and its lines.</summary>
public sealed record FeedDocument(string TypeName, bool NeedsReview, List<(string Name, string Value)> Fields, List<DocumentLine> Lines)
{
    /// <summary>Part 10a: for the link to the document page.</summary>
    public long Id { get; init; }
}

/// <summary>Part 9a: one company check on an event card.</summary>
public sealed record FeedCheck(
    long Id, string Label, CheckKind Kind, EventCheckStatus Status, string? Detail, EventCheckOffice Office, string? OfficeNote,
    string? OfficeBy, DateTime? OfficeAt)
{
    /// <summary>Counts as done: met by a photo, or marked done or not needed by the office.</summary>
    public bool IsDone => Status == EventCheckStatus.Met || Office != EventCheckOffice.None;
}

/// <summary>Part 8c: one event card.</summary>
public sealed record FeedEvent(
    long Id, int VehicleId, string Vehicle, int DriverId, string Driver, int EventTypeId, string Type, string Group,
    int GroupId, bool IsMoment, EventStatus Status, DateTime? StartAt, TimeSource StartSource, DateTime? EndAt,
    TimeSource EndSource, DateTime FirstAt, DateTime LastAt, string? Place, double? Lat, double? Lng, string? ReviewReason,
    bool IsLocked, DateTime? ConfirmedAt, string? ConfirmedBy, List<FeedItem> Items)
{
    /// <summary>When it started (the real start, else its first item).</summary>
    public DateTime From => StartAt ?? FirstAt;

    /// <summary>When it ended (the real end, else its last item).</summary>
    public DateTime To => EndAt ?? LastAt;

    /// <summary>Odometer km: lowest and highest reading on the event's photos.</summary>
    public decimal? OdoMin { get; init; }

    public decimal? OdoMax { get; init; }

    /// <summary>Part 9a: the company checks on this event (the checklist).</summary>
    public List<FeedCheck> Checks { get; init; } = [];

    /// <summary>Part 12a: for a bare Stop or Unknown, "Refuel 92%" when the place's confirmed history points strongly at one type.</summary>
    public string? Likely { get; init; }

    /// <summary>Part 12a: the history behind <see cref="Likely"/>, for its tooltip.</summary>
    public string? LikelyWhy { get; init; }
}

/// <summary>Part 8c: the card between two events of the same vehicle: time, distance and average speed.</summary>
public sealed record FeedGap(TimeSpan Time, double? Km, string? KmSource)
{
    public double? Kmh => Km is double km && Time.TotalHours >= 0.05 ? km / Time.TotalHours : null;
}

/// <summary>Part 8c: one batch of the feed. Gaps[i] sits below Events[i] (between it and the next older one, which may be
/// the first of the next batch). Null = no card (another vehicle, or the end).</summary>
public sealed record FeedBatch(List<FeedEvent> Events, List<FeedGap?> Gaps, string? NextCursor, bool ShowGaps);

/// <summary>Part 8c: what to show.</summary>
public sealed record FeedQuery(int CompanyId, int? VehicleId, int? DriverId, bool ReviewOnly, string? Cursor, DateOnly? Day,
    bool ForDriver = false, bool MissingOnly = false);

/// <summary>
/// Part 8c: loads the timeline feed, newest event first, in batches of <see cref="BatchSize"/>. The batch fetches one event
/// more than it shows, so the card between the last event shown and the first of the next batch can be worked out.
/// The cursor is the first event of the next batch (its start, else first item time, in ticks, and its id).
/// </summary>
public class TimelineFeed(AppDbContext db)
{
    public const int BatchSize = 20;

    /// <summary>Metres. GPS-log positions less accurate than this are left out of distances.</summary>
    private const double MaxFixAccuracy = 200;

    /// <summary>Most GPS-log positions used for one gap.</summary>
    private const int MaxFixesPerGap = 5000;

    /// <summary>Km. An odometer difference above this is a misread, not a trip.</summary>
    private const decimal MaxOdoKm = 3000;

    public async Task<FeedBatch> LoadAsync(FeedQuery q, CancellationToken ct)
    {
        var events = db.Events.AsNoTracking().Where(e => e.CompanyId == q.CompanyId);
        if (q.VehicleId is int vehicleId)
            events = events.Where(e => e.VehicleId == vehicleId);
        if (q.DriverId is int driverId)
            events = events.Where(e => e.DriverId == driverId);
        if (q.ReviewOnly)
            events = events.Where(e => e.Status == EventStatus.Review);
        if (q.MissingOnly)
            events = events.Where(e => e.ChecksMissing > 0);

        if (ParseCursor(q.Cursor) is { } cursor)
        {
            var at = cursor.At;
            var id = cursor.Id;
            events = events.Where(e => (e.StartAt ?? e.FirstAt) < at || ((e.StartAt ?? e.FirstAt) == at && e.Id <= id));
        }
        else if (q.Day is DateOnly day)
        {
            var end = Sast.DayStartUtc(day.AddDays(1));
            events = events.Where(e => (e.StartAt ?? e.FirstAt) < end);
        }

        var rows = await events
            // 8c1: by when it started (the office may set a start far from its photos' time), else its first photo.
            .OrderByDescending(e => e.StartAt ?? e.FirstAt).ThenByDescending(e => e.Id)
            .Take(BatchSize + 1)
            .Select(e => new
            {
                e.Id,
                e.VehicleId,
                Vehicle = e.Vehicle!.RegistrationNo,
                e.DriverId,
                Driver = e.Driver!.FullName,
                e.EventTypeId,
                Type = e.EventType!.Name,
                TypeCode = e.EventType!.Code,
                Group = e.EventType!.Group!.Name,
                e.EventType!.GroupId,
                e.EventType!.IsMoment,
                e.Status,
                e.StartAt,
                e.StartSource,
                e.EndAt,
                e.EndSource,
                e.FirstAt,
                e.LastAt,
                e.PlaceText,
                e.CentreLat,
                e.CentreLng,
                e.ReviewReason,
                e.IsLocked,
                e.ConfirmedAt,
                ConfirmedBy = db.Users.Where(u => u.Id == e.ConfirmedByUserId).Select(u => u.FullName).FirstOrDefault(),
                Items = e.Media.Select(l => new
                {
                    l.MediaId,
                    l.Method,
                    l.Confidence,
                    l.Media!.DriverId,
                    l.Media!.Kind,
                    l.Media!.MarkerType,
                    HasFile = l.Media!.FilePath != null,
                    HasThumb = l.Media!.ThumbPath != null,
                    At = l.Media!.TimelineAt ?? l.Media!.CapturedAt,
                    l.Media!.ContextText,
                    l.Media!.QuickPickText,
                }).ToList(),
            })
            .ToListAsync(ct);

        var more = rows.Count > BatchSize;
        var shown = rows.Take(BatchSize).ToList();

        // AI results for every item shown (and the extra event, for its odometer).
        var mediaIds = rows.SelectMany(r => r.Items.Select(i => i.MediaId)).Distinct().ToList();
        var analyses = await db.MediaAnalyses.AsNoTracking()
                .Where(a => mediaIds.Contains(a.MediaId) && a.IsCurrent)
                .Select(a => new { a.Id, a.MediaId, a.Summary })
                .ToListAsync(ct);
        var analysisIds = analyses.Select(a => a.Id).ToList();
        var docs = await db.Documents.AsNoTracking().Include(d => d.Lines)
                .Where(d => analysisIds.Contains(d.MediaAnalysisId))
                .OrderBy(d => d.DocIndex)
                .ToListAsync(ct);
        var readings = await db.Readings.AsNoTracking()
                .Where(r => analysisIds.Contains(r.MediaAnalysisId))
                .OrderBy(r => r.Seq)
                .ToListAsync(ct);
        var forDriver = q.ForDriver;
        var checks = await db.CheckAnswers.AsNoTracking()
                .Where(c => !forDriver && analysisIds.Contains(c.MediaAnalysisId) && c.Answer != CheckResult.Yes)
                .OrderBy(c => c.Id)
                .ToListAsync(ct);

        // Part 9a: the checklist of every event shown.
        var eventIds = rows.Select(r => r.Id).ToList();
        var eventChecks = await db.EventChecks.AsNoTracking()
                .Where(c => eventIds.Contains(c.EventId))
                .Select(c => new
                {
                    c.Id,
                    c.EventId,
                    c.CompanyCheck!.Question,
                    c.CompanyCheck!.Kind,
                    c.CompanyCheckId,
                    c.Status,
                    c.Detail,
                    c.Office,
                    c.OfficeNote,
                    OfficeBy = db.Users.Where(u => u.Id == c.OfficeByUserId).Select(u => u.FullName).FirstOrDefault(),
                    c.OfficeAt,
                })
                .ToListAsync(ct);
        var checksByEvent = eventChecks.GroupBy(c => c.EventId).ToDictionary(g => g.Key, g => g
            // Event checks first, then photo questions; in the order they were made.
            .OrderBy(c => c.Kind == CheckKind.PhotoQuestion ? 1 : 0).ThenBy(c => c.CompanyCheckId)
            .Select(c => new FeedCheck(c.Id, c.Question, c.Kind, c.Status, c.Detail, c.Office,
                forDriver ? null : c.OfficeNote, forDriver ? null : c.OfficeBy, c.OfficeAt))
            .ToList());

        var typeIds = docs.Where(d => d.DocumentTypeId != null).Select(d => d.DocumentTypeId!.Value).Distinct().ToList();
        var docTypes = await db.DocumentTypes.AsNoTracking().Where(t => typeIds.Contains(t.Id)).ToDictionaryAsync(t => t.Id, ct);
        var definitions = docTypes.ToDictionary(kv => kv.Key, kv => DocTypeDefinitions.Parse(kv.Value.Definition, out _));

        var analysisByMedia = analyses.GroupBy(a => a.MediaId).ToDictionary(g => g.Key, g => g.OrderByDescending(a => a.Id).First());
        var docsByAnalysis = docs.GroupBy(d => d.MediaAnalysisId).ToDictionary(g => g.Key, g => g.ToList());
        var readingsByAnalysis = readings.GroupBy(r => r.MediaAnalysisId).ToDictionary(g => g.Key, g => g.ToList());
        var checksByAnalysis = checks.GroupBy(c => c.MediaAnalysisId).ToDictionary(g => g.Key, g => g.ToList());

        FeedDocument ToDoc(Document d)
        {
            var fields = new List<(string, string)>();
            var name = d.DocType;
            if (d.DocumentTypeId is int typeId && docTypes.TryGetValue(typeId, out var type))
            {
                name = type.Name;
                foreach (var f in definitions[typeId]?.Fields ?? new List<DocField>())
                {
                    if (DocumentSlots.Show(DocumentSlots.Get(d, f.Slot)) is string value)
                        fields.Add((f.Name, value));
                }
            }
            return new FeedDocument(name, d.NeedsReview, fields, d.Lines.OrderBy(l => l.LineNo).ToList()) { Id = d.Id };
        }

        // Part 12a: a bare Stop or Unknown in the office feed gets the place's likely type (from confirmed history).
        var heatSettings = !q.ForDriver && rows.Any(r => IsBare(r.TypeCode) && r.CentreLat is not null)
            ? await PlaceHeat.SettingsAsync(db)
            : ((int, int, double)?)null;

        var list = new List<FeedEvent>();
        foreach (var r in rows)
        {
            string? likely = null, likelyWhy = null;
            if (heatSettings is { } hs && IsBare(r.TypeCode) && r.CentreLat is double hLat && r.CentreLng is double hLng)
            {
                var heat = await PlaceHeat.LookupAsync(db, hLat, hLng, hs, ct);
                if (PlaceHeat.Suggest(heat, hs.Item3) is HeatType top)
                {
                    likely = $"{top.Name} {Math.Round(100 * heat.TopShare):0}%";
                    likelyWhy = $"Confirmed events within {heat.RadiusMetres} m: {PlaceHeat.Breakdown(heat)}";
                }
            }

            var items = new List<FeedItem>();
            decimal? odoMin = null, odoMax = null;
            foreach (var i in r.Items.OrderBy(i => i.At).ThenBy(i => i.MediaId))
            {
                // A driver sees only his own items (another driver's photo would not open for him anyway).
                var hide = q.ForDriver && q.DriverId is int me && i.DriverId != me;
                var a = analysisByMedia.GetValueOrDefault(i.MediaId);
                var itemDocs = a is not null && docsByAnalysis.TryGetValue(a.Id, out var ds) ? ds : new List<Document>();
                var itemReadings = a is not null && readingsByAnalysis.TryGetValue(a.Id, out var rs) ? rs : new List<Reading>();
                var itemChecks = a is not null && checksByAnalysis.TryGetValue(a.Id, out var cs) ? cs : new List<CheckAnswer>();

                foreach (var odo in itemReadings.Where(x => IsOdometer(x.ReadingType) && x.Value is not null))
                {
                    if (odoMin is null || odo.Value < odoMin)
                        odoMin = odo.Value;
                    if (odoMax is null || odo.Value > odoMax)
                        odoMax = odo.Value;
                }
                if (hide)
                    continue;

                items.Add(new FeedItem(i.MediaId, i.DriverId, i.Kind, i.MarkerType, i.HasFile, i.HasThumb, i.At,
                    i.ContextText, i.QuickPickText, a?.Summary, i.Method, i.Confidence)
                {
                    Documents = itemDocs.Select(ToDoc).ToList(),
                    Readings = itemReadings.Select(x => (ReadingName(x.ReadingType),
                        $"{x.Value?.ToString("#,##0.###", System.Globalization.CultureInfo.InvariantCulture).Replace(",", " ")} {x.Unit}".Trim())).ToList(),
                    FailedChecks = itemChecks.Select(c => (c.Question, c.Answer)).ToList(),
                });
            }

            list.Add(new FeedEvent(
                r.Id, r.VehicleId, r.Vehicle, r.DriverId, r.Driver, r.EventTypeId, r.Type, r.Group, r.GroupId, r.IsMoment,
                r.Status, r.StartAt, r.StartSource, r.EndAt, r.EndSource, r.FirstAt, r.LastAt, r.PlaceText, r.CentreLat,
                r.CentreLng, r.ReviewReason, r.IsLocked, r.ConfirmedAt, r.ConfirmedBy, items)
            {
                OdoMin = odoMin,
                OdoMax = odoMax,
                Checks = checksByEvent.GetValueOrDefault(r.Id) ?? new List<FeedCheck>(),
                Likely = likely,
                LikelyWhy = likelyWhy,
            });
        }

        // Cards between events: only when one vehicle or one driver is shown (a mixed feed jumps between trucks).
        var showGaps = (q.VehicleId is not null || q.DriverId is not null) && !q.ReviewOnly && !q.MissingOnly;
        var gaps = new List<FeedGap?>();
        for (var i = 0; i < Math.Min(list.Count, BatchSize); i++)
        {
            if (!showGaps || i + 1 >= list.Count || list[i + 1].VehicleId != list[i].VehicleId)
            {
                gaps.Add(null);
                continue;
            }
            gaps.Add(await GapAsync(list[i + 1], list[i], ct));
        }

        var shownEvents = list.Take(BatchSize).ToList();
        var next = more ? Cursor(list[BatchSize].From, list[BatchSize].Id) : null;
        return new FeedBatch(shownEvents, gaps, next, showGaps);
    }

    /// <summary>Time, distance and speed from the older event to the newer one. Odometer when both have one, else the GPS log.</summary>
    private async Task<FeedGap> GapAsync(FeedEvent older, FeedEvent newer, CancellationToken ct)
    {
        var from = older.To;
        var to = newer.From;
        var time = to > from ? to - from : TimeSpan.Zero;

        if (older.OdoMax is decimal a && newer.OdoMin is decimal b && b >= a && b - a <= MaxOdoKm)
            return new FeedGap(time, (double)(b - a), "odometer");

        if (to <= from)
            return new FeedGap(time, null, null);

        var fixes = await db.GpsFixes.AsNoTracking()
            .Where(f => f.VehicleId == older.VehicleId && f.RecordedAt >= from && f.RecordedAt <= to)
            .OrderBy(f => f.RecordedAt)
            .Take(MaxFixesPerGap)
            .Select(f => new { f.Lat, f.Lng, f.Accuracy })
            .ToListAsync(ct);

        double metres = 0;
        double? lastLat = null, lastLng = null;
        var used = 0;
        foreach (var f in fixes)
        {
            if (f.Accuracy is > MaxFixAccuracy)
                continue;
            used++;
            if (lastLat is double la && lastLng is double ln)
            {
                var step = Geo.Metres(la, ln, f.Lat, f.Lng);
                // Small steps are GPS drift while standing: they wait until the truck has really moved.
                if (step < Math.Max(30, f.Accuracy ?? 0))
                    continue;
                metres += step;
            }
            lastLat = f.Lat;
            lastLng = f.Lng;
        }
        return used >= 2 ? new FeedGap(time, metres / 1000, "GPS") : new FeedGap(time, null, null);
    }

    private static bool IsOdometer(string? type) => string.Equals(type?.Trim(), "odometer", StringComparison.OrdinalIgnoreCase);

    private static string ReadingName(string? type) => (type ?? "").Trim().ToLowerInvariant() switch
    {
        "odometer" => "Odometer",
        "trip" => "Trip",
        "enginehours" => "Engine hours",
        "hubometer" => "Hubometer",
        "fuelgauge" => "Fuel gauge",
        var other => other.Length == 0 ? "Reading" : char.ToUpperInvariant(other[0]) + other[1..],
    };

    public static string Cursor(DateTime firstAt, long id) => $"{firstAt.Ticks}-{id}";

    public static (DateTime At, long Id)? ParseCursor(string? cursor)
    {
        var parts = (cursor ?? "").Split('-');
        return parts.Length == 2 && long.TryParse(parts[0], out var ticks) && long.TryParse(parts[1], out var id) &&
               ticks > 0 && ticks <= DateTime.MaxValue.Ticks
            ? (new DateTime(ticks, DateTimeKind.Utc), id)
            : null;
    }

    /// <summary>Part 12a: an event with nothing that says what it was.</summary>
    private static bool IsBare(string code) =>
        string.Equals(code, "Stop", StringComparison.OrdinalIgnoreCase) || string.Equals(code, "Unknown", StringComparison.OrdinalIgnoreCase);
}
