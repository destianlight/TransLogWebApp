using System.Globalization;
using System.Net;
using Microsoft.AspNetCore.Html;
using Microsoft.EntityFrameworkCore;
using TransLogWebApp.Data;
using TransLogWebApp.Security;

namespace TransLogWebApp.Storage;

/// <summary>What the photo box (Pages/Shared/_PhotoForm.cshtml) needs.</summary>
/// <param name="Camera">"user" (front camera, the person himself) or "environment" (back camera, the office).</param>
public sealed record PhotoBox(int UserId, string? PhotoPath, string Name, string PostUrl, string DoneUrl, string Camera);

/// <summary>
/// Profile photos of users (drivers for now). The browser cuts the centre square from the phone camera or gallery
/// (photo-form.js) and sends one small JPEG (300 px). The server checks it is a JPEG and keeps it as a file under
/// <c>photos/{companyId}/{userId}/{guid}.jpg</c> in the files folder (setting <c>Files:Path</c>, default App_Data/files:
/// IIS never serves App_Data and Deploy never deletes it). Nothing is stored in the database except the path.
/// A new photo replaces the old file.
/// </summary>
public class PhotoService(AppDbContext db, IConfiguration config, IWebHostEnvironment env)
{
    public const int MaxBytes = 150 * 1024;
    public const int MaxSide = 512;

    private string Root => config["Files:Path"] is { Length: > 0 } path ? path : Path.Combine(env.ContentRootPath, "App_Data", "files");

    public string FullPath(string relative) => Path.Combine(Root, relative.Replace('/', Path.DirectorySeparatorChar));

    /// <summary>Reads the file <c>photo</c> from the upload form.</summary>
    public static async Task<(byte[]? Photo, string? Error)> ReadAsync(HttpRequest request)
    {
        if (!request.HasFormContentType)
            return (null, "No photo was sent.");
        var form = await request.ReadFormAsync();
        var photo = form.Files["photo"];
        if (photo is null || photo.Length == 0)
            return (null, "No photo was sent.");
        if (photo.Length > MaxBytes)
            return (null, "The photo is too big.");
        using var ms = new MemoryStream((int)photo.Length);
        await photo.CopyToAsync(ms);
        return (ms.ToArray(), null);
    }

    /// <summary>Stores a new photo for a user tracked by this database context, then removes the old file. Returns an error or null.</summary>
    public async Task<string?> SaveAsync(AppUser user, byte[] photo)
    {
        if (JpegInfo.Read(photo) is not { } size)
            return "That file is not a JPEG photo.";
        if (size.Width > MaxSide || size.Height > MaxSide)
            return "The photo is too big.";

        var relative = string.Create(CultureInfo.InvariantCulture, $"photos/{user.CompanyId ?? 0}/{user.Id}/{Guid.NewGuid():N}.jpg");
        var full = FullPath(relative);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        await System.IO.File.WriteAllBytesAsync(full, photo);

        var old = user.PhotoPath;
        user.PhotoPath = relative;
        await db.SaveChangesAsync();
        DeleteFile(old);
        return null;
    }

    /// <summary>Removes the photo of a user tracked by this database context.</summary>
    public async Task RemoveAsync(AppUser user)
    {
        var old = user.PhotoPath;
        if (old is null)
            return;
        user.PhotoPath = null;
        await db.SaveChangesAsync();
        DeleteFile(old);
    }

    public void DeleteFile(string? relative)
    {
        if (relative is null)
            return;
        try
        {
            System.IO.File.Delete(FullPath(relative));
        }
        catch (IOException)
        {
            // A file that cannot be removed is only wasted space.
        }
    }
}

/// <summary>A round picture for lists and pages: the photo, or the person's initials when there is none.</summary>
public static class Avatars
{
    /// <summary>Address of the photo; the "v" changes with every new photo, so phones may keep each one.</summary>
    public static string Url(int userId, string photoPath) =>
        string.Create(CultureInfo.InvariantCulture, $"/files/user/{userId}?v={Path.GetFileNameWithoutExtension(photoPath)}");

    /// <param name="css">Sets the size: tl-avatar-sm, tl-avatar-lg or tl-avatar-xl.</param>
    public static IHtmlContent Html(int userId, string? photoPath, string name, string css = "tl-avatar-sm")
    {
        var cls = WebUtility.HtmlEncode("tl-avatar " + css);
        if (photoPath is not null)
            return new HtmlString($"<img class=\"{cls}\" src=\"{WebUtility.HtmlEncode(Url(userId, photoPath))}\" alt=\"Photo of {WebUtility.HtmlEncode(name)}\" loading=\"lazy\" />");
        return new HtmlString($"<span class=\"{cls}\" aria-hidden=\"true\">{WebUtility.HtmlEncode(Initials(name))}</span>");
    }

    /// <summary>"Sipho van Wyk" gives "SW"; "Sipho" gives "S".</summary>
    public static string Initials(string name)
    {
        var parts = name.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length switch
        {
            0 => "?",
            1 => parts[0][..1].ToUpperInvariant(),
            _ => (parts[0][..1] + parts[^1][..1]).ToUpperInvariant(),
        };
    }
}

/// <summary>Shows a photo: to the person himself and to every office user of his company.</summary>
public static class PhotoFiles
{
    public static void Map(IEndpointRouteBuilder app) =>
        app.MapGet("/files/user/{id:int}", async (int id, HttpContext ctx, AppDbContext db, PhotoService photos) =>
        {
            var me = ctx.User;
            if (me.GetCompanyId() is not int companyId)
                return Results.NotFound();
            // A driver sees only his own photo; office users see the photos of their own company.
            if (!Roles.Company.Any(me.IsInRole) && me.GetUserId() != id)
                return Results.NotFound();

            var path = await db.Users.AsNoTracking()
                .Where(u => u.Id == id && u.CompanyId == companyId)
                .Select(u => u.PhotoPath)
                .FirstOrDefaultAsync();
            if (path is null)
                return Results.NotFound();

            var full = photos.FullPath(path);
            if (!System.IO.File.Exists(full))
                return Results.NotFound();

            ctx.Response.Headers.CacheControl = "private, max-age=31536000, immutable";
            return Results.File(await System.IO.File.ReadAllBytesAsync(full), "image/jpeg");
        }).RequireAuthorization();
}
