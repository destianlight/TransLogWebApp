using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using TransLogWebApp.Data;

namespace TransLogWebApp.Capture;

/// <summary>Who an upload key belongs to.</summary>
public record KeyOwner(int KeyId, int UserId, int CompanyId);

/// <summary>
/// Per-phone upload keys (see <see cref="UploadKey"/>). The phone gets one while logged in and keeps it; uploads
/// then work with the key alone. Each use moves the expiry to 90 days ahead.
/// </summary>
public class UploadKeys(AppDbContext db)
{
    public const string Header = "X-Upload-Key";

    public static readonly TimeSpan Lifetime = TimeSpan.FromDays(90);

    /// <summary>Makes a new key for a driver. Returns the key itself; only its hash is stored.</summary>
    public async Task<(string Key, DateTime ExpiresAt)> IssueAsync(int userId, int companyId, string? deviceInfo)
    {
        var key = Base64Url(RandomNumberGenerator.GetBytes(32));
        var now = DateTime.UtcNow;
        var row = new UploadKey
        {
            UserId = userId,
            CompanyId = companyId,
            KeyHash = Hash(key),
            CreatedAt = now,
            ExpiresAt = now + Lifetime,
            DeviceInfo = Cut(deviceInfo, 300),
        };
        db.UploadKeys.Add(row);
        await db.SaveChangesAsync();
        return (key, row.ExpiresAt);
    }

    /// <summary>
    /// Checks the key in the request. Null when it is missing, unknown or expired, or when the user or his company is
    /// switched off. A good key gets 90 more days.
    /// </summary>
    public async Task<KeyOwner?> CheckAsync(HttpRequest request)
    {
        var key = request.Headers[Header].ToString();
        if (key.Length is < 20 or > 100)
            return null;

        var hash = Hash(key);
        var now = DateTime.UtcNow;
        var row = await db.UploadKeys.FirstOrDefaultAsync(k => k.KeyHash == hash);
        if (row is null || row.ExpiresAt < now)
            return null;

        var ok = await db.Users.AsNoTracking()
            .AnyAsync(u => u.Id == row.UserId && u.IsActive && u.CompanyId == row.CompanyId && u.Company!.IsActive);
        if (!ok)
            return null;

        // Write at most once an hour, not on every photo.
        if (row.LastUsedAt is null || now - row.LastUsedAt.Value > TimeSpan.FromHours(1))
        {
            row.LastUsedAt = now;
            row.ExpiresAt = now + Lifetime;
            await db.SaveChangesAsync();
        }
        return new KeyOwner(row.Id, row.UserId, row.CompanyId);
    }

    private static string Hash(string key) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)));

    private static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public static string? Cut(string? text, int max)
    {
        text = text?.Trim();
        if (string.IsNullOrEmpty(text))
            return null;
        return text.Length <= max ? text : text[..max];
    }
}
