using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using TransLogWebApp.Ai;
using TransLogWebApp.Data;
using TransLogWebApp.Documents;
using TransLogWebApp.Security;

namespace TransLogWebApp.Pages.Company.Documents;

/// <summary>
/// Part 10a: one document: its photos (main photo, retakes, pages), its fields and lines, why it was flagged, and its
/// event. Newer and Older go through the list with the same filters.
/// Part 10b: the editor: Edit (fields, lines, vehicle, driver), Save / Save &amp; verify / Save, verify &amp; next,
/// Verify, Reopen, Reject, Put back, Read again (maybe as another type), and the history.
/// </summary>
public class DetailsModel(DocumentLists lists, DocumentEditor editor, AppDbContext db) : PageModel
{
    [BindProperty(SupportsGet = true)] public int? DriverId { get; set; }
    [BindProperty(SupportsGet = true)] public int? VehicleId { get; set; }
    [BindProperty(SupportsGet = true)] public int? TypeId { get; set; }
    [BindProperty(SupportsGet = true)] public DateOnly? From { get; set; }
    [BindProperty(SupportsGet = true)] public DateOnly? To { get; set; }
    [BindProperty(SupportsGet = true)] public ExtractedStatus? Status { get; set; }
    [BindProperty(SupportsGet = true)] public bool Flagged { get; set; }
    [BindProperty(SupportsGet = true, Name = "q")] public string? Search { get; set; }

    /// <summary>Part 10b: ?edit=1 opens the form.</summary>
    [BindProperty(SupportsGet = true)] public bool Edit { get; set; }

    public DocDetailView View { get; private set; } = null!;

    private DocFilter Filter(int companyId) =>
        new(companyId, null, DriverId, VehicleId, TypeId, From, To, Status, Flagged, Search);

    public async Task<IActionResult> OnGetAsync(long id, CancellationToken ct)
    {
        if (User.GetCompanyId() is not int companyId)
            return NotFound();
        return await ShowAsync(companyId, id, null, null, ct);
    }

    // ---- Part 10b: the editor ----

    /// <summary>then: "verify" = save and verify; "next" = save, verify and open the next document of the list.</summary>
    public async Task<IActionResult> OnPostSaveAsync(long id, [FromForm] DocEditInput input, [FromForm] string? then, CancellationToken ct)
    {
        if (Who() is not (int companyId, int userId, string name))
            return NotFound();
        if (!DocumentEditor.CanEdit(User))
            return Forbid();

        // The next document is worked out before saving (a filter on status may leave this one out afterwards).
        long? next = null;
        if (then == "next" && await lists.DetailAsync(Filter(companyId), id, ct) is { } before)
            next = before.OlderId;

        var saved = await editor.SaveAsync(companyId, id, input, userId, name, ct);
        if (!saved.Ok)
        {
            if (saved.Error == DocumentEditor.ChangedMessage)
                return Done(id, saved, edit: true);
            ModelState.Clear();
            return await ShowAsync(companyId, id, input, saved.Error, ct);
        }
        if (then is "verify" or "next")
        {
            var verified = await editor.VerifyAsync(companyId, id, saved.Stamp, userId, name, ct);
            if (!verified.Ok)
                return Done(id, verified);
            var message = (saved.Message == "Nothing changed." ? "" : saved.Message + " ") + verified.Message;
            if (then == "next" && next is long n)
            {
                TempData["Message"] = message + " This is the next document.";
                return Redirect(DocText.DocUrl("/company/documents", n, Filter(companyId)));
            }
            return Done(id, new DocEditResult(null, message + (then == "next" ? " That was the last one in the list." : "")));
        }
        return Done(id, saved);
    }

    public Task<IActionResult> OnPostVerifyAsync(long id, [FromForm] long stamp, CancellationToken ct) =>
        ActAsync(id, false, (c, u, n) => editor.VerifyAsync(c, id, stamp, u, n, ct));

    public Task<IActionResult> OnPostReopenAsync(long id, [FromForm] long stamp, [FromForm] string? reason, CancellationToken ct) =>
        ActAsync(id, true, (c, u, n) => editor.ReopenAsync(c, id, stamp, reason, u, n, ct));

    public Task<IActionResult> OnPostRejectAsync(long id, [FromForm] long stamp, [FromForm] string? reason, CancellationToken ct) =>
        ActAsync(id, false, (c, u, n) => editor.RejectAsync(c, id, stamp, reason, u, n, ct));

