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
    /// <summary>Part 10b: the editor's part (office only; empty on the driver's page).</summary>
    public DocEditorInfo? Editor { get; init; }

    /// <summary>Part 10b: where a button posts to (a handler of the document page, keeping the filters).</summary>
    public string PostUrl(string handler) =>
        $"{BaseUrl}/{Detail.Doc.Id}?handler={handler}" + (Filter.Any ? "&" + Filter.Query() : "");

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

/// <summary>
/// Part 10b: what the office document page needs to change a document. Editing = the form is shown (Edit button, or
/// the form came back with an error). Pending = the AI is still to read it again (the type it reads it as, or "").
/// </summary>
public sealed record DocEditorInfo(
    bool CanEdit,
    bool CanReopen,
    bool Editing,
    string? Pending,
    TransLogWebApp.Ai.DocTypeDefinition? Def,
    DocEditInput Input,
    List<SelectListItem> Types,
    List<SelectListItem> Vehicles,
    List<SelectListItem> Drivers,
    List<DocLogView> History,
    string? VerifiedBy,
    string? EditedBy,
    string? Error,
    string? VehicleHint = null);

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

    /// <summary>Part 10b: what happened, for the history.</summary>
    public static string ActionText(DocumentLogAction a) => a switch
    {
        DocumentLogAction.Edited => "Edited",
        DocumentLogAction.Verified => "Verified",
        DocumentLogAction.Reopened => "Reopened",
        DocumentLogAction.Rejected => "Rejected",
        DocumentLogAction.Restored => "Put back",
        DocumentLogAction.ReadAgainAsked => "Read again asked",
        DocumentLogAction.ReadByAi => "Read by the AI",
        DocumentLogAction.Deleted => "Deleted",
        _ => a.ToString(),
    };

    /// <summary>Part 10c: the document this one was flagged as a possible duplicate of, or null.</summary>
    public static long? DuplicateOf(IEnumerable<string> reasons)
    {
        const string start = "Possible duplicate of document ";
        foreach (var r in reasons)
        {
            if (!r.StartsWith(start, StringComparison.Ordinal))
                continue;
            // Part 10d: "… document 12 (same date and amount)."
            var digits = new string(r[start.Length..].TakeWhile(char.IsAsciiDigit).ToArray());
            if (long.TryParse(digits, out var id))
                return id;
        }
        return null;
    }

    /// <summary>Part 10b: the kind of box a slot gets on the edit form.</summary>
    public static string InputType(string slot) =>
        slot.StartsWith("Date", StringComparison.Ordinal) ? "datetime-local" : "text";

    /// <summary>Part 10b: numbers get a text box with the number keyboard ("1 234,50" is fine too).</summary>
    public static bool IsNumber(string slot) =>
        slot.StartsWith("Money", StringComparison.Ordinal) || slot.StartsWith("Num", StringComparison.Ordinal);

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
