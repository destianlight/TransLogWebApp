using System.Globalization;
using System.Text.Json.Nodes;
using TransLogWebApp.Data;

namespace TransLogWebApp.Ai;

/// <summary>
/// Context for one photo. Hints only: the photo wins if it disagrees. CapturedAt as yyyy-MM-ddTHH:mm, South African time.
/// </summary>
public sealed record PhotoHints(
    string? DriverHint = null,
    string? Caption = null,
    string? CapturedAt = null,
    string? Place = null,
    string? Vehicle = null);

/// <summary>
/// The outcome for one photo. Json is the extractor's answer with "kind" and "router" added and the event fall-backs
/// filled in. Failure tells the caller what to do (BadAnswer / Refused: the item's fault; Provider: try again later).
/// </summary>
public sealed record PhotoResult(bool Ok, string? Json, string? Kind, string? DocType, AiFailure Failure = AiFailure.None, string? Error = null)
{
    /// <summary>Part 7a3: every AI call made for this photo (also on failure), for the totals on the analysis.</summary>
    public IReadOnlyList<AiCall> Calls { get; init; } = [];

    /// <summary>Part 7a3: the prompt versions used, "media.classify v2, media.extract.scene v1".</summary>
    public string? Prompts { get; init; }

    /// <summary>Part 7a3: the provider used (empty when none was ready).</summary>
    public AiProvider? Provider { get; init; }
}

/// <summary>
/// Routing + specialised extraction. Call 1 (media.classify) looks at the photo only and says document (with its type),
/// reading, scene or other. Call 2 is ONE extractor chosen by that answer (media.extract.document, .reading or .scene);
/// it gets only the instructions for what the router found, and it also gives the event hints. Every call is logged as
/// its own AiCall row. Prompts, document types, event types and checks all come from the database.
/// </summary>
public class PhotoAnalyser(AppDbContext db, AiProviders providers, AiLog log)
{
    /// <summary>The document type used when the router names a type that does not exist.</summary>
    public const string OtherDocType = "Other";

    private const int RouterMaxTokens = 300;
    private const int ExtractMaxTokens = 4000;

    /// <summary>Most AI providers take only a few pictures per call; more photos of one document than this are left out.</summary>
    public const int MaxPhotos = 4;

    public Task<PhotoResult> AnalyseAsync(byte[] photo, PhotoHints hints, int? companyId = null, long? mediaId = null,
        CancellationToken ct = default) =>
        AnalyseAsync(new[] { photo }, hints, companyId, mediaId, ct);

    /// <summary>
    /// Part 10a: several photos of ONE document (the first is the main one, the others are retakes or more pages). The
    /// router looks at the first photo only; the extractor gets them all in one call and reads the clearest one.
    /// </summary>
    public async Task<PhotoResult> AnalyseAsync(IReadOnlyList<byte[]> photos, PhotoHints hints, int? companyId = null, long? mediaId = null,
        CancellationToken ct = default) =>
        await AnalyseAsync(photos, hints, companyId, mediaId, forceDocType: null, ct);

