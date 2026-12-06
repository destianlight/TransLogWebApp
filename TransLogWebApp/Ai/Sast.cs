using System.Globalization;

namespace TransLogWebApp.Ai;

/// <summary>South African time. South Africa has no daylight saving: always UTC+2.</summary>
public static class Sast
{
    public static DateTime FromUtc(DateTime utc) => utc.AddHours(2);

    public static DateOnly Today() => DateOnly.FromDateTime(DateTime.UtcNow.AddHours(2));

    /// <summary>UTC time of 00:00 South African time on that day.</summary>
    public static DateTime DayStartUtc(DateOnly day) =>
        DateTime.SpecifyKind(day.ToDateTime(TimeOnly.MinValue).AddHours(-2), DateTimeKind.Utc);

    /// <summary>"2026-12-06", or null.</summary>
    public static DateOnly? ParseDay(string? text) =>
        DateOnly.TryParseExact((text ?? "").Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;
}
