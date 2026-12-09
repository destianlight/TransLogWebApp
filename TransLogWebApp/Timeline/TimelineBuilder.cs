using Microsoft.EntityFrameworkCore;
using TransLogWebApp.Ai;
using TransLogWebApp.Data;

namespace TransLogWebApp.Timeline;

/// <summary>
/// Part 8a: puts analysed media items on their vehicle's timeline, one vehicle at a time, in time order.
///
/// Rules (see "TransLog Events Plan"):
/// - Same type, or no type, and within distance of the open event: joins it.
/// - A Stop or Unknown open event and a typed item nearby: joins it and the event becomes that type.
/// - A different type: the open event ends and a new one starts.
/// - Far away (both have GPS): the open event ends (when the GPS log shows the truck left) and a new one starts.
/// - No GPS: the type decides.
/// - Unclear items go to the AI (event.match, part 8b): a document whose own time is far from when it was photographed,
///   a typed photo with no GPS while an event of another type is open, and a photo whose event hint is weak. The AI
///   answers attach / new / unsure; unsure or a low confidence makes a Review event for the office. While the AI is off,
///   paused or failing, the vehicle waits (after 3 failed tries the item goes to Review).
/// - Moments (Toll Gate …) are events of their own with one time.
/// - Markers: Stop starts a Stop event, On my way ends the open one, a vehicle or trailer change starts a change event,
///   a driver leaving ends the open event.
///
/// An item waits while an older photo of the same vehicle is still in the AI queue. An item older than the vehicle's
/// last placed item (or analysed again) rebuilds the timeline from its time. Events the office locked are left alone.
/// </summary>
public class TimelineBuilder(AppDbContext db, EventMatcher matcher, AiQueueState aiState, TimelineState state, ILogger<TimelineBuilder> log)
{
    /// <summary>Part 8b: failed event.match tries before the item goes to Review.</summary>
    public const int MaxMatchTries = 3;

    /// <summary>Most items placed in one look.</summary>
    public const int PerLook = 300;

    private const int VehiclesPerLook = 200;
    private const int BatchPerVehicle = 200;
    private const int RebuildsPerVehicle = 5;

    /// <summary>A document whose own time is further than this from when it was photographed is not placed by the rules.</summary>
    public static readonly TimeSpan DocTimeGap = TimeSpan.FromHours(2);

    /// <summary>How far back the GPS log is searched for when the truck arrived.</summary>
    public static readonly TimeSpan ArrivalLookBack = TimeSpan.FromHours(24);

    /// <summary>Metres. An item's own position with worse accuracy counts as no position.</summary>
    private const double MaxItemAccuracy = 500;

    /// <summary>Metres. GPS-log positions with worse accuracy are ignored for arrival and departure.</summary>
    private const double MaxFixAccuracy = 200;

    private sealed record Item(
        long MediaId, int CompanyId, int VehicleId, int DriverId, MediaKind Kind, MarkerType? Marker, string? Text,
        DateTime At, DateTime CapturedAt, double? Lat, double? Lng, string? Place, string? Hint, DateTime? DocTimeUtc,
        bool Linked, bool LinkedLocked, double? HintConfidence, string? HintSource, string? DocPlace, DateTime? TimelineAt,
        DateTime? LinkedFirstAt)
    {
        public bool HasPos => Lat is not null && Lng is not null;
    }

    private readonly Dictionary<string, EventType> _byCode = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<int, EventType> _byId = new();
    private EventType _stop = null!;
    private EventType _unknown = null!;
    private EventType _vehicleChange = null!;
    private EventType _trailerChange = null!;
    private int _cutoff = SettingKeys.DefaultDistanceCutoffMetres;
    private double _minConfidence = SettingKeys.DefaultMatchMinConfidence;
    private double _weakHint = SettingKeys.DefaultWeakHintConfidence;
    private bool _loaded;

    /// <summary>Part 8b: the time the item was placed at when it differs from its own (a late slip, a closed event).</summary>
    private DateTime? _placedAt;

    /// <summary>Part 8b: why the timeline waits (AI off, paused, failing), for the check page. Null = not waiting.</summary>
    public string? Waiting { get; private set; }

    private enum UnclearKind
    {
        LateDocument,
        NoGps,
        WeakHint,
    }

    /// <summary>Part 8b: why the rules cannot place an item. DocAt: the document's own time (UTC) for a late slip.</summary>
    private sealed record Unclear(UnclearKind Kind, string Why, DateTime? DocAt);

    /// <summary>Part 8b: the AI's answer, or (ReviewReason) why the item goes to the office without one.</summary>
    private sealed record AiOutcome(Unclear Unclear, MatchResult? Result, string? ReviewReason);

    // ---- The look ----

