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

    /// <summary>Part 7a1: rand per US dollar, used to show AI costs in rand (system admin pages only).</summary>
    public const string UsdToZar = "Ai.UsdToZar";

    /// <summary>Starting value only (early December 2026); the daily update or a system admin keeps it current.</summary>
    public const decimal DefaultUsdToZar = 16.50m;

    public const string UsdToZarDescription = "Rand per US dollar, used to show AI costs in rand.";

    /// <summary>Part 7a1: "true" = fetch the rate once a day in the background (missing = on).</summary>
    public const string UsdToZarDaily = "Ai.UsdToZarDaily";

    public const string UsdToZarDailyDescription = "Fetch the rand per US dollar rate once a day (Frankfurter, else the European Central Bank).";

    /// <summary>Part 8b: the timeline uses event.match's answer (attach or new) only at this confidence or more (0 to 1); else Review.</summary>
    public const string MatchMinConfidence = "Timeline.MatchMinConfidence";

    public const double DefaultMatchMinConfidence = 0.7;

    public const string MatchMinConfidenceDescription =
        "Timeline (AI matching): the AI's answer is used only at this confidence or more, from 0 to 1. Lower goes to the office for review.";

    /// <summary>Part 8b: a photo whose top event hint is below this confidence (0 to 1) is asked about with event.match.</summary>
    public const string WeakHintConfidence = "Timeline.WeakHintConfidence";

    public const double DefaultWeakHintConfidence = 0.5;

    public const string WeakHintConfidenceDescription =
        "Timeline (AI matching): a photo whose event hint has a confidence below this, from 0 to 1, is matched by the AI instead of the rules.";

    /// <summary>Part 12a: a place needs at least this many confirmed events before the heat map says anything about it.</summary>
    public const string PoiMinSamples = "Poi.MinSamples";

    public const int DefaultPoiMinSamples = 5;

    public const string PoiMinSamplesDescription =
        "Places (heat map): how many confirmed events a place needs before its history is used as a hint (event.match, likely type on a Stop).";

    /// <summary>Part 12a: a bare Stop shows "likely X" only when X has at least this share (0.5 to 1) of the place's confirmed events.</summary>
    public const string PoiStrongShare = "Poi.StrongShare";

    public const double DefaultPoiStrongShare = 0.8;

    public const string PoiStrongShareDescription =
        "Places (heat map): a Stop shows a likely type only when that type has at least this share of the place's confirmed events, from 0.5 to 1.";

    /// <summary>Part 13a: a vehicle's normal km/L is the median of this many of its last good intervals.</summary>
    public const string FuelNormalIntervals = "FuelReport.NormalIntervals";

    public const int DefaultFuelNormalIntervals = 10;

    public const string FuelNormalIntervalsDescription =
        "Fuel report: a vehicle's normal km/L is the median of this many of its last good intervals (fill to fill).";

    /// <summary>Part 13a: an interval more than this percentage above or below the vehicle's normal km/L is orange.</summary>
    public const string FuelNormalBandPercent = "FuelReport.NormalBandPercent";

    public const double DefaultFuelNormalBandPercent = 25;

    public const string FuelNormalBandPercentDescription =
        "Fuel report: an interval is orange when its km/L is more than this percentage above or below the vehicle's normal.";

    /// <summary>Part 13a: a vehicle needs this many good intervals before its normal is used.</summary>
    public const string FuelMinIntervals = "FuelReport.MinIntervals";

    public const int DefaultFuelMinIntervals = 3;

    public const string FuelMinIntervalsDescription =
        "Fuel report: how many good intervals a vehicle needs before intervals are judged against its normal km/L.";

    /// <summary>Part 13a: the slip and dashboard odometers agree when they are at most this percentage apart.</summary>
    public const string FuelOdoMatchPercent = "FuelReport.OdoMatchPercent";

    public const double DefaultFuelOdoMatchPercent = 1;

    public const string FuelOdoMatchPercentDescription =
        "Fuel report: the odometer on a slip and a dashboard reading of the same stop agree when at most this percentage apart; otherwise the dashboard wins and the fill is orange.";

    public const string DistanceCutoffDescription =
        "How close (in metres) GPS points must be to count as the same place. An event type can use a wider distance of its own.";
}

public static class SystemSettingsExtensions
{
    /// <summary>The text value of a setting, or null when it is missing.</summary>
    public static Task<string?> GetSettingAsync(this AppDbContext db, string key) =>
        db.SystemSettings.AsNoTracking().Where(s => s.Key == key).Select(s => (string?)s.Value).FirstOrDefaultAsync();

    /// <summary>Sets a setting (adds it when missing, as one with its own screen). True when the value changed. Call SaveChanges after.</summary>
    public static async Task<bool> SetSettingAsync(this AppDbContext db, string key, string value, string? description = null)
    {
        var row = await db.SystemSettings.FirstOrDefaultAsync(s => s.Key == key);
        if (row is null)
        {
            row = new SystemSetting { Key = key, HasOwnScreen = true, Description = description };
            db.SystemSettings.Add(row);
        }
        else if (row.Value == value)
            return false;
        row.Value = value;
        row.UpdatedAt = DateTime.UtcNow;
        return true;
    }

    /// <summary>Part 8b: the value of a number setting ("0.7", a comma also works), or the fallback when it is missing or not a number.</summary>
    public static async Task<double> GetDoubleSettingAsync(this AppDbContext db, string key, double fallback)
    {
        var value = await db.SystemSettings.AsNoTracking()
            .Where(s => s.Key == key)
            .Select(s => s.Value)
            .FirstOrDefaultAsync();
        return double.TryParse((value ?? "").Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var n) ? n : fallback;
    }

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
