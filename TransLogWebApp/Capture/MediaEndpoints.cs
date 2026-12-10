using System.Globalization;
using Microsoft.EntityFrameworkCore;
using TransLogWebApp.Data;
using TransLogWebApp.Security;
using TransLogWebApp.Storage;

namespace TransLogWebApp.Capture;

/// <summary>
/// The phone's side of capture:
/// <list type="bullet">
/// <item><c>POST /api/driver/upload-key</c> (logged in as a driver): a new upload key for this phone.</item>
/// <item><c>POST /api/driver/media</c> (upload key): one photo, text note (part 6c), voice note (part 6e) or video (part 6f1, its pieces sent first, see VideoChunks) with its details and an optional quick pick (part 6d). Sending the same item again is fine.</item>
/// <item>Part 8d: the same call with kind=marker and marker=stop|onmyway is a Stop or On my way swipe from the home screen (no file).</item>
/// <item><c>POST /api/driver/media/check</c> (upload key): which of the phone's items the server already has.</item>
/// <item><c>GET /api/driver/media/recent</c> (logged in as a driver): his own items of the last 7 days.</item>
/// <item><c>GET /files/media/{id}</c>: the photo, voice note or video (<c>?thumb=1</c> for the preview picture), for the office and the driver himself.</item>
/// </list>
/// </summary>
public static class MediaEndpoints
{
    public const int MaxPhotoBytes = 20 * 1024 * 1024;
    public const int MaxThumbBytes = 300 * 1024;
    public const int MaxTextLength = 2000;

    /// <summary>Part 6e: longest voice note in seconds (the phone stops recording there) and its biggest file.</summary>
    public const int MaxVoiceSec = 120;
    public const int MaxVoiceBytes = 10 * 1024 * 1024;

    /// <summary>Part 6f1: longest video in seconds (the phone stops recording there) and its biggest file.</summary>
    public const int MaxVideoSec = 300;
    public const long MaxVideoBytes = 150L * 1024 * 1024;

