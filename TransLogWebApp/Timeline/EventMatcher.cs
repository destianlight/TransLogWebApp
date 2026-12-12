using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using TransLogWebApp.Ai;
using TransLogWebApp.Data;
using TransLogWebApp.Places;

namespace TransLogWebApp.Timeline;

/// <summary>Part 8b: what the AI decided for an unclear item. Stored nowhere as a number; only used in code.</summary>
public enum MatchDecision
{
    Unsure = 0,
    Attach = 1,
    New = 2,
}

/// <summary>
/// Part 8b: one unclear item to match. At is the time the candidates are looked for around (the document's own time for a
/// late slip, else the item's time). Lat/Lng only when the item's own position means something for the match (not for
/// a late slip: it was photographed somewhere else). ExcludeEventId leaves out the item's own Review event ("Ask AI").
/// </summary>
public sealed record MatchRequest(
    long MediaId,
    int CompanyId,
    int VehicleId,
    DateTime At,
    DateTime CapturedAt,
    double? Lat,
    double? Lng,
    string? Place,
    string Why,
    long? ExcludeEventId = null);

/// <summary>
/// Part 8b: the AI's answer, checked by code. Ok = a usable answer came back (Decision may still be Unsure). When not Ok,
/// Failure says why (Provider: try again later; BadAnswer: counts as a failed try; Refused: give up).
/// EventId is always one of the candidates; EventType always a known, active code (or null).
/// </summary>
public sealed record MatchResult(
    bool Ok,
    MatchDecision Decision,
    long? EventId,
    string? EventType,
    double? Confidence,
    string? Reason,
    AiFailure Failure = AiFailure.None,
    string? Error = null)
{
    public long? AiCallId { get; init; }

    public string? Prompt { get; init; }

    public string? ItemText { get; init; }

    public string? CandidatesText { get; init; }

    public int CandidateCount { get; init; }

    public string? RawAnswer { get; init; }
}

/// <summary>
/// Part 8b: event.match. The timeline asks it about items its simple rules cannot place safely (a slip photographed long
/// after its own time, a typed photo with no GPS while another event is open, a weak event hint). It sends the AI a
/// text summary of the item (its saved analysis, no photo) and up to 8 of the vehicle's events within 12 hours of the
/// item; the AI answers attach / new / unsure. The answer format belongs to the code (AiPromptText); the prompt text is
/// kept in the database like the others.
/// </summary>
public class EventMatcher(AppDbContext db, AiProviders providers, AiLog log)
{
    /// <summary>How far either side of the item's time candidate events are looked for.</summary>
    public static readonly TimeSpan Window = TimeSpan.FromHours(12);

    /// <summary>Most candidate events sent.</summary>
    public const int MaxCandidates = 8;

    /// <summary>Most item summaries shown per candidate event.</summary>
    private const int ItemsPerCandidate = 4;

    private const int MaxTokens = 600;

    private sealed record Candidate(long Id, string Code, string Name, bool IsMoment, EventStatus Status, DateTime? StartAt,
        DateTime? EndAt, DateTime FirstAt, DateTime LastAt, string? Place, double? Lat, double? Lng);