    /// <summary>
    /// Part 10b: as above, with a document type forced by the office ("Read again as …"): the router call is skipped and
    /// the photos are read as that type. A type that does not exist (or is switched off) is ignored: the router decides.
    /// </summary>
    public async Task<PhotoResult> AnalyseAsync(IReadOnlyList<byte[]> photos, PhotoHints hints, int? companyId, long? mediaId,
        string? forceDocType, CancellationToken ct = default)
    {
        if (photos.Count == 0)
            throw new ArgumentException("At least one photo is needed.", nameof(photos));
        var calls = new List<AiCall>();
        var used = new List<string>();
        var provider = await providers.GlobalAsync(ct);
        if (provider is null)
            return Fail(AiFailure.Provider, "No AI provider is ready (none is global, it is switched off or it has no key).");
        var (client, problem) = providers.ClientFor(provider);
        if (client is null)
            return Fail(AiFailure.Provider, problem ?? "No AI client.");

        // Part 7a3: every result carries the calls made so far, the prompt versions and the provider.
        PhotoResult Fail(AiFailure failure, string? error) =>
            new(false, null, null, null, failure, error) { Calls = calls, Prompts = Used(), Provider = provider };
        string? Used() => used.Count == 0 ? null : string.Join(", ", used);

        var images = photos.Take(MaxPhotos).Select(p => new AiImage(p, DeepSeekClient.PhotoMime(p))).ToList();
        IReadOnlyList<AiImage> first = new[] { images[0] };
        var docTypes = await AiPromptText.ActiveDocTypesAsync(db);

        // ---- Call 1: the router (part 10b: skipped when the office forced the type) ----
        Route route;
        var forced = forceDocType is null ? null : docTypes.FirstOrDefault(t => string.Equals(t.Key, forceDocType, StringComparison.OrdinalIgnoreCase));
        if (forced is not null)
        {
            route = new Route("document", forced.Key, 1.0);
        }
        else
        {
            var routerPrompt = await AiPromptText.ActiveAsync(db, AiPromptText.MediaClassify);
            if (routerPrompt is null)
                return Fail(AiFailure.Provider, $"There is no active prompt {AiPromptText.MediaClassify}.");
            var routerText = AiPromptText.Compose(routerPrompt.Key, routerPrompt.Text, new Dictionary<string, string?>
            {
                ["DocTypeList"] = AiPromptText.DocTypeListText(docTypes),
            });
            used.Add($"{routerPrompt.Key} v{routerPrompt.Version}");
            var routed = await AskAsync(client, provider, routerPrompt, routerText, "Classify this photo.", first,
                RouterMaxTokens, companyId, mediaId, calls, ct);
            if (!routed.Ok)
                return Fail(routed.Failure, routed.Error);
            route = ReadRoute(routed.Json!, docTypes);
        }

        // ---- Which extractor ----
        var kind = route.Kind;
        DocTypeDefinition? def = null;
        if (kind == "document")
        {
            var row = docTypes.FirstOrDefault(t => t.Key == route.DocType);
            def = row is null ? null : DocTypeDefinitions.Parse(row.Definition, out _);
            if (def is null)
                kind = "scene"; // a document type that cannot be used: describe the photo instead
        }

        var routerNode = new JsonObject { ["kind"] = kind };
        if (def is not null)
            routerNode["docType"] = def.Key;
        if (route.Confidence is double confidence)
            routerNode["confidence"] = confidence;
        if (forced is not null)
            routerNode["forcedBy"] = "office";

        var key = kind switch
        {
            "document" => AiPromptText.MediaDocument,
            "reading" => AiPromptText.MediaReading,
            _ => AiPromptText.MediaScene,
        };
        var prompt = await AiPromptText.ActiveAsync(db, key);
        if (prompt is null)
            return Fail(AiFailure.Provider, $"There is no active prompt {key}.");

        // Checks that fit this photo: a document gets its own type's checks and its usual event's checks; a reading or
        // scene gets every event check (the AI answers only the ones that apply).
        List<CompanyCheck> allChecks = companyId is int cid
            ? await AiPromptText.ActiveChecksAsync(db, cid)
            : new List<CompanyCheck>();
        IReadOnlyCollection<string>? eventCodes = null;
        if (def is not null)
            eventCodes = def.EventHint is null ? Array.Empty<string>() : new[] { def.EventHint };

        var values = new Dictionary<string, string?>
        {
            ["Router"] = routerNode.ToJsonString(),
            ["RouterConfidence"] = route.Confidence?.ToString("0.##", CultureInfo.InvariantCulture),
            ["DocType"] = def is null ? null : AiPromptText.DocTypeText(def),
            ["EventTypes"] = AiPromptText.EventTypesText(await AiPromptText.EventTypesForAsync(db, companyId)),
            ["Checks"] = AiPromptText.ChecksText(AiPromptText.ChecksFor(allChecks, def?.Key, eventCodes)),
            ["DriverHint"] = hints.DriverHint,
            ["Caption"] = hints.Caption,
            ["CapturedAt"] = hints.CapturedAt,
            ["Place"] = hints.Place,
            ["Vehicle"] = hints.Vehicle,
        };

        // ---- Call 2: the extractor ----
        var text = AiPromptText.Compose(prompt.Key, prompt.Text, values);
        used.Add($"{prompt.Key} v{prompt.Version}");
        // Part 10a: several photos only make sense for a document; anything else is read from the first photo.
        var several = kind == "document" && images.Count > 1;
        var userText = several
            ? $"Analyse this document. These {images.Count} photos all show the SAME document: the first is the main photo, the others are retakes or more pages. Give ONE document: for each value use the photo where it is clearest."
            : "Analyse this photo.";
        var answer = await AskAsync(client, provider, prompt, text, userText, several ? images : first,
            ExtractMaxTokens, companyId, mediaId, calls, ct);
        if (!answer.Ok)
            return Fail(answer.Failure, answer.Error);

        return Finish(answer.Json!, kind, def, routerNode, hints) with { Calls = calls, Prompts = Used(), Provider = provider };
    }