    public static void Map(IEndpointRouteBuilder app)
    {
        app.MapPost("/api/driver/upload-key", async (HttpContext ctx, UploadKeys keys) =>
        {
            ctx.Response.Headers.CacheControl = "no-store";
            if (ctx.User.GetUserId() is not int userId || ctx.User.GetCompanyId() is not int companyId)
                return Results.Unauthorized();

            var model = ctx.Request.Headers["Sec-CH-UA-Model"].ToString().Trim('"');
            var appVersion = ctx.Request.Headers["X-App-Version"].ToString();
            var device = string.Join(" | ", new[] { model, appVersion, ctx.Request.Headers.UserAgent.ToString() }.Where(s => s.Length > 0));
            var (key, expiresAt) = await keys.IssueAsync(userId, companyId, device);
            // Part 6b2: the phone keeps the user id with the key, so a key never sends another driver's photos.
            return Results.Json(new { key, expiresAt, userId });
        }).RequireAuthorization(Policies.DriverMember);

        // The key is checked inside (no login cookie needed). IIS allows about 28 MB per request, enough for one photo.
        app.MapPost("/api/driver/media", Upload).AllowAnonymous();

        app.MapPost("/api/driver/media/check", async (HttpContext ctx, UploadKeys keys, AppDbContext db) =>
        {
            ctx.Response.Headers.CacheControl = "no-store";
            if (await keys.CheckAsync(ctx.Request) is not { } owner)
                return Results.Unauthorized();

            var body = await ctx.Request.ReadFromJsonAsync<CheckRequest>();
            var ids = body?.Ids?.Distinct().Take(500).ToList() ?? [];
            var have = await db.Media.AsNoTracking()
                .Where(m => m.DriverId == owner.UserId && ids.Contains(m.ClientId))
                .Select(m => m.ClientId)
                .ToListAsync();
            return Results.Json(new { have });
        }).AllowAnonymous();

        // Part 6b1: the driver's own list (last 7 days), for the media list in the app.
        app.MapGet("/api/driver/media/recent", async (HttpContext ctx, AppDbContext db) =>
        {
            ctx.Response.Headers.CacheControl = "no-store";
            if (ctx.User.GetUserId() is not int userId || ctx.User.GetCompanyId() is not int companyId)
                return Results.Unauthorized();

            var since = DateTime.UtcNow.AddDays(-7);
            var rows = await db.Media.AsNoTracking()
                .Where(m => m.DriverId == userId && m.CompanyId == companyId && m.CapturedAt >= since &&
                            // Part 8d: his own swipes show as small rows; link-change markers stay off the list.
                            (m.Kind != MediaKind.Marker || m.MarkerType == MarkerType.Stop || m.MarkerType == MarkerType.OnMyWay))
                .OrderByDescending(m => m.CapturedAt)
                .Take(200)
                .Select(m => new
                {
                    m.Id,
                    m.ClientId,
                    m.CapturedAt,
                    HasThumb = m.ThumbPath != null,
                    HasGps = m.CapturedLat != null,
                    Vehicle = m.Vehicle != null ? m.Vehicle.RegistrationNo : null,
                    Gallery = m.Source == MediaSource.Gallery,
                    Text = m.ContextText,
                    Pick = m.QuickPickText,
                    m.Kind,
                    m.MarkerType,
                    m.DurationSec,
                })
                .ToListAsync();

            // Times leave as UTC with a "Z", so the phone reads them right.
            var items = rows.Select(r => new
            {
                id = r.Id,
                clientId = r.ClientId,
                capturedAt = DateTime.SpecifyKind(r.CapturedAt, DateTimeKind.Utc),
                hasThumb = r.HasThumb,
                hasGps = r.HasGps,
                vehicle = r.Vehicle,
                gallery = r.Gallery,
                text = r.Text,
                pick = r.Pick,
                kind = r.Kind switch { MediaKind.Text => "text", MediaKind.Voice => "voice", MediaKind.Video => "video", MediaKind.Marker => "marker", _ => "photo" },
                marker = r.MarkerType switch { MarkerType.Stop => "stop", MarkerType.OnMyWay => "onmyway", _ => null },
                duration = r.DurationSec,
            });
            return Results.Json(new { items });
        }).RequireAuthorization(Policies.DriverMember);

        app.MapGet("/files/media/{id:long}", async (long id, HttpContext ctx, AppDbContext db, MediaStorage storage) =>
        {
            var me = ctx.User;
            if (me.GetCompanyId() is not int companyId)
                return Results.NotFound();
            var office = Roles.Company.Any(me.IsInRole);
            var userId = me.GetUserId();

            var row = await db.Media.AsNoTracking()
                .Where(m => m.Id == id && m.CompanyId == companyId && (office || m.DriverId == userId ||
                            // Part 10b: a driver also sees the photos of a document that is his (the office may have moved it to him).
                            db.DocumentMedia.Any(l => l.MediaId == m.Id && l.Document!.DriverId == userId) ||
                            db.Documents.Any(d => d.MediaId == m.Id && d.CompanyId == companyId && d.DriverId == userId)))
                .Select(m => new { m.FilePath, m.ThumbPath, m.ContentType })
                .FirstOrDefaultAsync();
            // A text note has no file.
            if (row is null || row.FilePath is null)
                return Results.NotFound();

            var wantThumb = ctx.Request.Query["thumb"] == "1" && row.ThumbPath is not null;
            if (ctx.Request.Query["thumb"] == "1" && row.ThumbPath is null && !row.ContentType.StartsWith("image/", StringComparison.Ordinal))
                return Results.NotFound();   // part 6e: a voice note has no picture (a video without one neither)
            var full = storage.FullPath(wantThumb ? row.ThumbPath! : row.FilePath);
            if (!File.Exists(full))
                return Results.NotFound();

            // Media never change, so the phone and browser may keep them.
            ctx.Response.Headers.CacheControl = "private, max-age=31536000, immutable";
            // Part 6e: ranges let a player jump around in a voice note.
            return Results.File(full, wantThumb ? "image/jpeg" : row.ContentType, enableRangeProcessing: true);
        }).RequireAuthorization();
    }

    public sealed record CheckRequest(List<Guid>? Ids);

