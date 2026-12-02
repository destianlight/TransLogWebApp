using System.Globalization;
using Microsoft.EntityFrameworkCore;
using TransLogWebApp.Data;

namespace TransLogWebApp.Capture;

/// <summary>
/// Part 6f1: a video is too big for one request (IIS allows about 28 MB), so the phone sends it in pieces first and
/// then posts the item to <c>/api/driver/media</c> like any other, with the number of pieces. A broken signal resumes:
/// the phone asks which pieces are here and sends only the missing ones.
/// <list type="bullet">
/// <item><c>GET /api/driver/media/chunks/{clientId}</c> (upload key): <c>{ received: [0, 1, …], done }</c>.</item>
/// <item><c>POST /api/driver/media/chunks/{clientId}?index=n&amp;total=N</c> (upload key): one piece as a form upload, field <c>part</c> (POST, not PUT: IIS often blocks PUT; form, not raw bytes: the web firewall blocks application/octet-stream).</item>
/// </list>
/// Pieces wait in <c>uploads/{driverId}/{clientId}/</c> under the files folder and are removed once the video is put together.
/// </summary>
public static class VideoChunks
{
    /// <summary>Biggest piece accepted (the phone sends 2 MB).</summary>
    public const int MaxChunkBytes = 4 * 1024 * 1024;

    /// <summary>Most pieces for one video.</summary>
    public const int MaxChunks = 80;

    public static void Map(IEndpointRouteBuilder app)
    {
        app.MapGet("/api/driver/media/chunks/{clientId:guid}", async (Guid clientId, HttpContext ctx, UploadKeys keys, AppDbContext db, MediaStorage storage) =>
        {
            ctx.Response.Headers.CacheControl = "no-store";
            if (await keys.CheckAsync(ctx.Request) is not { } owner)
                return Results.Unauthorized();
            if (await db.Media.AnyAsync(m => m.DriverId == owner.UserId && m.ClientId == clientId))
                return Results.Json(new { received = Array.Empty<int>(), done = true });
            return Results.Json(new { received = Received(storage, owner.UserId, clientId), done = false });
        }).AllowAnonymous();

        app.MapPost("/api/driver/media/chunks/{clientId:guid}", async (Guid clientId, HttpContext ctx, UploadKeys keys, AppDbContext db, MediaStorage storage) =>
        {
            ctx.Response.Headers.CacheControl = "no-store";
            if (await keys.CheckAsync(ctx.Request) is not { } owner)
                return Results.Unauthorized();
            if (!int.TryParse(ctx.Request.Query["index"], out var index) || !int.TryParse(ctx.Request.Query["total"], out var total) ||
                total < 1 || total > MaxChunks || index < 0 || index >= total)
                return Results.BadRequest(new { error = "This video is too long or the piece number is wrong." });
            // Already put together (the phone lost the answer): nothing more to do.
            if (await db.Media.AnyAsync(m => m.DriverId == owner.UserId && m.ClientId == clientId))
                return Results.Json(new { ok = true, done = true });

            // Part 6f1a: the piece comes as a form upload (field "part"). A raw application/octet-stream body is
            // refused with 403 by the web firewall in front of the site, so the phone no longer sends it that way.
            // A raw body is still read when one gets through.
            using var ms = new MemoryStream();
            if (ctx.Request.HasFormContentType)
            {
                var form = await ctx.Request.ReadFormAsync();
                if (form.Files.GetFile("part") is not { } upload)
                    return Results.BadRequest(new { error = "The video piece is missing." });
                if (upload.Length > MaxChunkBytes)
                    return Results.Json(new { error = "A video piece is too big." }, statusCode: StatusCodes.Status413PayloadTooLarge);
                await using var s = upload.OpenReadStream();
                await s.CopyToAsync(ms);
            }
            else
            {
                // Read at most one byte more than allowed, to tell a piece that is too big.
                var buffer = new byte[81920];
                int read;
                while ((read = await ctx.Request.Body.ReadAsync(buffer)) > 0)
                {
                    ms.Write(buffer, 0, read);
                    if (ms.Length > MaxChunkBytes)
                        return Results.Json(new { error = "A video piece is too big." }, statusCode: StatusCodes.Status413PayloadTooLarge);
                }
            }
            if (ms.Length == 0)
                return Results.BadRequest(new { error = "An empty video piece was sent." });

            var dir = Folder(storage, owner.UserId, clientId);
            Directory.CreateDirectory(dir);
            var file = PartPath(dir, index);
            var tmp = file + ".tmp";
            await File.WriteAllBytesAsync(tmp, ms.ToArray());
            File.Move(tmp, file, overwrite: true);
            return Results.Json(new { ok = true, done = false });
        }).AllowAnonymous();
    }

    private static string Folder(MediaStorage storage, int userId, Guid clientId) =>
        storage.FullPath(string.Create(CultureInfo.InvariantCulture, $"uploads/{userId}/{clientId:N}"));

    private static string PartPath(string dir, int index) =>
        Path.Combine(dir, index.ToString("D4", CultureInfo.InvariantCulture) + ".part");

    /// <summary>The piece numbers already here.</summary>
    public static int[] Received(MediaStorage storage, int userId, Guid clientId)
    {
        var dir = Folder(storage, userId, clientId);
        if (!Directory.Exists(dir))
            return [];
        return Directory.GetFiles(dir, "*.part")
            .Select(f => int.TryParse(Path.GetFileNameWithoutExtension(f), NumberStyles.None, CultureInfo.InvariantCulture, out var i) ? i : -1)
            .Where(i => i >= 0)
            .Order()
            .ToArray();
    }

    /// <summary>
    /// Checks that pieces 0 to total-1 are all here. Returns their size together and the first bytes of the video
    /// (to tell its type), or null when one is missing.
    /// </summary>
    public static async Task<(long Bytes, byte[] Head)?> CheckAsync(MediaStorage storage, int userId, Guid clientId, int total)
    {
        var dir = Folder(storage, userId, clientId);
        long bytes = 0;
        for (var i = 0; i < total; i++)
        {
            var f = new FileInfo(PartPath(dir, i));
            if (!f.Exists)
                return null;
            bytes += f.Length;
        }
        var head = new byte[16];
        await using (var s = File.OpenRead(PartPath(dir, 0)))
        {
            var n = await s.ReadAtLeastAsync(head, head.Length, throwOnEndOfStream: false);
            if (n < head.Length)
                Array.Resize(ref head, n);
        }
        return (bytes, head);
    }

    /// <summary>Puts the pieces together into the video file (relative to the files folder), then removes them.</summary>
    public static async Task AssembleAsync(MediaStorage storage, int userId, Guid clientId, int total, string relative)
    {
        var dir = Folder(storage, userId, clientId);
        var full = storage.FullPath(relative);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        var tmp = full + ".tmp";
        await using (var outStream = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
        {
            for (var i = 0; i < total; i++)
            {
                await using var part = new FileStream(PartPath(dir, i), FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
                await part.CopyToAsync(outStream);
            }
        }
        File.Move(tmp, full, overwrite: true);
    }

    /// <summary>Removes the pieces of a video (after it is stored). Failures are left for a later clean-up.</summary>
    public static void Remove(MediaStorage storage, int userId, Guid clientId)
    {
        try
        {
            var dir = Folder(storage, userId, clientId);
            if (Directory.Exists(dir))
                Directory.Delete(dir, recursive: true);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