    /// <summary>Places what is waiting, then closes open events whose truck has left. Returns the items placed.</summary>
    public async Task<int> RunAsync(CancellationToken ct)
    {
        await LoadAsync(ct);
        Waiting = null;

        var vehicleIds = await db.Media.AsNoTracking()
            .Where(m => m.VehicleId != null && m.Status == MediaStatus.Analysed && (m.Kind == MediaKind.Photo || m.Kind == MediaKind.Marker))
            .Select(m => m.VehicleId!.Value)
            .Distinct()
            .Take(VehiclesPerLook)
            .ToListAsync(ct);

        var done = 0;
        foreach (var vehicleId in vehicleIds)
        {
            // One vehicle's trouble must not stop the others.
            try
            {
                done += await RunVehicleAsync(vehicleId, PerLook - done, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                db.ChangeTracker.Clear();
                LastError = $"Vehicle {vehicleId}: {ex.Message}";
                log.LogError(ex, "The timeline of vehicle {Vehicle} failed; it is tried again on the next look.", vehicleId);
            }
            if (done >= PerLook)
                break;
        }

        await CloseLeftEventsAsync(ct);
        return done;
    }

    /// <summary>The last vehicle that failed in this look, for the check page. Null = none.</summary>
    public string? LastError { get; private set; }

    /// <summary>"Rebuild timeline": throws away the vehicle's unlocked events and puts all its items back in the queue.</summary>
    public async Task RebuildVehicleAsync(int vehicleId, CancellationToken ct)
    {
        await LoadAsync(ct);
        await RebuildFromAsync(vehicleId, DateTime.MinValue, "Rebuild asked for by TransLog.", ct);
    }

    /// <summary>
    /// Part 8c: after the office unlocks an event, throws away the vehicle's unlocked events from that time on and puts
    /// their items back in the queue, so the timeline takes them back.
    /// </summary>
    public async Task RebuildVehicleFromAsync(int vehicleId, DateTime from, string why, CancellationToken ct)
    {
        await LoadAsync(ct);
        await RebuildFromAsync(vehicleId, from, why, ct);
    }

    private async Task LoadAsync(CancellationToken ct)
    {
        if (_loaded)
            return;
        var types = await db.EventTypes.AsNoTracking().ToListAsync(ct);
        foreach (var t in types)
        {
            _byId[t.Id] = t;
            if (t.IsActive)
                _byCode[t.Code] = t;
        }
        _stop = Need(types, "Stop");
        _unknown = Need(types, "Unknown");
        _vehicleChange = Need(types, "VehicleChange");
        _trailerChange = Need(types, "TrailerChange");
        _cutoff = await db.GetIntSettingAsync(SettingKeys.DistanceCutoffMetres, SettingKeys.DefaultDistanceCutoffMetres);
        _minConfidence = Math.Clamp(await db.GetDoubleSettingAsync(SettingKeys.MatchMinConfidence, SettingKeys.DefaultMatchMinConfidence), 0, 1);
        _weakHint = Math.Clamp(await db.GetDoubleSettingAsync(SettingKeys.WeakHintConfidence, SettingKeys.DefaultWeakHintConfidence), 0, 1);
        _loaded = true;
    }

    private static EventType Need(List<EventType> types, string code) =>
        types.FirstOrDefault(t => string.Equals(t.Code, code, StringComparison.OrdinalIgnoreCase))
        ?? throw new InvalidOperationException($"Event type \"{code}\" is missing (System admin, Event types).");

    private async Task<int> RunVehicleAsync(int vehicleId, int max, CancellationToken ct)
    {
        var done = 0;
        var rebuilds = 0;
        while (done < max && !ct.IsCancellationRequested)
        {
            // Items wait while an older photo of this vehicle is still in the AI queue.
            var blockAt = await db.MediaJobs.AsNoTracking()
                .Where(j => j.JobType == MediaJobType.Analyse &&
                            (j.State == MediaJobState.Waiting || j.State == MediaJobState.Running) &&
                            j.Media!.VehicleId == vehicleId)
                .MinAsync(j => (DateTime?)j.CapturedAt, ct);

            var items = await LoadItemsAsync(vehicleId, ct);
            if (blockAt is DateTime block)
                items = items.Where(i => i.CapturedAt < block).ToList();
            if (items.Count == 0)
                break;

            var latest = await db.Events.AsNoTracking()
                .Where(e => e.VehicleId == vehicleId && !e.IsLocked)
                .MaxAsync(e => (DateTime?)e.LastAt, ct);

            var again = false;
            foreach (var item in items)
            {
                if (done >= max || ct.IsCancellationRequested)
                    break;

                if (item.LinkedLocked)
                {
                    // In an event the office corrected: stays where it is.
                    await FinishAsync(item, EventLogAction.Skip, "In an event the office locked.", ct);
                    done++;
                    continue;
                }

                if (item.Linked || (latest is DateTime last && item.At < last))
                {
                    if (rebuilds >= RebuildsPerVehicle)
                        return done; // enough for one look
                    var why = item.Linked
                        ? $"Media {item.MediaId} was analysed again."
                        : $"Media {item.MediaId} arrived late ({Sa(item.At)}).";
                    // Part 8b: an item may sit earlier than its own time (a late slip in a past event): rebuild from there.
                    var from = item.At;
                    if (item.Linked && item.TimelineAt is DateTime placedAt && placedAt < from)
                        from = placedAt;
                    if (item.Linked && item.LinkedFirstAt is DateTime eventFirst && eventFirst < from)
                        from = eventFirst;
                    await RebuildFromAsync(vehicleId, from, why, ct);
                    rebuilds++;
                    again = true;
                    break;
                }

                if (!await PlaceAsync(item, ct))
                    return done; // waits for the AI; the vehicle's later items wait behind it
                if (latest is null || item.At > latest)
                    latest = item.At;
                done++;
            }

            if (!again)
                break;
        }
        return done;
    }

    private async Task<List<Item>> LoadItemsAsync(int vehicleId, CancellationToken ct)
    {
        var rows = await db.Media.AsNoTracking()
            .Where(m => m.VehicleId == vehicleId && m.Status == MediaStatus.Analysed &&
                        (m.Kind == MediaKind.Photo || m.Kind == MediaKind.Marker))
            .OrderBy(m => m.CapturedAt).ThenBy(m => m.Id)
            .Take(BatchPerVehicle)
            .Select(m => new
            {
                m.Id,
                m.CompanyId,
                m.DriverId,
                m.Kind,
                m.Source,
                m.MarkerType,
                m.ContextText,
                m.CapturedAt,
                m.ExifTime,
                m.CapturedLat,
                m.CapturedLng,
                m.GpsAccuracy,
                m.ExifLat,
                m.ExifLng,
                Place = db.GpsFixAddresses
                    .Where(a => a.GpsFixId == m.CaptureGpsFixId && a.Status == GpsAddressStatus.Found)
                    .Select(a => a.Address).FirstOrDefault(),
                ExifPlace = db.GpsFixAddresses
                    .Where(a => a.GpsFixId == m.ExifGpsFixId && a.Status == GpsAddressStatus.Found)
                    .Select(a => a.Address).FirstOrDefault(),
                AnalysisKind = db.MediaAnalyses.Where(a => a.MediaId == m.Id && a.IsCurrent).Select(a => a.Kind).FirstOrDefault(),
                HintSource = db.MediaAnalyses.Where(a => a.MediaId == m.Id && a.IsCurrent).Select(a => a.TopEventHintSource).FirstOrDefault(),
                EventPlace = db.MediaAnalyses.Where(a => a.MediaId == m.Id && a.IsCurrent).Select(a => a.EventPlace).FirstOrDefault(),
                ResultJson = db.MediaAnalyses.Where(a => a.MediaId == m.Id && a.IsCurrent).Select(a => a.ResultJson).FirstOrDefault(),
                m.TimelineAt,
                LinkedFirstAt = db.EventMedia.Where(l => l.MediaId == m.Id).Select(l => (DateTime?)l.Event!.FirstAt).FirstOrDefault(),
                Hint = db.MediaAnalyses.Where(a => a.MediaId == m.Id && a.IsCurrent).Select(a => a.TopEventHint).FirstOrDefault(),
                DocTime = db.MediaAnalyses.Where(a => a.MediaId == m.Id && a.IsCurrent).Select(a => a.EventTime).FirstOrDefault(),
                Linked = db.EventMedia.Any(l => l.MediaId == m.Id),
                LinkedLocked = db.EventMedia.Any(l => l.MediaId == m.Id && l.Event!.IsLocked),
            })
            .ToListAsync(ct);

        return rows.Select(r =>
            {
                // A gallery photo is placed at its own time and position (where it was taken, not where it was sent).
                var gallery = r.Kind == MediaKind.Photo && r.Source == MediaSource.Gallery;
                var at = gallery && r.ExifTime is DateTime exif ? Utc(exif) : r.CapturedAt;
                double? lat, lng;
                string? place;
                if (gallery)
                {
                    lat = r.ExifLat;
                    lng = r.ExifLng;
                    place = r.ExifPlace;
                }
                else if (r.GpsAccuracy is null or <= MaxItemAccuracy)
                {
                    lat = r.CapturedLat;
                    lng = r.CapturedLng;
                    place = r.Place;
                }
                else
                {
                    lat = lng = null;
                    place = null;
                }
                if (lat is null || lng is null)
                    lat = lng = null;
                var docTime = r.AnalysisKind == "document" && r.DocTime is DateTime dt ? Utc(dt) : (DateTime?)null;
                var docPlace = r.AnalysisKind == "document" && !string.IsNullOrWhiteSpace(r.EventPlace) ? r.EventPlace.Trim() : null;
                return new Item(r.Id, r.CompanyId, vehicleId, r.DriverId, r.Kind, r.MarkerType, r.ContextText, at, r.CapturedAt,
                    lat, lng, place, r.Hint, docTime, r.Linked, r.LinkedLocked, HintConfidenceOf(r.ResultJson, r.Hint),
                    r.HintSource, docPlace, r.TimelineAt, r.LinkedFirstAt);
            })
            .OrderBy(i => i.At).ThenBy(i => i.MediaId)
            .ToList();
    }

    // ---- Placing one item ----

    /// <summary>Places one item. False = it waits for the AI (off, paused or failing); nothing was changed.</summary>
    private async Task<bool> PlaceAsync(Item item, CancellationToken ct)
    {
        _placedAt = null;

        // Part 8b: an unclear photo is asked about first, outside the transaction (an AI call can take a while).
        AiOutcome? ai = null;
        if (item.Kind == MediaKind.Photo && await UnclearAsync(item, ct) is Unclear unclear)
        {
            ai = await AskAiAsync(item, unclear, ct);
            if (ai is null)
                return false;
        }

        await using var tx = await db.Database.BeginTransactionAsync(ct);

        var open = await db.Events
            .Where(e => e.VehicleId == item.VehicleId && e.Status == EventStatus.Open && !e.IsLocked)
            .OrderByDescending(e => e.FirstAt)
            .FirstOrDefaultAsync(ct);

        if (item.Kind == MediaKind.Marker)
            await PlaceMarkerAsync(item, open, ct);
        else if (ai is not null)
            await PlaceByAiAsync(item, open, ai, ct);
        else
            await PlacePhotoAsync(item, open, ct);

        var placedAt = _placedAt ?? item.At;
        await db.SaveChangesAsync(ct);
        await db.Media.Where(m => m.Id == item.MediaId)
            .ExecuteUpdateAsync(s => s
                .SetProperty(m => m.Status, MediaStatus.Matched)
                .SetProperty(m => m.TimelineAt, (DateTime?)placedAt), ct);
        await tx.CommitAsync(ct);
        return true;
    }

    // ---- Part 8b: unclear items and the AI ----

    /// <summary>Why the rules cannot place this photo safely, or null when they can.</summary>
    private async Task<Unclear?> UnclearAsync(Item item, CancellationToken ct)
    {
        // A slip photographed long after (or before) its own time.
        if (item.DocTimeUtc is DateTime docAt && Math.Abs((docAt - item.At).TotalMinutes) > DocTimeGap.TotalMinutes)
            return new Unclear(UnclearKind.LateDocument,
                $"The document's own time ({Sa(docAt)}) is far from when it was photographed ({Sa(item.At)}).", docAt);

        var type = TypeFor(item.Hint);
        if (type is null)
            return null;

        // A weak hint from the AI (not the document type's usual event, which is a fixed 0.5).
        if (item.HintConfidence is double confidence && confidence < _weakHint &&
            !string.Equals(item.HintSource, "documentType", StringComparison.OrdinalIgnoreCase))
            return new Unclear(UnclearKind.WeakHint,
                $"The photo's event hint ({type.Name}) is weak (confidence {confidence:0.00}).", null);

        // A typed photo with no GPS while another typed event is open: same event or a new one?
        if (!item.HasPos)
        {
            var openType = await db.Events.AsNoTracking()
                .Where(e => e.VehicleId == item.VehicleId && e.Status == EventStatus.Open && !e.IsLocked)
                .OrderByDescending(e => e.FirstAt)
                .Select(e => (int?)e.EventTypeId)
                .FirstOrDefaultAsync(ct);
            if (openType is int open && open != type.Id && open != _stop.Id && open != _unknown.Id)
                return new Unclear(UnclearKind.NoGps,
                    $"A {type.Name} photo with no GPS while a {TypeName(open)} event is open.", null);
        }
        return null;
    }

    /// <summary>
    /// Asks event.match. Null = wait (the AI is off or paused, or the call failed and there are tries left). After
    /// <see cref="MaxMatchTries"/> failed tries, or a refused call, the item goes to Review.
    /// </summary>
    private async Task<AiOutcome?> AskAiAsync(Item item, Unclear unclear, CancellationToken ct)
    {
        if (!string.Equals(await db.GetSettingAsync(AiQueue.EnabledKey), "true", StringComparison.OrdinalIgnoreCase))
        {
            Waiting = $"Vehicle {item.VehicleId}: item {item.MediaId} waits for the AI to be switched on.";
            return null;
        }
        if (aiState.IsPaused)
        {
            Waiting = $"Vehicle {item.VehicleId}: item {item.MediaId} waits while the AI queue is paused" +
                      (aiState.PausedUntil is DateTime until ? $" (until {Sast.FromUtc(until):HH:mm})." : ".");
            return null;
        }

        var late = unclear.Kind == UnclearKind.LateDocument;
        var request = new MatchRequest(
            item.MediaId, item.CompanyId, item.VehicleId,
            late ? unclear.DocAt!.Value : item.At,
            item.CapturedAt,
            late ? null : item.Lat,
            late ? null : item.Lng,
            late ? null : item.Place,
            unclear.Why);

        MatchResult result;
        try
        {
            result = await matcher.MatchAsync(request, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            result = new MatchResult(false, MatchDecision.Unsure, null, null, null, null, AiFailure.Provider, ex.Message);
        }

        if (result.Ok)
        {
            state.MatchTries.TryRemove(item.MediaId, out _);
            aiState.ProviderOk();
            return new AiOutcome(unclear, result, null);
        }

        if (result.Failure == AiFailure.Refused)
        {
            state.MatchTries.TryRemove(item.MediaId, out _);
            return new AiOutcome(unclear, result, $"{unclear.Why} The AI refused the match: {result.Error}");
        }

        var tries = state.MatchTries.AddOrUpdate(item.MediaId, 1, (_, n) => n + 1);
        if (result.Failure == AiFailure.Provider)
            aiState.Pause(result.Error);
        if (tries >= MaxMatchTries)
        {
            state.MatchTries.TryRemove(item.MediaId, out _);
            return new AiOutcome(unclear, result, $"{unclear.Why} The AI match failed {tries} times: {result.Error}");
        }
        Waiting = $"Vehicle {item.VehicleId}: event.match for item {item.MediaId} failed (try {tries} of {MaxMatchTries}): {result.Error}";
        log.LogWarning("event.match failed for media {Media} (try {Try}): {Error}", item.MediaId, tries, result.Error);
        return null;
    }

    /// <summary>
    /// Applies the AI's answer. Unsure or below the minimum confidence: a Review event. Attach: into that event (inside its
    /// time; only the open event may grow forward). New: a late slip becomes a closed event at its own time and place and
    /// the open event is left alone; any other item ends the open event and starts the new one, as the rules do.
    /// </summary>
    private async Task PlaceByAiAsync(Item item, Event? open, AiOutcome ai, CancellationToken ct)
    {
        var unclear = ai.Unclear;
        var hinted = TypeFor(item.Hint);
        var callId = ai.Result?.AiCallId;
        var late = unclear.Kind == UnclearKind.LateDocument;

        // A Review event sits where the item belongs on the timeline: a late slip at its own time and place (not where
        // and when it was photographed), anything else at the item's own time.
        async Task ReviewAsync(EventType type, string reason)
        {
            var reviewItem = late ? item with { At = unclear.DocAt!.Value, Lat = null, Lng = null, Place = item.DocPlace } : item;
            await NewReviewAsync(type, reviewItem, reason, callId);
            _placedAt = reviewItem.At;
        }

        if (ai.ReviewReason is not null || ai.Result is not MatchResult r)
        {
            await ReviewAsync(hinted ?? _unknown, ai.ReviewReason ?? unclear.Why);
            return;
        }

        var confidence = r.Confidence ?? 0;
        var said = $"AI {confidence:0.00}: {r.Reason ?? "no reason given"}";

        if (r.Decision == MatchDecision.Unsure || confidence < _minConfidence)
        {
            var what = r.Decision == MatchDecision.Unsure
                ? "The AI is unsure."
                : $"The AI said {r.Decision.ToString().ToLowerInvariant()}, below {_minConfidence:0.00}.";
            await ReviewAsync(TypeByCode(r.EventType) ?? hinted ?? _unknown, $"{unclear.Why} {what} ({said})");
            return;
        }

        var at = late ? unclear.DocAt!.Value : item.At;

        if (r.Decision == MatchDecision.Attach)
        {
            var target = await db.Events.FirstOrDefaultAsync(e => e.Id == r.EventId && e.VehicleId == item.VehicleId &&
                                                                   !e.IsLocked && e.Status != EventStatus.Review, ct);
            if (target is null)
            {
                await ReviewAsync(hinted ?? _unknown, $"{unclear.Why} The AI chose event #{r.EventId}, which is no longer there. ({said})");
                return;
            }

            // Inside the event: a closed event is never stretched; the open one may only grow forward.
            if (at < target.FirstAt)
                at = target.FirstAt;
            if (target.Status != EventStatus.Open && at > target.LastAt)
                at = target.LastAt;
            var placed = item with { At = at };

            if (TypeFor(r.EventType) is EventType upgrade && upgrade.Id != target.EventTypeId &&
                (target.EventTypeId == _stop.Id || target.EventTypeId == _unknown.Id))
            {
                Log(EventLogAction.Upgrade, target, placed, $"{TypeName(target.EventTypeId)} becomes {upgrade.Name}. {said}", callId);
                target.EventTypeId = upgrade.Id;
            }
            AddLink(target, placed, MatchMethod.Ai, r.Confidence);
            Log(EventLogAction.Attach, target, placed, $"{unclear.Why} {said}", callId);
            _placedAt = at;
            return;
        }

        // New.
        var type = TypeByCode(r.EventType) ?? hinted ?? _stop;
        if (late)
        {
            // In the past, at the slip's own time and place. The open event is not touched.
            var placed = item with { At = at, Lat = null, Lng = null, Place = item.DocPlace };
            var past = await NewAsync(type, placed, TimeSource.Media, $"{unclear.Why} {said}", ct, MatchMethod.Ai, r.Confidence, callId);
            past.Status = EventStatus.Closed;
            past.EndAt = at;
            past.EndSource = TimeSource.Media;
            _placedAt = at;
            return;
        }

        if (type.IsMoment)
        {
            if (open is not null && Distance(open, item) is double away && away > Cutoff(open, type))
                await CloseAsync(open, item, samePlace: false, $"A {type.Name} {away:0} m away.", ct);
            var moment = await NewAsync(type, item, TimeSource.Media, $"{type.Name} (a moment). {said}", ct, MatchMethod.Ai, r.Confidence, callId);
            moment.Status = EventStatus.Closed;
            moment.EndAt = item.At;
            moment.EndSource = TimeSource.Media;
            return;
        }

        var samePlace = true;
        if (open is not null)
        {
            samePlace = !(Distance(open, item) is double far && far > Cutoff(open, type));
            await CloseAsync(open, item, samePlace, $"The AI starts a new {type.Name}.", ct);
        }
        await NewAsync(type, item, open is not null && samePlace ? TimeSource.NextEvent : null, $"{unclear.Why} {said}", ct,
            MatchMethod.Ai, r.Confidence, callId);
    }

    /// <summary>The confidence of the hint in the saved answer's eventHints (the highest for that type).</summary>
    private static double? HintConfidenceOf(string? json, string? hint)
    {
        if (string.IsNullOrWhiteSpace(json) || string.IsNullOrWhiteSpace(hint))
            return null;
        try
        {
            if (System.Text.Json.Nodes.JsonNode.Parse(json) is not System.Text.Json.Nodes.JsonObject root ||
                root["eventHints"] is not System.Text.Json.Nodes.JsonArray hints)
                return null;
            double? best = null;
            foreach (var h in hints.OfType<System.Text.Json.Nodes.JsonObject>())
            {
                if (h["type"] is not System.Text.Json.Nodes.JsonValue tv || !tv.TryGetValue<string>(out var t) ||
                    !string.Equals(t.Trim(), hint.Trim(), StringComparison.OrdinalIgnoreCase))
                    continue;
                if (h["confidence"] is System.Text.Json.Nodes.JsonValue cv && cv.TryGetValue<double>(out var c) && (best is null || c > best))
                    best = c;
            }
            return best;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private async Task PlacePhotoAsync(Item item, Event? open, CancellationToken ct)
    {
        var type = TypeFor(item.Hint);

        // A moment (Toll Gate …) is an event of its own with one time.
        if (type is { IsMoment: true })
        {
            if (open is not null && Distance(open, item) is double away && away > Cutoff(open, type))
                await CloseAsync(open, item, samePlace: false, $"A {type.Name} {away:0} m away.", ct);
            var moment = await NewAsync(type, item, TimeSource.Media, $"{type.Name} (a moment).", ct);
            moment.Status = EventStatus.Closed;
            moment.EndAt = item.At;
            moment.EndSource = TimeSource.Media;
            return;
        }

        if (open is null)
        {
            await NewAsync(type ?? _stop, item, null, type is null ? "No event open; nothing says what this is yet." : $"No event open; {type.Name} hint.", ct);
            return;
        }

        if (Distance(open, item) is double far && far > Cutoff(open, type))
        {
            await CloseAsync(open, item, samePlace: false, $"Next item {far:0} m away.", ct);
            await NewAsync(type ?? _stop, item, null, $"{far:0} m from the last event.", ct);
            return;
        }

        // Same place, or no GPS to say otherwise.
        if (type is null || type.Id == open.EventTypeId)
        {
            Attach(open, item, type is null ? "Nearby, no type of its own." : $"Nearby, same type ({type.Name}).");
            return;
        }

        if (open.EventTypeId == _stop.Id || open.EventTypeId == _unknown.Id)
        {
            Log(EventLogAction.Upgrade, open, item, $"{TypeName(open.EventTypeId)} becomes {type.Name}.");
            open.EventTypeId = type.Id;
            Attach(open, item, $"Nearby; it says {type.Name}.");
            return;
        }

        await CloseAsync(open, item, samePlace: true, $"A {type.Name} item at the same place.", ct);
        await NewAsync(type, item, TimeSource.NextEvent, $"{type.Name} after {TypeName(open.EventTypeId)}.", ct);
    }

    private async Task PlaceMarkerAsync(Item item, Event? open, CancellationToken ct)
    {
        var text = item.Text ?? item.Marker?.ToString() ?? "Marker";
        switch (item.Marker)
        {
            case MarkerType.Stop:
                if (open is not null && !(Distance(open, item) is double d && d > Cutoff(open, _stop)))
                {
                    Attach(open, item, "Stop swiped at the open event.");
                    return;
                }
                if (open is not null)
                    await CloseAsync(open, item, samePlace: false, "Stop swiped elsewhere.", ct);
                await NewAsync(_stop, item, TimeSource.Marker, "Stop swiped.", ct);
                return;

            case MarkerType.OnMyWay:
                if (open is null)
                {
                    Log(EventLogAction.MarkerOnly, null, item, "On my way, with no event open.");
                    return;
                }
                Attach(open, item, "On my way.");
                open.EndAt = item.At;
                open.EndSource = TimeSource.Marker;
                open.Status = EventStatus.Closed;
                Log(EventLogAction.Close, open, item, "On my way.");
                return;

            case MarkerType.VehicleOff:
                if (open is null)
                {
                    Log(EventLogAction.MarkerOnly, null, item, text);
                    return;
                }
                open.EndAt ??= item.At;
                if (open.EndSource == TimeSource.None)
                    open.EndSource = TimeSource.Marker;
                open.Status = EventStatus.Closed;
                open.UpdatedAt = DateTime.UtcNow;
                Log(EventLogAction.Close, open, item, text);
                return;

            case MarkerType.VehicleOn:
                if (open is not null)
                    await CloseAsync(open, item, samePlace: !(Distance(open, item) is double v && v > Cutoff(open, _vehicleChange)), "Vehicle change.", ct);
                await NewAsync(_vehicleChange, item, TimeSource.Marker, text, ct);
                return;

            case MarkerType.TrailerChange:
                var dist = open is null ? null : Distance(open, item);
                var near = open is not null && !(dist is double t && t > Cutoff(open, _trailerChange));
                if (open is not null && near && open.EventTypeId == _trailerChange.Id)
                {
                    Attach(open, item, text);
                    return;
                }
                if (open is not null)
                    await CloseAsync(open, item, samePlace: near, "Trailer change.", ct);
                await NewAsync(_trailerChange, item, TimeSource.Marker, text, ct);
                return;

            default:
                Log(EventLogAction.MarkerOnly, null, item, "Unknown marker.");
                return;
        }
    }

    // ---- Events ----

    /// <summary>
    /// A new open event started by the item. Start: the marker's or next event's time when given, else when the GPS log
    /// shows the truck arrived, else the item's time.
    /// </summary>
    private async Task<Event> NewAsync(EventType type, Item item, TimeSource? start, string note, CancellationToken ct,
        MatchMethod method = MatchMethod.Rule, double? confidence = null, long? aiCallId = null)
    {
        var now = DateTime.UtcNow;
        var e = new Event
        {
            CompanyId = item.CompanyId,
            VehicleId = item.VehicleId,
            DriverId = item.DriverId,
            EventTypeId = type.Id,
            Status = EventStatus.Open,
            FirstAt = item.At,
            LastAt = item.At,
            CentreLat = item.Lat,
            CentreLng = item.Lng,
            PlaceText = Cut(item.Place, 300),
            CreatedAt = now,
            UpdatedAt = now,
        };

        if (start is TimeSource given)
        {
            e.StartAt = item.At;
            e.StartSource = given;
        }
        else if (item.HasPos && await ArrivalAsync(item, Cutoff(null, type), ct) is DateTime arrived)
        {
            e.StartAt = arrived;
            e.StartSource = TimeSource.Gps;
        }
        else
        {
            e.StartAt = item.At;
            e.StartSource = TimeSource.Media;
        }

        db.Events.Add(e);
        AddLink(e, item, method, confidence);
        Log(EventLogAction.New, e, item, $"{type.Name}: {note}", aiCallId);
        return e;
    }

    /// <summary>An event of its own for the office to look at. Never open, so it does not disturb the rest.</summary>
    private Task NewReviewAsync(EventType type, Item item, string reason, long? aiCallId = null)
    {
        var now = DateTime.UtcNow;
        var e = new Event
        {
            CompanyId = item.CompanyId,
            VehicleId = item.VehicleId,
            DriverId = item.DriverId,
            EventTypeId = type.Id,
            Status = EventStatus.Review,
            FirstAt = item.At,
            LastAt = item.At,
            CentreLat = item.Lat,
            CentreLng = item.Lng,
            PlaceText = Cut(item.Place, 300),
            ReviewReason = Cut(reason, 1000),
            CreatedAt = now,
            UpdatedAt = now,
        };
        db.Events.Add(e);
        AddLink(e, item, aiCallId is null ? MatchMethod.Rule : MatchMethod.Ai);
        Log(EventLogAction.Review, e, item, reason, aiCallId);
        return Task.CompletedTask;
    }

    /// <summary>
    /// Ends the open event. At the same place it ends when the next one starts; elsewhere when the GPS log shows the
    /// truck left, else at its last item.
    /// </summary>
    private async Task CloseAsync(Event open, Item next, bool samePlace, string note, CancellationToken ct)
    {
        if (open.EndAt is null)
        {
            if (samePlace)
            {
                open.EndAt = next.At;
                open.EndSource = TimeSource.NextEvent;
            }
            else if (await DepartureAsync(open, next.At, ct) is DateTime left)
            {
                open.EndAt = left;
                open.EndSource = TimeSource.Gps;
            }
            else
            {
                open.EndAt = open.LastAt;
                open.EndSource = TimeSource.Media;
            }
        }
        open.Status = EventStatus.Closed;
        open.UpdatedAt = DateTime.UtcNow;
        Log(EventLogAction.Close, open, next, note);
    }

    private void Attach(Event e, Item item, string note)
    {
        AddLink(e, item);
        Log(EventLogAction.Attach, e, item, note);
    }

    private void AddLink(Event e, Item item, MatchMethod method = MatchMethod.Rule, double? confidence = null)
    {
        db.EventMedia.Add(new EventMedia { Event = e, MediaId = item.MediaId, Method = method, Confidence = confidence, LinkedAt = DateTime.UtcNow });
        if (item.At < e.FirstAt)
            e.FirstAt = item.At;
        if (item.At > e.LastAt)
            e.LastAt = item.At;
        if (e.CentreLat is null && item.HasPos)
        {
            e.CentreLat = item.Lat;
            e.CentreLng = item.Lng;
        }
        if (e.PlaceText is null && item.Place is not null)
            e.PlaceText = Cut(item.Place, 300);
        e.UpdatedAt = DateTime.UtcNow;
    }

    private void Log(EventLogAction action, Event? e, Item? item, string? note, long? aiCallId = null) =>
        db.EventLogs.Add(new EventLog
        {
            AiCallId = aiCallId,
            CompanyId = item?.CompanyId ?? e?.CompanyId ?? 0,
            VehicleId = item?.VehicleId ?? e?.VehicleId ?? 0,
            Event = e,
            MediaId = item?.MediaId,
            Action = action,
            Note = Cut(note, EventLog.MaxNote),
            CreatedAt = DateTime.UtcNow,
        });

    /// <summary>An item that needs no event (locked elsewhere): marked done with a log line.</summary>
    private async Task FinishAsync(Item item, EventLogAction action, string note, CancellationToken ct)
    {
        Log(action, null, item, note);
        await db.SaveChangesAsync(ct);
        await db.Media.Where(m => m.Id == item.MediaId)
            .ExecuteUpdateAsync(s => s
                .SetProperty(m => m.Status, MediaStatus.Matched)
                .SetProperty(m => m.TimelineAt, (DateTime?)item.At), ct);
        // Part 9a: the item may have been analysed again: its (locked) event's checks are worked out again.
        await db.Events.Where(e => e.Media.Any(l => l.MediaId == item.MediaId))
            .ExecuteUpdateAsync(s => s.SetProperty(e => e.ChecksAt, (DateTime?)null), ct);
    }

    // ---- GPS log ----

    /// <summary>When the truck arrived: the start of the unbroken run of GPS-log positions within range before the item.</summary>
    private async Task<DateTime?> ArrivalAsync(Item item, double cutoff, CancellationToken ct)
    {
        var from = item.At - ArrivalLookBack;
        // Not before the end of the vehicle's previous event.
        var previous = await db.Events.AsNoTracking()
            .Where(e => e.VehicleId == item.VehicleId && e.Status != EventStatus.Review && e.FirstAt <= item.At)
            .MaxAsync(e => (DateTime?)e.LastAt, ct);
        if (previous is DateTime p && p > from)
            from = p;

        var fixes = await db.GpsFixes.AsNoTracking()
            .Where(f => f.VehicleId == item.VehicleId && f.RecordedAt >= from && f.RecordedAt <= item.At)
            .OrderByDescending(f => f.RecordedAt)
            .Take(3000)
            .Select(f => new { f.RecordedAt, f.Lat, f.Lng, f.Accuracy })
            .ToListAsync(ct);

        DateTime? arrived = null;
        foreach (var f in fixes)
        {
            if (f.Accuracy > MaxFixAccuracy)
                continue;
            var d = Geo.Metres(item.Lat!.Value, item.Lng!.Value, f.Lat, f.Lng);
            if (d <= cutoff)
                arrived = f.RecordedAt;
            else if (d > cutoff + (f.Accuracy ?? 0))
                break;
        }
        return arrived;
    }

    /// <summary>When the truck left: the last GPS-log position within range before the first one clearly outside. Null = not left (or no log).</summary>
    private async Task<DateTime?> DepartureAsync(Event e, DateTime upTo, CancellationToken ct)
    {
        if (e.CentreLat is not double lat || e.CentreLng is not double lng)
            return null;
        var cutoff = Cutoff(e, null);
        var fixes = await db.GpsFixes.AsNoTracking()
            .Where(f => f.VehicleId == e.VehicleId && f.RecordedAt > e.LastAt && f.RecordedAt <= upTo)
            .OrderBy(f => f.RecordedAt)
            .Take(3000)
            .Select(f => new { f.RecordedAt, f.Lat, f.Lng, f.Accuracy })
            .ToListAsync(ct);

        var lastIn = e.LastAt;
        foreach (var f in fixes)
        {
            if (f.Accuracy > MaxFixAccuracy)
                continue;
            var d = Geo.Metres(lat, lng, f.Lat, f.Lng);
            if (d <= cutoff)
                lastIn = f.RecordedAt;
            else if (d > cutoff + (f.Accuracy ?? 0))
                return lastIn;
        }
        return null;
    }

    /// <summary>Open events whose truck the GPS log shows has left are closed (only for vehicles with nothing waiting).</summary>
    private async Task CloseLeftEventsAsync(CancellationToken ct)
    {
        var open = await db.Events
            .Where(e => e.Status == EventStatus.Open && !e.IsLocked && e.CentreLat != null)
            .OrderBy(e => e.LastAt)
            .Take(200)
            .ToListAsync(ct);

        foreach (var e in open)
        {
            var waiting = await db.Media.AnyAsync(m => m.VehicleId == e.VehicleId && m.Status == MediaStatus.Analysed &&
                                                       (m.Kind == MediaKind.Photo || m.Kind == MediaKind.Marker), ct)
                          || await db.MediaJobs.AnyAsync(j => j.JobType == MediaJobType.Analyse &&
                                                              (j.State == MediaJobState.Waiting || j.State == MediaJobState.Running) &&
                                                              j.Media!.VehicleId == e.VehicleId, ct);
            if (waiting)
                continue;
            if (await DepartureAsync(e, DateTime.UtcNow, ct) is not DateTime left)
                continue;

            e.EndAt = left;
            e.EndSource = TimeSource.Gps;
            e.Status = EventStatus.Closed;
            e.UpdatedAt = DateTime.UtcNow;
            Log(EventLogAction.Close, e, null, "The GPS log shows the truck left.");
            await db.SaveChangesAsync(ct);
        }
    }

    // ---- Rebuild ----

    /// <summary>
    /// Throws away the vehicle's unlocked events from that time on (and the one before, so it can be closed again) and
    /// puts their items back in the queue. Saved analyses are reused: no photo is read again.
    /// </summary>
    private async Task RebuildFromAsync(int vehicleId, DateTime from, string why, CancellationToken ct)
    {
        db.ChangeTracker.Clear();
        var unlocked = db.Events.Where(e => e.VehicleId == vehicleId && !e.IsLocked);

        var cut = from;
        var previous = await unlocked
            .Where(e => e.FirstAt < cut && e.Status != EventStatus.Review)
            .OrderByDescending(e => e.FirstAt)
            .Select(e => (DateTime?)e.FirstAt)
            .FirstOrDefaultAsync(ct);
        if (previous is DateTime p)
            cut = p;

        // Events reaching past the cut are thrown away whole, so the cut moves back to their start.
        for (var i = 0; i < 20; i++)
        {
            var earliest = await unlocked.Where(e => e.LastAt >= cut).MinAsync(e => (DateTime?)e.FirstAt, ct);
            if (earliest is not DateTime first || first >= cut)
                break;
            cut = first;
        }

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var ids = await unlocked.Where(e => e.LastAt >= cut).Select(e => e.Id).ToListAsync(ct);

        var reset = await db.Media
            .Where(m => m.VehicleId == vehicleId && m.Status == MediaStatus.Matched &&
                        (m.Kind == MediaKind.Photo || m.Kind == MediaKind.Marker) &&
                        (m.TimelineAt == null || m.TimelineAt >= cut) &&
                        !db.EventMedia.Any(l => l.MediaId == m.Id && l.Event!.IsLocked))
            .ExecuteUpdateAsync(s => s
                .SetProperty(m => m.Status, MediaStatus.Analysed)
                .SetProperty(m => m.TimelineAt, (DateTime?)null), ct);

        // The database removes their media links and clears the log's link to them.
        // Part 8c: "&& !IsLocked" again, in case the office locked one of them a moment ago.
        var removed = ids.Count == 0 ? 0 : await db.Events.Where(e => ids.Contains(e.Id) && !e.IsLocked).ExecuteDeleteAsync(ct);

        var companyId = await db.Vehicles.AsNoTracking().Where(v => v.Id == vehicleId).Select(v => v.CompanyId).FirstOrDefaultAsync(ct);
        db.EventLogs.Add(new EventLog
        {
            CompanyId = companyId,
            VehicleId = vehicleId,
            Action = EventLogAction.Rebuild,
            Note = Cut($"{why} Rebuilt from {(cut == DateTime.MinValue ? "the start" : Sa(cut))}: {removed} event(s) removed, {reset} item(s) to place again.", EventLog.MaxNote),
            CreatedAt = DateTime.UtcNow,
        });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        db.ChangeTracker.Clear();
        log.LogInformation("Timeline of vehicle {Vehicle} rebuilt from {Cut}: {Removed} events removed, {Reset} items reset.", vehicleId, cut, removed, reset);
    }

    // ---- Helpers ----

    /// <summary>The event type an item's hint names; null when it names none, or only Stop or Unknown.</summary>
    private EventType? TypeFor(string? hint)
    {
        if (string.IsNullOrWhiteSpace(hint) || !_byCode.TryGetValue(hint.Trim(), out var type))
            return null;
        return type.Id == _stop.Id || type.Id == _unknown.Id ? null : type;
    }

    /// <summary>Part 8b: any active event type by its code (Stop and Unknown too), or null.</summary>
    private EventType? TypeByCode(string? code) =>
        !string.IsNullOrWhiteSpace(code) && _byCode.TryGetValue(code.Trim(), out var type) ? type : null;

    private string TypeName(int typeId) => _byId.TryGetValue(typeId, out var t) ? t.Name : $"type {typeId}";

    /// <summary>Metres within which two things are the same place: the global cut-off, or a wider one of either type.</summary>
    private double Cutoff(Event? e, EventType? type)
    {
        var metres = _cutoff;
        if (e is not null && _byId.TryGetValue(e.EventTypeId, out var et) && et.DistanceMetres is int a && a > metres)
            metres = a;
        if (type?.DistanceMetres is int b && b > metres)
            metres = b;
        return metres;
    }

    /// <summary>Metres between the event's centre and the item, or null when either has no position.</summary>
    private static double? Distance(Event e, Item item) =>
        e.CentreLat is double lat && e.CentreLng is double lng && item.HasPos
            ? Geo.Metres(lat, lng, item.Lat!.Value, item.Lng!.Value)
            : null;

    /// <summary>South African time as written (no zone) to UTC.</summary>
    private static DateTime Utc(DateTime sast) => DateTime.SpecifyKind(sast.AddHours(-2), DateTimeKind.Utc);

    private static string Sa(DateTime utc) => Sast.FromUtc(utc).ToString("yyyy-MM-dd HH:mm");

    private static string? Cut(string? text, int max) => text is null || text.Length <= max ? text : text[..max];
}

/// <summary>Part 8a: distances on the earth.</summary>
public static class Geo
{
    /// <summary>Metres between two positions (haversine).</summary>
    public static double Metres(double lat1, double lng1, double lat2, double lng2)
    {
        const double r = 6_371_000;
        var dLat = (lat2 - lat1) * Math.PI / 180;
        var dLng = (lng2 - lng1) * Math.PI / 180;
        var a = Math.Sin(dLat / 2) * Math.Sin(dLat / 2) +
                Math.Cos(lat1 * Math.PI / 180) * Math.Cos(lat2 * Math.PI / 180) * Math.Sin(dLng / 2) * Math.Sin(dLng / 2);
        return 2 * r * Math.Asin(Math.Min(1, Math.Sqrt(a)));
    }
}
