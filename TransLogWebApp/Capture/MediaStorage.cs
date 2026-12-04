using System.Globalization;
using System.Text.Json;
using TransLogWebApp.Data;

namespace TransLogWebApp.Capture;

/// <summary>
/// Keeps media files on disk in the files folder (setting <c>Files:Path</c>, default App_Data/files: IIS never serves
/// App_Data and Deploy never deletes it):
/// <c>media/{companyId}/{yyyy-MM}/{clientId}.jpg</c>, the phone's preview as <c>{clientId}_t.jpg</c>, and every detail
/// of the row as <c>{clientId}.json</c> next to it (a text note has only the .json), so the files can be understood without the database.
/// Files are written once and never changed.
/// </summary>
public class MediaStorage(IConfiguration config, IWebHostEnvironment env)
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private string Root => config["Files:Path"] is { Length: > 0 } path ? path : Path.Combine(env.ContentRootPath, "App_Data", "files");

    public string FullPath(string relative) => Path.Combine(Root, relative.Replace('/', Path.DirectorySeparatorChar));

    /// <summary>Folder and file name start for a new item, for example <c>media/3/2026-12/9f1c…</c>.</summary>
    public static string BaseName(int companyId, DateTime uploadedAt, Guid clientId) =>
        string.Create(CultureInfo.InvariantCulture, $"media/{companyId}/{uploadedAt:yyyy-MM}/{clientId:N}");

    /// <summary>Writes the bytes to a new file. An existing file is replaced (only after a failed earlier try).</summary>
    public async Task WriteAsync(string relative, byte[] bytes)
    {
        var full = FullPath(relative);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        await File.WriteAllBytesAsync(full, bytes);
    }

    /// <summary>Writes the details of a stored item next to its file.</summary>
    public Task WriteDetailsAsync(string baseName, Media m)
    {
        var details = new
        {
            m.Id,
            m.CompanyId,
            m.DriverId,
            m.VehicleId,
            m.ClientId,
            Kind = m.Kind.ToString(),
            Source = m.Source.ToString(),
            m.FilePath,
            m.ThumbPath,
            m.ContentType,
            m.Bytes,
            m.Width,
            m.Height,
            m.CapturedAt,
            m.CapturedLat,
            m.CapturedLng,
            m.GpsAccuracy,
            m.GpsAltitude,
            m.GpsAltitudeAccuracy,
            m.GpsHeading,
            m.GpsSpeed,
            m.GpsAt,
            m.ExifTime,
            m.ExifLat,
            m.ExifLng,
            m.UploadedAt,
            m.ContextText,
            m.QuickPickId,
            m.QuickPickText,
            m.DurationSec,
            m.AppVersion,
            m.CaptureGpsFixId,
            m.ExifGpsFixId,
        };
        return File.WriteAllTextAsync(FullPath(baseName + ".json"), JsonSerializer.Serialize(details, JsonOptions));
    }

    /// <summary>
    /// For now (to be replaced later): removes every file of a media item for good: the file, the preview and the
    /// details file. The folder name comes from the upload time, as when it was stored.
    /// </summary>
    public void DeleteAllFiles(Media m)
    {
        TryDelete(m.FilePath);
        TryDelete(m.ThumbPath);
        TryDelete(BaseName(m.CompanyId, m.UploadedAt, m.ClientId) + ".json");
    }

    public void TryDelete(string? relative)
    {
        if (relative is null)
            return;
        try
        {
            File.Delete(FullPath(relative));
        }
        catch (IOException)
        {
            // Only wasted space.
        }
    }
}