    private static async Task<IResult> Upload(HttpContext ctx, UploadKeys keys, AppDbContext db, MediaStorage storage, ILoggerFactory logs,
        TransLogWebApp.Ai.AiQueueState aiQueue, TransLogWebApp.Timeline.TimelineState timeline)
    {
        ctx.Response.Headers.CacheControl = "no-store";
        if (await keys.CheckAsync(ctx.Request) is not { } owner)
            return Results.Unauthorized();
        if (!ctx.Request.HasFormContentType)
            return Bad("Send the item as a form.");

        var form = await ctx.Request.ReadFormAsync();
        if (!Guid.TryParse(form["clientId"], out var clientId) || clientId == Guid.Empty)
            return Bad("clientId is missing.");

        // Already here (the phone lost the answer last time): say so and keep the first one.
        var existing = await db.Media.AsNoTracking()
            .Where(m => m.DriverId == owner.UserId && m.ClientId == clientId)
            .Select(m => (long?)m.Id)
            .FirstOrDefaultAsync();
        if (existing is long existingId)
        {
            if (form["kind"] == "video")
                VideoChunks.Remove(storage, owner.UserId, clientId);   // pieces left from a lost answer
            return Results.Json(new { id = existingId, duplicate = true });
        }

        // Part 6c: a text note has no file, only the text. Part 6e: a voice note is a sound file.
        var kind = form["kind"].ToString() switch
        {
            "text" => MediaKind.Text,
            "voice" => MediaKind.Voice,
            "video" => MediaKind.Video,
            "marker" => MediaKind.Marker,
            _ => MediaKind.Photo,
        };
        // Part 8d: a swipe on the home screen. Only Stop and On my way come from the phone (link changes are made on the server).
        MarkerType? marker = null;
        if (kind == MediaKind.Marker)
        {
            marker = form["marker"].ToString() switch
            {
                "stop" => MarkerType.Stop,
                "onmyway" => MarkerType.OnMyWay,
                _ => null,
            };
            if (marker is null)
                return Bad("Unknown swipe.");
        }
        var isText = kind == MediaKind.Text;
        byte[]? photo = null, thumb = null, audio = null;
        string? fileHash = null, sourceHash = null;
        (int Width, int Height)? size = null;
        (string ContentType, string Extension)? audioType = null;
        (string ContentType, string Extension)? videoType = null;
        int videoParts = 0;
        long videoBytes = 0;
        double? duration = null;
        string? text = kind == MediaKind.Marker
            ? (marker == MarkerType.Stop ? "Stop" : "On my way")
            : UploadKeys.Cut(form["text"], MaxTextLength);
        // Part 6d: an optional quick pick of the same kind (photo or text; voice notes have none).
        var pick = kind is MediaKind.Voice or MediaKind.Marker ? null : await QuickPicks.ResolveAsync(db, owner.CompanyId, kind, form["quickPickId"]);
        if (isText)
        {
            // A text note is its text, its quick pick, or both.
            if (string.IsNullOrWhiteSpace(text) && pick is null)
                return Bad("The note is empty.");
        }
        else if (kind == MediaKind.Voice)
        {
            var file = form.Files["file"];
            if (file is null || file.Length == 0)
                return Bad("No voice note was sent.");
            if (file.Length > MaxVoiceBytes)
                return Bad("The voice note is too big.");
            audio = await ReadAll(file);
            audioType = AudioInfo.Read(audio);
            if (audioType is null)
                return Bad("That file is not a voice recording.");
            // The phone measures the length; anything odd is left empty rather than refused.
            duration = Num(form["duration"]) is double d && d > 0 && d <= MaxVoiceSec + 10 ? Math.Round(d, 1) : null;
        }
        else if (kind == MediaKind.Video)
        {
            // Part 6f1: the pieces came first (VideoChunks); here they are checked, and put together below.
            if (!int.TryParse(form["chunks"], out videoParts) || videoParts < 1 || videoParts > VideoChunks.MaxChunks)
                return Bad("The video is too long.");
            if (await VideoChunks.CheckAsync(storage, owner.UserId, clientId, videoParts) is not { } parts)
                // Not "refused": the phone sends the missing pieces again and retries.
                return Results.Json(new { error = "Some video pieces are missing. They will be sent again.", missing = true }, statusCode: StatusCodes.Status409Conflict);
            if (parts.Bytes > MaxVideoBytes)
                return Bad("The video is too big.");
            videoType = VideoInfo.Read(parts.Head);
            if (videoType is null)
                return Bad("That file is not a video.");
            videoBytes = parts.Bytes;
            duration = Num(form["duration"]) is double d && d > 0 && d <= MaxVideoSec + 15 ? Math.Round(d, 1) : null;
        }
        else if (kind == MediaKind.Marker)
        {
            // Part 8d: nothing more to read; its time and position are the swipe's.
        }
        else
        {
            var file = form.Files["file"];
            if (file is null || file.Length == 0)
                return Bad("No photo was sent.");
            if (file.Length > MaxPhotoBytes)
                return Bad("The photo is too big.");
            photo = await ReadAll(file);
            if (JpegInfo.Read(photo) is not { } jpeg)
                return Bad("That file is not a JPEG photo.");
            size = jpeg;

            // Part 10d: the same picture is stored once per company. A retry of the same item was answered above.
            fileHash = PhotoHash.Of(photo);
            sourceHash = PhotoHash.Clean(form["sourceHash"]);
            var sentAt = await db.Media.AsNoTracking()
                .Where(x => x.CompanyId == owner.CompanyId && x.Kind == MediaKind.Photo &&
                            (x.FileHash == fileHash || (sourceHash != null && x.SourceHash == sourceHash)))
                .OrderBy(x => x.Id)
                .Select(x => (DateTime?)x.UploadedAt)
                .FirstOrDefaultAsync();
            if (sentAt is DateTime first)
                // The phone shows this text on the item as "Not accepted".
                return Bad(string.Create(CultureInfo.InvariantCulture,
                    $"This photo was already sent on {TransLogWebApp.Ai.Sast.FromUtc(first):d MMM yyyy HH:mm}."));
        }

        // The phone's small preview picture (photos, and part 6f1 videos).
        if (kind is MediaKind.Photo or MediaKind.Video)
        {
            var thumbFile = form.Files["thumb"];
            if (thumbFile is { Length: > 0 and <= MaxThumbBytes })
            {
                thumb = await ReadAll(thumbFile);
                if (JpegInfo.Read(thumb) is null)
                    thumb = null;
            }
        }

        var now = DateTime.UtcNow;
        // A missing time, or one far in the future (phone clock wrong), becomes the upload time.
        var capturedAt = Time(form["capturedAt"]) is DateTime c && c <= now.AddMinutes(10) ? c : now;

        // The vehicle the driver had at that moment, from the link history.
        var vehicleId = await VehicleAtAsync(db, owner.UserId, capturedAt);

        var baseName = MediaStorage.BaseName(owner.CompanyId, now, clientId);
        var m = new Media
        {
            CompanyId = owner.CompanyId,
            DriverId = owner.UserId,
            VehicleId = vehicleId,
            ClientId = clientId,
            Kind = kind,
            Source = kind == MediaKind.Photo && form["source"] == "gallery" ? MediaSource.Gallery : MediaSource.Camera,
            FilePath = kind switch
            {
                MediaKind.Text or MediaKind.Marker => null,
                MediaKind.Voice => baseName + audioType!.Value.Extension,
                MediaKind.Video => baseName + videoType!.Value.Extension,
                _ => baseName + ".jpg",
            },
            ThumbPath = thumb is null ? null : baseName + "_t.jpg",
            ContentType = kind switch
            {
                MediaKind.Marker => "",
                MediaKind.Text => "text/plain",
                MediaKind.Voice => audioType!.Value.ContentType,
                MediaKind.Video => videoType!.Value.ContentType,
                _ => "image/jpeg",
            },
            Bytes = kind switch
            {
                MediaKind.Marker => 0,
                MediaKind.Text => System.Text.Encoding.UTF8.GetByteCount(text ?? ""),
                MediaKind.Voice => audio!.Length,
                MediaKind.Video => videoBytes,
                _ => photo!.Length,
            },
            DurationSec = duration,
            Width = size?.Width,
            Height = size?.Height,
            FileHash = fileHash,
            SourceHash = sourceHash,
            CapturedAt = capturedAt,
            CapturedLat = Lat(form["lat"]),
            CapturedLng = Lng(form["lng"]),
            GpsAccuracy = Num(form["accuracy"]),
            GpsAltitude = Num(form["altitude"]),
            GpsAltitudeAccuracy = Num(form["altitudeAccuracy"]),
            GpsHeading = Num(form["heading"]),
            GpsSpeed = Num(form["speed"]),
            GpsAt = Time(form["gpsAt"]),
            ExifTime = kind == MediaKind.Photo ? LocalTime(form["exifTime"]) : null,
            ExifLat = kind == MediaKind.Photo ? Lat(form["exifLat"]) : null,
            ExifLng = kind == MediaKind.Photo ? Lng(form["exifLng"]) : null,
            UploadedAt = now,
            ContextText = string.IsNullOrWhiteSpace(text) ? null : text,
            QuickPickId = pick?.Id,
            QuickPickText = pick?.Text,
            // Part 8d: a swipe needs no AI: it goes straight to the timeline.
            Status = kind == MediaKind.Marker ? MediaStatus.Analysed : MediaStatus.New,
            MarkerType = marker,
            MarkerJson = kind == MediaKind.Marker ? "{\"by\":\"driver\",\"from\":\"swipe\"}" : null,
            AppVersion = UploadKeys.Cut(form["appVersion"], 40),
            UploadKeyId = owner.KeyId,
        };
        // A position needs both halves.
        if (m.CapturedLat is null || m.CapturedLng is null)
        {
            m.CapturedLat = null;
            m.CapturedLng = null;
        }
        if (m.ExifLat is null || m.ExifLng is null)
        {
            m.ExifLat = null;
            m.ExifLng = null;
        }

        // Files first: a row never points at a missing file.
        if (photo is not null)
            await storage.WriteAsync(m.FilePath!, photo);
        if (audio is not null)
            await storage.WriteAsync(m.FilePath!, audio);
        if (videoParts > 0)
            await VideoChunks.AssembleAsync(storage, owner.UserId, clientId, videoParts, m.FilePath!);
        if (thumb is not null)
            await storage.WriteAsync(m.ThumbPath!, thumb);

        // GPS upgrade: the item and its fixes in the GPS log are stored together, or not at all.
        await using (var tx = await db.Database.BeginTransactionAsync())
        {
            db.Media.Add(m);
            try
            {
                await db.SaveChangesAsync();
            }
            catch (DbUpdateException)
            {
                await tx.RollbackAsync();
                db.ChangeTracker.Clear();
                // The same item arrived twice at the same moment: the other request stored it (same file names).
                var other = await db.Media.AsNoTracking()
                    .Where(x => x.DriverId == owner.UserId && x.ClientId == clientId)
                    .Select(x => (long?)x.Id)
                    .FirstOrDefaultAsync();
                if (other is long otherId)
                    return Results.Json(new { id = otherId, duplicate = true });
                throw;
            }

            await AddGpsFixesAsync(db, m, now);
            await tx.CommitAsync();
        }

        // Part 6f1: the video is stored, so its pieces can go.
        if (videoParts > 0)
            VideoChunks.Remove(storage, owner.UserId, clientId);

        // Part 6d: count the pick for the driver's own order (only for a new item, never for a resend).
        if (pick is not null)
        {
            try
            {
                await QuickPicks.RecordUseAsync(db, pick.Value.Id, owner.UserId, now);
            }
            catch (Exception ex)
            {
                logs.CreateLogger("Media").LogWarning(ex, "Could not count quick pick {Pick} for media {Id}.", pick.Value.Id, m.Id);
            }
        }

        try
        {
            await storage.WriteDetailsAsync(baseName, m);
        }
        catch (IOException ex)
        {
            // The row and photo are safe; the details file is only a copy.
            logs.CreateLogger("Media").LogWarning(ex, "Could not write the details file for media {Id}.", m.Id);
        }

        // Part 9a: a video can meet a "must have a video" check of the truck's events around that time (videos are not on
        // the timeline yet): those events are checked again by the timeline worker.
        if (kind == MediaKind.Video && m.VehicleId is int videoVehicle)
        {
            var near = m.CapturedAt + TimeSpan.FromMinutes(15);
            var back = m.CapturedAt - TimeSpan.FromHours(48);
            await db.Events.Where(e => e.VehicleId == videoVehicle && e.FirstAt <= near && e.LastAt >= back)
                .ExecuteUpdateAsync(s => s.SetProperty(e => e.ChecksAt, (DateTime?)null));
            timeline.Wake();
        }

        // Part 7a3: a new photo wakes the AI worker (it queues the photo itself when the AI is on).
        if (kind == MediaKind.Photo)
            aiQueue.Wake();
        // Part 8d: a swipe wakes the timeline worker.
        if (kind == MediaKind.Marker)
            timeline.Wake();

        return Results.Json(new { id = m.Id, duplicate = false, vehicle = vehicleId is not null });
    }