    public async Task<MatchResult> MatchAsync(MatchRequest req, CancellationToken ct = default)
    {
        var prompt = await AiPromptText.ActiveAsync(db, AiPromptText.EventMatch);
        if (prompt is null)
            return Fail(AiFailure.Provider, $"There is no active prompt {AiPromptText.EventMatch}.");
        var provider = await providers.GlobalAsync(ct);
        if (provider is null)
            return Fail(AiFailure.Provider, "No AI provider is ready (none is global, it is switched off or it has no key).");
        var (client, problem) = providers.ClientFor(provider);
        if (client is null)
            return Fail(AiFailure.Provider, problem ?? "No AI client.");

        var itemText = await ItemTextAsync(req, ct);
        var candidates = await CandidatesAsync(req, ct);
        var candidatesText = await CandidatesTextAsync(req, candidates, ct);
        var vehicle = await db.Vehicles.AsNoTracking().Where(v => v.Id == req.VehicleId)
            .Select(v => v.RegistrationNo).FirstOrDefaultAsync(ct);

        var text = AiPromptText.Compose(prompt.Key, prompt.Text, new Dictionary<string, string?>
        {
            ["Item"] = itemText,
            ["Candidates"] = candidatesText,
            ["Why"] = req.Why,
            ["EventTypes"] = AiPromptText.EventTypesText(await AiPromptText.EventTypesForAsync(db, req.CompanyId)),
            ["Vehicle"] = vehicle,
        });

        // One call; a bad answer (empty, cut off, not json) is asked once more.
        AiAnswer answer;
        AiCall? call = null;
        var attempt = 0;
        do
        {
            attempt++;
            var started = DateTime.UtcNow;
            answer = await client.AskAsync(new AiRequest(text, "Match this item.", null, prompt.Think, MaxTokens), ct);
            call = await log.AddAsync(provider, prompt.Key, prompt.Version, prompt.Think, answer, started, req.CompanyId, req.MediaId, ct: ct);
        }
        while (answer.Failure == AiFailure.BadAnswer && attempt < 2);

        MatchResult result;
        if (!answer.Ok)
            result = new MatchResult(false, MatchDecision.Unsure, null, null, null, null, answer.Failure,
                answer.Error ?? "The AI gave no usable answer.");
        else
            result = await ReadAsync(answer.Json!, candidates, req.CompanyId);

        return result with
        {
            AiCallId = call?.Id,
            Prompt = $"{prompt.Key} v{prompt.Version}",
            ItemText = itemText,
            CandidatesText = candidatesText,
            CandidateCount = candidates.Count,
            RawAnswer = answer.Json,
        };

        static MatchResult Fail(AiFailure failure, string error) =>
            new(false, MatchDecision.Unsure, null, null, null, null, failure, error);
    }

    // ---- The answer ----

    /// <summary>
    /// Checks the answer: an event id that is not a candidate, or "attach" with no id, makes it Unsure; an event type
    /// that is not known is dropped.
    /// </summary>
    private async Task<MatchResult> ReadAsync(string json, List<Candidate> candidates, int companyId)
    {
        JsonObject? node;
        try
        {
            node = JsonNode.Parse(json) as JsonObject;
        }
        catch (Exception)
        {
            node = null;
        }
        if (node is null)
            return new MatchResult(false, MatchDecision.Unsure, null, null, null, null, AiFailure.BadAnswer, "The answer is not a json object.");

        var decisionText = (Str(node["decision"]) ?? "").Trim().ToLowerInvariant();
        var decision = decisionText switch
        {
            "attach" => MatchDecision.Attach,
            "new" => MatchDecision.New,
            _ => MatchDecision.Unsure,
        };
        var eventId = Long(node["eventId"]);
        var confidence = Num(node["confidence"]);
        if (confidence is double c)
            confidence = Math.Clamp(c, 0, 1);
        var reason = Str(node["reason"])?.Trim();
        if (reason is { Length: > 300 })
            reason = reason[..300];

        string? code = null;
        var typeText = Str(node["eventType"])?.Trim();
        if (!string.IsNullOrEmpty(typeText))
        {
            var types = await AiPromptText.EventTypesForAsync(db, companyId);
            code = types.FirstOrDefault(t => string.Equals(t.Code, typeText, StringComparison.OrdinalIgnoreCase))?.Code;
        }

        if (decision == MatchDecision.Attach && (eventId is not long id || candidates.All(x => x.Id != id)))
        {
            return new MatchResult(true, MatchDecision.Unsure, null, code, confidence,
                $"The AI said attach, but to an event that is not in the list ({eventId?.ToString() ?? "none"}). {reason}".Trim());
        }
        if (decision != MatchDecision.Attach)
            eventId = null;

        return new MatchResult(true, decision, eventId, code, confidence, reason);
    }

    // ---- What the AI is told ----