    public Task<IActionResult> OnPostRestoreAsync(long id, [FromForm] long stamp, CancellationToken ct) =>
        ActAsync(id, false, (c, u, n) => editor.RestoreAsync(c, id, stamp, u, n, ct));

    public Task<IActionResult> OnPostReadAgainAsync(long id, [FromForm] long stamp, [FromForm] int readTypeId, CancellationToken ct) =>
        ActAsync(id, false, (c, u, n) => editor.ReadAgainAsync(c, id, stamp, readTypeId, u, n, ct));

    /// <summary>Part 10c: delete the document and its photos for good, then back to the list.</summary>
    public async Task<IActionResult> OnPostDeleteAsync(long id, [FromForm] long stamp, CancellationToken ct)
    {
        if (Who() is not (int companyId, int userId, string name))
            return NotFound();
        if (!DocumentEditor.CanEdit(User))
            return Forbid();
        var result = await editor.DeleteAsync(companyId, id, stamp, userId, name, ct);
        if (!result.Ok)
            return Done(id, result);
        TempData["Message"] = result.Message;
        var filter = Filter(companyId);
        return Redirect("/company/documents" + (filter.Any ? "?" + filter.Query() : ""));
    }

    // ---- Helpers ----

    private (int CompanyId, int UserId, string Name)? Who() =>
        User.GetCompanyId() is int c && User.GetUserId() is int u ? (c, u, User.GetFullName()) : null;

    private async Task<IActionResult> ActAsync(long id, bool reopen, Func<int, int, string, Task<DocEditResult>> action)
    {
        if (Who() is not (int companyId, int userId, string name))
            return NotFound();
        if (!(reopen ? DocumentEditor.CanReopen(User) : DocumentEditor.CanEdit(User)))
            return Forbid();
        return Done(id, await action(companyId, userId, name));
    }

    private IActionResult Done(long id, DocEditResult r, bool edit = false)
    {
        if (r.Ok)
            TempData["Message"] = r.Message;
        else
            TempData["Error"] = r.Error;
        var url = DocText.DocUrl("/company/documents", id, Filter(User.GetCompanyId() ?? 0));
        if (edit)
            url += (url.Contains('?') ? "&" : "?") + "edit=true";
        return Redirect(url);
    }

    /// <summary>The page; with input and error when a save came back with a mistake (the form keeps what was typed).</summary>
    private async Task<IActionResult> ShowAsync(int companyId, long id, DocEditInput? input, string? error, CancellationToken ct)
    {
        var filter = Filter(companyId);
        if (await lists.DetailAsync(filter, id, ct) is not { } detail)
            return NotFound();

        var doc = detail.Doc;
        var type = doc.DocumentTypeId is int typeId ? await db.DocumentTypes.AsNoTracking().FirstOrDefaultAsync(t => t.Id == typeId, ct) : null;
        var def = type is null ? null : DocTypeDefinitions.Parse(type.Definition, out _);
        var canEdit = DocumentEditor.CanEdit(User);
        var pending = await editor.PendingReadAsync(doc, ct);

        // Part 11b: no vehicle on the document, but its registration matches a vehicle: offered in the form (saved only on Save).
        var suggested = canEdit && input is null ? await editor.SuggestVehicleAsync(doc, def, companyId, ct) : null;
        var formInput = input ?? DocEditInput.From(doc, def);
        if (suggested is { } sv && input is null)
            formInput.VehicleId = sv.Id;

        var info = new DocEditorInfo(
            canEdit,
            DocumentEditor.CanReopen(User),
            Editing: canEdit && doc.Status == ExtractedStatus.Extracted && pending is null && (Edit || input is not null),
            pending,
            def,
            formInput,
            canEdit ? await editor.TypeChoicesAsync(doc.DocumentTypeId, ct) : [],
            canEdit ? await editor.VehicleChoicesAsync(companyId, doc.VehicleId, ct) : [],
            canEdit ? await editor.DriverChoicesAsync(companyId, doc.DriverId, ct) : [],
            await editor.HistoryAsync(companyId, doc.Id, ct),
            await editor.UserNameAsync(doc.VerifiedByUserId, ct),
            await editor.UserNameAsync(doc.EditedByUserId, ct),
            error,
            suggested?.Registration);
        if (input is not null)
            info.Input.Stamp = doc.Stamp;

        View = new DocDetailView(detail, filter, Office: true, "/company/documents") { Editor = info };
        return Page();
    }
}
