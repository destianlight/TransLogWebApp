using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using TransLogWebApp.Data;

namespace TransLogWebApp.Capture;

/// <summary>Part 10d: the fingerprint of a photo, to refuse the same picture a second time.</summary>
public static class PhotoHash
{
    public static string Of(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    /// <summary>The phone's fingerprint of the picked file: 64 hex characters, else nothing.</summary>
    public static string? Clean(string? text)
    {
        var s = text?.Trim().ToLowerInvariant();
        return s is { Length: 64 } && s.All(char.IsAsciiHexDigit) ? s : null;
    }

    /// <summary>Fingerprints the photos from before part 10d, at start-up. Safe to run again; a missing file is left.</summary>
    public static async Task BackfillAsync(AppDbContext db, MediaStorage storage, ILogger logger)
    {
        long after = 0;
        var done = 0;
        while (true)
        {
            var batch = await db.Media.AsNoTracking()
                .Where(m => m.Id > after && m.Kind == MediaKind.Photo && m.FileHash == null && m.FilePath != null)
                .OrderBy(m => m.Id)
                .Select(m => new { m.Id, m.FilePath })
                .Take(200)
                .ToListAsync();
            if (batch.Count == 0)
                break;
            foreach (var m in batch)
            {
                after = m.Id;
                try
                {
                    var path = storage.FullPath(m.FilePath!);
                    if (!File.Exists(path))
                        continue;
                    var hash = Of(await File.ReadAllBytesAsync(path));
                    done += await db.Media.Where(x => x.Id == m.Id)
                        .ExecuteUpdateAsync(s => s.SetProperty(x => x.FileHash, hash));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    logger.LogWarning(ex, "Part 10d: could not read the photo of media {Id}.", m.Id);
                }
            }
        }
        if (done > 0)
            logger.LogInformation("Part 10d: {Count} older photos got their fingerprint.", done);
    }
}
