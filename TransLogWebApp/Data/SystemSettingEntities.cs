using System.ComponentModel.DataAnnotations;
using System.Globalization;
using Microsoft.EntityFrameworkCore;

namespace TransLogWebApp.Data;

/// <summary>
/// One setting that applies to all of TransLog, kept by TransLog (system admin) only. Key and value, both text.
/// A setting with HasOwnScreen = true is shown in its own group on the Settings page with its own checks, so it is
/// left out of the plain "Other settings" section.
/// </summary>
public class SystemSetting
{
    [MaxLength(100)]
    public string Key { get; set; } = "";

    [MaxLength(1000)]
    public string Value { get; set; } = "";

    /// <summary>True = a fixed part of the Settings page manages it, so the generic section hides it.</summary>
    public bool HasOwnScreen { get; set; }

    /// <summary>What the setting does, in plain words.</summary>
    [MaxLength(300)]
    public string? Description { get; set; }

    /// <summary>UTC.</summary>
    public DateTime UpdatedAt { get; set; }
}

/// <summary>The setting keys the code knows about, with their defaults.</summary>
public static class SettingKeys
{
    /// <summary>Metres. How close two GPS points must be to count as the same place. An event type may override it.</summary>
    public const string DistanceCutoffMetres = "DistanceCutoffMetres";

    public const int DefaultDistanceCutoffMetres = 300;

    /// <summary>Allowed range for the global cut-off and for an event type's own cut-off.</summary>
    public const int MinDistanceMetres = 10;

    public const int MaxDistanceMetres = 5000;

    public const string DistanceCutoffDescription =
        "How close (in metres) GPS points must be to count as the same place. An event type can use a wider distance of its own.";
}

public static class SystemSettingsExtensions
{
    /// <summary>The value of a whole-number setting, or the fallback when it is missing or not a number.</summary>
    public static async Task<int> GetIntSettingAsync(this AppDbContext db, string key, int fallback)
    {
        var value = await db.SystemSettings.AsNoTracking()
            .Where(s => s.Key == key)
            .Select(s => s.Value)
            .FirstOrDefaultAsync();
        return int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : fallback;
    }
}