    /// <summary>One call, logged. A bad answer (empty, cut off, not json) is asked once more.</summary>
    private async Task<AiAnswer> AskAsync(IAiClient client, AiProvider provider, AiPrompt prompt, string system, string user,
        IReadOnlyList<AiImage> images, int maxTokens, int? companyId, long? mediaId, List<AiCall> calls, CancellationToken ct)
    {
        AiAnswer answer;
        var attempt = 0;
        do
        {
            attempt++;
            var started = DateTime.UtcNow;
            answer = await client.AskAsync(new AiRequest(system, user, images, prompt.Think, maxTokens), ct);
            calls.Add(await log.AddAsync(provider, prompt.Key, prompt.Version, prompt.Think, answer, started, companyId, mediaId, ct: ct));
        }
        while (answer.Failure == AiFailure.BadAnswer && attempt < 2);
        return answer;
    }

    private sealed record Route(string Kind, string? DocType, double? Confidence);

    /// <summary>
    /// Reads the router's answer. A document type that is not in the list becomes "Other" (when there is one); anything
    /// that is not document, reading or scene (including "other") goes to the scene extractor.
    /// </summary>
    private static Route ReadRoute(string json, List<DocumentType> docTypes)
    {
        var node = JsonNode.Parse(json) as JsonObject;
        var kind = (Str(node?["kind"]) ?? "").Trim().ToLowerInvariant();
        var docType = Str(node?["docType"])?.Trim();
        var confidence = Num(node?["confidence"]);

        if (kind == "document")
        {
            var match = docTypes.FirstOrDefault(t => string.Equals(t.Key, docType, StringComparison.OrdinalIgnoreCase))
                        ?? docTypes.FirstOrDefault(t => t.Key == OtherDocType);
            if (match is null)
                return new Route("scene", null, confidence);
            return new Route("document", match.Key, confidence);
        }
        return kind is "reading" or "scene" ? new Route(kind, null, confidence) : new Route("scene", null, confidence);
    }

    /// <summary>
    /// The extractor's answer plus what the code adds: "kind", "router", and fall-backs for the event when the AI left
    /// them out (the document type's usual event, the date and place fields of the document, the capture time and GPS place).
    /// </summary>
    private static PhotoResult Finish(string json, string kind, DocTypeDefinition? def, JsonObject router, PhotoHints hints)
    {
        var result = (JsonNode.Parse(json) as JsonObject) ?? new JsonObject();
        result["kind"] = kind;
        result["router"] = router;

        if ((result["eventHints"] is not JsonArray list || list.Count == 0) && def?.EventHint is string usual)
        {
            result["eventHints"] = new JsonArray(new JsonObject
            {
                ["type"] = usual,
                ["confidence"] = 0.5,
                ["source"] = "documentType",
            });
        }

        JsonObject? fields = null;
        if (result["documents"] is JsonArray docs && docs.Count > 0 && docs[0] is JsonObject first)
            fields = first["fields"] as JsonObject;

        if (string.IsNullOrWhiteSpace(Str(result["eventTime"])))
        {
            var time = FieldText(fields, def?.Date) ?? hints.CapturedAt;
            if (!string.IsNullOrWhiteSpace(time))
                result["eventTime"] = time;
        }
        if (string.IsNullOrWhiteSpace(Str(result["eventPlace"])))
        {
            var place = FieldText(fields, def?.Place) ?? hints.Place;
            if (!string.IsNullOrWhiteSpace(place))
                result["eventPlace"] = place;
        }

        return new PhotoResult(true, result.ToJsonString(), kind, def?.Key);
    }

    private static string? Str(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    private static double? Num(JsonNode? n) => n is JsonValue v && v.TryGetValue<double>(out var d) ? d : null;

    /// <summary>The text of a field in a document's "fields" object (name compared without regard to case).</summary>
    private static string? FieldText(JsonObject? fields, string? name)
    {
        if (fields is null || name is null)
            return null;
        foreach (var p in fields)
        {
            if (string.Equals(p.Key, name, StringComparison.OrdinalIgnoreCase))
                return Str(p.Value);
        }
        return null;
    }
}
