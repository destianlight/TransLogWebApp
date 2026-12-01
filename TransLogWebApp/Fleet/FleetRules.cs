using System.Globalization;
using System.Net;
using System.Text;
using Microsoft.AspNetCore.Html;

namespace TransLogWebApp.Fleet;

/// <summary>Registration plates: upper case, letters and digits only.</summary>
public static class Plates
{
    /// <summary>"llt 587-nw" becomes "LLT587NW".</summary>
    public static string Normalize(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return "";
        var chars = text.Where(char.IsLetterOrDigit).Select(char.ToUpperInvariant);
        return new string(chars.ToArray());
    }

    /// <summary>A normalised plate is 2 to 20 letters or digits, ASCII only.</summary>
    public static bool IsValid(string normalised) =>
        normalised.Length is >= 2 and <= 20 && normalised.All(c => c is (>= 'A' and <= 'Z') or (>= '0' and <= '9'));
}

public enum ExpiryState
{
    /// <summary>No date entered.</summary>
    None,
    Ok,
    DueSoon,
    Expired,
}

/// <summary>What the lists show next to an expiry date.</summary>
public readonly record struct ExpiryInfo(ExpiryState State, string Text)
{
    /// <summary>Bootstrap badge classes; empty when there is nothing to flag.</summary>
    public string BadgeCss => State switch
    {
        ExpiryState.Expired => "text-bg-danger",
        ExpiryState.DueSoon => "text-bg-warning",
        _ => "",
    };
}

public static class Expiry
{
    public const int WarnDays = 30;

    /// <summary>Today in South African time (always UTC+2, no daylight saving).</summary>
    public static DateOnly Today() => DateOnly.FromDateTime(DateTime.UtcNow.AddHours(2));

    public static ExpiryInfo Describe(DateOnly? date, DateOnly today)
    {
        if (date is not DateOnly d)
            return new ExpiryInfo(ExpiryState.None, "");

        var days = d.DayNumber - today.DayNumber;
        if (days < 0)
            return new ExpiryInfo(ExpiryState.Expired, "Expired");
        if (days == 0)
            return new ExpiryInfo(ExpiryState.DueSoon, "Expires today");
        if (days <= WarnDays)
            return new ExpiryInfo(ExpiryState.DueSoon, days == 1 ? "Due tomorrow" : $"Due in {days} days");
        return new ExpiryInfo(ExpiryState.Ok, "");
    }

    public static string Format(DateOnly? date) =>
        date?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "";
}

/// <summary>Draws one expiry line for the lists: "Disc 2026-12-01 [Due in 4 days]".</summary>
public static class ExpiryHtml
{
    /// <summary>Empty when there is no date. Everything written out is encoded.</summary>
    public static IHtmlContent Line(string label, DateOnly? date, DateOnly today)
    {
        if (date is null)
            return HtmlString.Empty;

        var info = Expiry.Describe(date, today);
        var html = new StringBuilder();
        html.Append("<div class=\"small\"><span class=\"text-body-secondary\">")
            .Append(WebUtility.HtmlEncode(label))
            .Append("</span> ")
            .Append(WebUtility.HtmlEncode(Expiry.Format(date)));
        if (info.BadgeCss.Length > 0)
        {
            html.Append(" <span class=\"badge ").Append(info.BadgeCss).Append("\">")
                .Append(WebUtility.HtmlEncode(info.Text)).Append("</span>");
        }
        html.Append("</div>");
        return new HtmlString(html.ToString());
    }
}