    /// <summary>{{Item}}: the item's saved analysis in a few lines (no photo is sent).</summary>
    private async Task<string> ItemTextAsync(MatchRequest req, CancellationToken ct)
    {
        var a = await db.MediaAnalyses.AsNoTracking()
            .Where(x => x.MediaId == req.MediaId && x.IsCurrent)
            .Select(x => new { x.Kind, x.DocType, x.Summary, x.Description, x.EventTime, x.EventPlace, x.ResultJson })
            .FirstOrDefaultAsync(ct);
        var caption = await db.Media.AsNoTracking().Where(m => m.Id == req.MediaId).Select(m => m.ContextText).FirstOrDefaultAsync(ct);

        var sb = new StringBuilder();
        sb.Append("Item id: ").Append(req.MediaId).AppendLine();
        if (a is not null)
        {
            sb.Append("Kind: ").Append(a.Kind);
            if (a.DocType is not null)
                sb.Append(" (").Append(a.DocType).Append(')');
            sb.AppendLine();
            if (!string.IsNullOrWhiteSpace(a.Summary))
                sb.Append("Summary: ").AppendLine(Cut(a.Summary.Trim(), 300));
            if (!string.IsNullOrWhiteSpace(a.Description))
                sb.Append("Scene: ").AppendLine(Cut(a.Description.Trim(), 400));
        }
        sb.Append("Photographed at: ").Append(Sa(req.CapturedAt)).AppendLine(" (South African time)");
        if (a?.EventTime is DateTime own)
            sb.Append("Its own time (from the document or the AI): ").AppendLine(own.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture));
        if (!string.IsNullOrWhiteSpace(a?.EventPlace))
            sb.Append("Its own place (from the document or the AI): ").AppendLine(Cut(a.EventPlace.Trim(), 200));
        if (req.Lat is double lat && req.Lng is double lng)
            sb.Append("GPS where photographed: ").Append(lat.ToString("0.00000", CultureInfo.InvariantCulture)).Append(", ")
                .Append(lng.ToString("0.00000", CultureInfo.InvariantCulture))
                .Append(req.Place is null ? "" : $" ({Cut(req.Place, 200)})").AppendLine();
        else
            sb.AppendLine("GPS where photographed: not used for this item");
        // Part 12a: what confirmed events say about this place (only when enough is known).
        if (req.Lat is double hLat && req.Lng is double hLng &&
            PlaceHeat.HintLine(await PlaceHeat.LookupAsync(db, hLat, hLng, ct: ct)) is string known)
            sb.AppendLine(known);
        if (!string.IsNullOrWhiteSpace(caption))
            sb.Append("Driver's caption: ").AppendLine(Cut(caption.Trim(), 200));

        if (a is not null)
        {
            var result = Parse(a.ResultJson);
            if (result?["eventHints"] is JsonArray hints && hints.Count > 0)
            {
                var parts = hints.OfType<JsonObject>()
                    .Select(h => $"{Str(h["type"])} {Num(h["confidence"])?.ToString("0.##", CultureInfo.InvariantCulture) ?? "?"}")
                    .Take(4);
                sb.Append("Event hints from the photo analysis: ").AppendLine(string.Join(", ", parts));
            }
            if (result?["documents"] is JsonArray docs && docs.Count > 0 && docs[0] is JsonObject doc && doc["fields"] is JsonObject fields)
            {
                var shown = fields.Where(f => f.Value is JsonValue).Take(15)
                    .Select(f => $"{f.Key}: {Cut(f.Value!.ToString(), 60)}");
                sb.Append("Document fields: ").AppendLine(Cut(string.Join("; ", shown), 700));
            }
            if (result?["readings"] is JsonArray readings && readings.Count > 0)
            {
                var shown = readings.OfType<JsonObject>().Take(3)
                    .Select(r => $"{Str(r["type"])} {r["value"]} {Str(r["unit"])}".Trim());
                sb.Append("Readings: ").AppendLine(string.Join("; ", shown));
            }
        }
        return sb.ToString().TrimEnd();
    }

    /// <summary>The vehicle's events within 12 hours of the item (plus the open one), nearest in time first, at most 8.</summary>
    private async Task<List<Candidate>> CandidatesAsync(MatchRequest req, CancellationToken ct)
    {
        var from = req.At - Window;
        var to = req.At + Window;
        var rows = await db.Events.AsNoTracking()
            .Where(e => e.VehicleId == req.VehicleId && !e.IsLocked && e.Status != EventStatus.Review &&
                        (req.ExcludeEventId == null || e.Id != req.ExcludeEventId) &&
                        ((e.LastAt >= from && e.FirstAt <= to) || e.Status == EventStatus.Open))
            .OrderByDescending(e => e.FirstAt)
            .Take(40)
            .Select(e => new Candidate(e.Id, e.EventType!.Code, e.EventType!.Name, e.EventType!.IsMoment, e.Status,
                e.StartAt, e.EndAt, e.FirstAt, e.LastAt, e.PlaceText, e.CentreLat, e.CentreLng))
            .ToListAsync(ct);

        return rows
            .OrderBy(c => c.Status == EventStatus.Open ? 0 : 1)
            .ThenBy(c => TimeAway(c, req.At))
            .Take(MaxCandidates)
            .OrderBy(c => c.FirstAt)
            .ToList();
    }