    /// <summary>
    /// GPS upgrade: writes the item's positions to the GPS log and links them to the item.
    /// Capture = where the phone was (GPS time, else the capture time). Exif = the position inside a gallery photo,
    /// only when the photo also has its own date (a position without a time is no use to the log).
    /// The Media row keeps its own GPS columns for now, so older items and today's pages work as before.
    /// </summary>
    private static async Task AddGpsFixesAsync(AppDbContext db, Media m, DateTime now)
    {
        GpsFix? capture = null, exif = null;
        if (m.CapturedLat is double lat && m.CapturedLng is double lng)
        {
            var at = m.GpsAt is DateTime g && g <= now.AddMinutes(10) ? g : m.CapturedAt;
            capture = new GpsFix
            {
                CompanyId = m.CompanyId,
                DriverId = m.DriverId,
                VehicleId = at == m.CapturedAt ? m.VehicleId : await VehicleAtAsync(db, m.DriverId, at),
                Source = GpsSource.Capture,
                RecordedAt = at,
                ReceivedAt = now,
                Lat = lat,
                Lng = lng,
                Accuracy = m.GpsAccuracy,
                Altitude = m.GpsAltitude,
                AltitudeAccuracy = m.GpsAltitudeAccuracy,
                Speed = m.GpsSpeed,
                Heading = m.GpsHeading,
                MediaId = m.Id,
            };
            db.GpsFixes.Add(capture);
        }
        if (m.ExifLat is double elat && m.ExifLng is double elng && m.ExifTime is DateTime exifLocal)
        {
            // The photo's own date is the phone's local time: South Africa is always UTC+2.
            var at = DateTime.SpecifyKind(exifLocal.AddHours(-2), DateTimeKind.Utc);
            exif = new GpsFix
            {
                CompanyId = m.CompanyId,
                DriverId = m.DriverId,
                VehicleId = await VehicleAtAsync(db, m.DriverId, at),
                Source = GpsSource.Exif,
                RecordedAt = at,
                ReceivedAt = now,
                Lat = elat,
                Lng = elng,
                MediaId = m.Id,
            };
            db.GpsFixes.Add(exif);
        }
        if (capture is null && exif is null)
            return;

        await db.SaveChangesAsync();
        m.CaptureGpsFixId = capture?.Id;
        m.ExifGpsFixId = exif?.Id;
        await db.SaveChangesAsync();
    }

