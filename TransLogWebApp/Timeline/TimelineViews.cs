using TransLogWebApp.Ai;
using TransLogWebApp.Data;

namespace TransLogWebApp.Timeline;

/// <summary>
/// Part 8c: what the batch partial (_TimelineBatch) needs. Office = the office feed (links to Media, review flags, checks);
/// CanEdit = Owner, Admin or Manager (the Correct button). MoreUrl is the address of the next batch without the cursor.
/// PrevDay: the South African day of the event shown just above this batch (so the day heading is not repeated).
/// Part 9a: CheckUrl is where the checklist's "Mark done" / "Not needed" forms post (office, CanEdit only).
/// </summary>
public sealed record TimelineBatchView(FeedBatch Batch, bool Office, bool CanEdit, string MoreUrl, string EditUrl, DateOnly? PrevDay,
    string? CheckUrl = null);

/// <summary>Part 8c: what the correction panel (_TimelineEdit) needs.</summary>
public sealed record TimelineEditView(
    long EventId, int TypeId, bool IsMoment, DateTime? StartAt, DateTime? EndAt, bool IsLocked, bool Confirmed,
    List<EventType> Types, List<MoveTarget> Targets, List<(long Id, string Label)> Items, string ReturnQuery);

/// <summary>Part 8c: small helpers shared by the timeline views.</summary>
public static class TimelineText
{
    public static string Time(DateTime utc) => Sast.FromUtc(utc).ToString("HH:mm");

    public static string DayTime(DateTime utc) => Sast.FromUtc(utc).ToString("d MMM HH:mm");

    public static DateOnly Day(DateTime utc) => DateOnly.FromDateTime(Sast.FromUtc(utc));

    public static string DayHeading(DateOnly day)
    {
        var today = Sast.Today();
        if (day == today)
            return "Today";
        if (day == today.AddDays(-1))
            return "Yesterday";
        return day.ToString(day.Year == today.Year ? "dddd d MMMM" : "dddd d MMMM yyyy");
    }

    /// <summary>"2 h 5 min", "35 min", "0 min".</summary>
    public static string Length(TimeSpan span)
    {
        if (span < TimeSpan.Zero)
            span = TimeSpan.Zero;
        if (span.TotalDays >= 1)
            return $"{(int)span.TotalDays} d {span.Hours} h";
        return span.TotalHours >= 1 ? $"{(int)span.TotalHours} h {span.Minutes} min" : $"{(int)span.TotalMinutes} min";
    }

    /// <summary>The value for an &lt;input type="datetime-local"&gt;, in South African time.</summary>
    public static string Input(DateTime? utc) => utc is DateTime t ? Sast.FromUtc(t).ToString("yyyy-MM-ddTHH:mm") : "";

    /// <summary>One of six colours per event group (border and dot), by the group's id.</summary>
    public static string GroupClass(int groupId) => $"tl-evg{Math.Abs(groupId) % 6}";

    /// <summary>Part 8d: the same colour as <see cref="GroupClass"/>, for the map pins (keep in step with timeline.css).</summary>
    public static string GroupColour(int groupId) => (Math.Abs(groupId) % 6) switch
    {
        0 => "#C2410C",
        1 => "#2563EB",
        2 => "#16A34A",
        3 => "#9333EA",
        4 => "#DC2626",
        _ => "#64748B",
    };

    public static string MarkerText(MarkerType? marker, string? text) => marker switch
    {
        MarkerType.Stop => "Stop",
        MarkerType.OnMyWay => "On my way",
        _ => string.IsNullOrWhiteSpace(text) ? marker?.ToString() ?? "Marker" : text,
    };

    public static string Source(TimeSource source) => source switch
    {
        TimeSource.Gps => "from the GPS log",
        TimeSource.Marker => "from a swipe or link change",
        TimeSource.NextEvent => "when the next event started",
        TimeSource.Office => "set by the office",
        TimeSource.Media => "time of a photo",
        _ => "",
    };

    public static string MapUrl(double lat, double lng) =>
        string.Create(System.Globalization.CultureInfo.InvariantCulture, $"https://www.google.com/maps?q={lat:0.000000},{lng:0.000000}");
}