    /// <summary>{{Candidates}}: one line per event, oldest first.</summary>
    private async Task<string> CandidatesTextAsync(MatchRequest req, List<Candidate> candidates, CancellationToken ct)
    {
        if (candidates.Count == 0)
            return "(no events of this vehicle within 12 hours)";

        var ids = candidates.Select(c => c.Id).ToList();
        var items = await db.EventMedia.AsNoTracking()
            .Where(l => ids.Contains(l.EventId))
            .OrderBy(l => l.Media!.CapturedAt)
            .Select(l => new
            {
                l.EventId,
                l.Media!.Kind,
                l.Media!.MarkerType,
                Text = db.MediaAnalyses.Where(a => a.MediaId == l.MediaId && a.IsCurrent)
                    .Select(a => (a.DocType ?? a.Kind) + ": " + (a.Summary ?? "")).FirstOrDefault(),
            })
            .ToListAsync(ct);
        var byEvent = items.GroupBy(i => i.EventId).ToDictionary(g => g.Key, g => g.ToList());

        var sb = new StringBuilder();
        foreach (var c in candidates)
        {
            sb.Append("- eventId ").Append(c.Id).Append(" | ").Append(c.Code);
            if (!string.Equals(c.Code, c.Name, StringComparison.Ordinal))
                sb.Append(" (").Append(c.Name).Append(')');
            sb.Append(" | ").Append(c.Status == EventStatus.Open ? "open (still going on)" : "closed");
            var start = c.StartAt ?? c.FirstAt;
            if (c.IsMoment)
                sb.Append(" | at ").Append(Sa(start));
            else
                sb.Append(" | ").Append(Sa(start)).Append(" to ").Append(c.EndAt is DateTime end ? Sa(end) : c.Status == EventStatus.Open ? "now" : Sa(c.LastAt));
            sb.Append(" | ").Append(c.Place is null ? "place unknown" : Cut(c.Place, 150));
            if (req.Lat is double lat && req.Lng is double lng && c.Lat is double elat && c.Lng is double elng)
            {
                var km = Geo.Metres(lat, lng, elat, elng) / 1000;
                sb.Append(" | ").Append(km.ToString(km < 10 ? "0.0" : "0", CultureInfo.InvariantCulture)).Append(" km from where the item was photographed");
            }
            if (byEvent.TryGetValue(c.Id, out var list) && list.Count > 0)
            {
                var shown = list.Take(ItemsPerCandidate).Select(i => i.Kind == MediaKind.Marker
                    ? $"marker {i.MarkerType}"
                    : Cut(i.Text ?? i.Kind.ToString().ToLowerInvariant(), 120));
                sb.Append(" | items: ").Append(string.Join("; ", shown));
                if (list.Count > ItemsPerCandidate)
                    sb.Append(" (+").Append(list.Count - ItemsPerCandidate).Append(" more)");
            }
            sb.AppendLine();
        }
        return sb.ToString().TrimEnd();
    }

    // ---- Helpers ----

    private static TimeSpan TimeAway(Candidate c, DateTime at)
    {
        var start = c.StartAt ?? c.FirstAt;
        var end = c.Status == EventStatus.Open ? DateTime.MaxValue : c.EndAt ?? c.LastAt;
        if (at >= start && at <= end)
            return TimeSpan.Zero;
        return at < start ? start - at : at - end;
    }

    private static JsonObject? Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return null;
        try
        {
            return JsonNode.Parse(json) as JsonObject;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static string Sa(DateTime utc) => Sast.FromUtc(utc).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);

    private static string Cut(string text, int max) => text.Length <= max ? text : text[..max] + "…";

    private static string? Str(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    private static double? Num(JsonNode? n)
    {
        if (n is not JsonValue v)
            return null;
        if (v.TryGetValue<double>(out var d))
            return d;
        return v.TryGetValue<string>(out var s) && double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out d) ? d : null;
    }

    private static long? Long(JsonNode? n)
    {
        if (n is not JsonValue v)
            return null;
        if (v.TryGetValue<long>(out var l))
            return l;
        if (v.TryGetValue<double>(out var d) && d == Math.Floor(d))
            return (long)d;
        return v.TryGetValue<string>(out var s) && long.TryParse(s.Trim().TrimStart('#'), NumberStyles.Integer, CultureInfo.InvariantCulture, out l) ? l : null;
    }
}