    /// <summary>The vehicle a driver was linked to at a moment, from the link history.</summary>
    private static Task<int?> VehicleAtAsync(AppDbContext db, int driverId, DateTime at) =>
        db.DriverVehicleLinks.AsNoTracking()
            .Where(l => l.DriverId == driverId && l.LinkedAt <= at && (l.UnlinkedAt == null || l.UnlinkedAt > at))
            .OrderByDescending(l => l.LinkedAt)
            .Select(l => (int?)l.VehicleId)
            .FirstOrDefaultAsync();

    private static IResult Bad(string message) => Results.BadRequest(new { error = message });

    private static async Task<byte[]> ReadAll(IFormFile file)
    {
        using var ms = new MemoryStream((int)file.Length);
        await file.CopyToAsync(ms);
        return ms.ToArray();
    }

    private static double? Num(string? s) =>
        double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) && double.IsFinite(d) ? d : null;

    private static double? Lat(string? s) => Num(s) is double d && d is >= -90 and <= 90 ? d : null;

    private static double? Lng(string? s) => Num(s) is double d && d is >= -180 and <= 180 ? d : null;

    /// <summary>An ISO 8601 time with its zone (the phone sends toISOString()), as UTC.</summary>
    private static DateTime? Time(string? s) =>
        DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var t) ? t.UtcDateTime : null;

    /// <summary>A time without a zone, kept as written ("2026-12-02T14:32:10").</summary>
    private static DateTime? LocalTime(string? s) =>
        DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.None, out var t) ? DateTime.SpecifyKind(t, DateTimeKind.Unspecified) : null;
}
