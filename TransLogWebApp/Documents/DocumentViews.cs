using Microsoft.AspNetCore.Mvc.Rendering;
using TransLogWebApp.Data;

namespace TransLogWebApp.Documents;

/// <summary>Part 10a: what the shared list partial (_DocumentList) needs. Office = the company pages; false = a driver's own.</summary>
public sealed record DocListView(
    DocPage Page,
    DocFilter Filter,
    bool Office,
    string BaseUrl,
    List<SelectListItem> Drivers,
    List<SelectListItem> Vehicles,
    List<SelectListItem> Types)
{
    /// <summary>The address of another page of the list with the same filters.</summary>
    public string PageUrl(int page)
    {
        var q = Filter.Query();
        if (page > 1)
            q += (q.Length > 0 ? "&" : "") + $"p={page}";
        return BaseUrl + (q.Length > 0 ? "?" + q : "");
    }

    /// <summary>The address of a document, keeping the filters (for Newer / Older there).</summary>
    public string DocUrl(long id) => DocText.DocUrl(BaseUrl, id, Filter);
}

/// <summary>Part 10a: what the shared document partial (_DocumentView) needs.</summary>
public sealed record DocDetailView(DocDetail Detail, DocFilter Filter, bool Office, string BaseUrl)
{
    public string ListUrl => BaseUrl + (Filter.Any ? "?" + Filter.Query() : "");

    public string DocUrl(long id) => DocText.DocUrl(BaseUrl, id, Filter);

    /// <summary>The event on the timeline (office or driver timeline), on its day.</summary>
    public string? EventUrl
    {
        get
        {
            if (Detail.EventId is not long id)
                return null;
            var day = Detail.EventAt is DateTime at ? $"day={TransLogWebApp.Timeline.TimelineText.Day(at):yyyy-MM-dd}" : "";
            if (Office)
            {
                var who = Detail.Doc.VehicleId is int v ? $"vehicleId={v}" : $"driverId={Detail.Doc.DriverId}";
                return $"/company/timeline?{who}{(day.Length > 0 ? "&" + day : "")}#ev-{id}";
            }
            return $"/driver/timeline{(day.Length > 0 ? "?" + day : "")}#ev-{id}";
        }
    }
}

/// <summary>Part 10a: small texts shared by the document pages.</summary>
public static class DocText
{
    public static string DocUrl(string baseUrl, long id, DocFilter filter) =>
        $"{baseUrl}/{id}" + (filter.Any ? "?" + filter.Query() : "");

    public static string StatusText(ExtractedStatus s) => s switch
    {
        ExtractedStatus.Verified => "Verified",
        ExtractedStatus.Rejected => "Rejected",
        _ => "Read by AI",
    };

    public static string StatusClass(ExtractedStatus s) => s switch
    {
        ExtractedStatus.Verified => "text-bg-success",
        ExtractedStatus.Rejected => "text-bg-danger",
        _ => "text-bg-light border",
    };

    public static string RoleText(DocumentMediaRole r) => r switch
    {
        DocumentMediaRole.Retake => "Retake",
        DocumentMediaRole.Page => "Page",
        _ => "Main photo",
    };

    /// <summary>"2026-12-09 14:32", or only the date when the document shows no time.</summary>
    public static string When(DateTime at) =>
        at.TimeOfDay == TimeSpan.Zero
            ? at.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)
            : at.ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture);
}
