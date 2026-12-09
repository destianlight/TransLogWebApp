using System.Globalization;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.EntityFrameworkCore;
using TransLogWebApp.Ai;
using TransLogWebApp.Data;

namespace TransLogWebApp.Documents;

/// <summary>
/// Part 10a: the filters of the Documents pages. Driver = the driver whose own documents these are (driver pages);
/// DriverId = the driver picked in the office filter. Dates are South African days of the document's own date (or of
/// when it was read, when it shows none).
/// </summary>
public sealed record DocFilter(
    int CompanyId,
    int? Driver = null,
    int? DriverId = null,
    int? VehicleId = null,
    int? TypeId = null,
    DateOnly? From = null,
    DateOnly? To = null,
    ExtractedStatus? Status = null,
    bool Flagged = false,
    string? Search = null)
{
    /// <summary>The filters as a query string (no page number), for links that keep them.</summary>
    public string Query()
    {
        var parts = new List<string>();
        if (DriverId is int d) parts.Add($"driverId={d}");
        if (VehicleId is int v) parts.Add($"vehicleId={v}");
        if (TypeId is int t) parts.Add($"typeId={t}");
        if (From is DateOnly f) parts.Add($"from={f:yyyy-MM-dd}");
        if (To is DateOnly to) parts.Add($"to={to:yyyy-MM-dd}");
        if (Status is ExtractedStatus s) parts.Add($"status={s}");
        if (Flagged) parts.Add("flagged=true");
        if (!string.IsNullOrWhiteSpace(Search)) parts.Add("q=" + Uri.EscapeDataString(Search.Trim()));
        return string.Join("&", parts);
    }

    public bool Any => Query().Length > 0;
}

/// <summary>Part 10a: one row of the list. At = the document's own date (or when it was read), South African time.</summary>
public sealed record DocRow(
    long Id, long CoverMediaId, int Photos, string TypeName, DateTime At, bool HasDocDate, string? Vehicle, string Driver,
    ExtractedStatus Status, bool NeedsReview, List<(string Name, string Value)> Key, long? DuplicateOf);

public sealed record DocTotal(string Name, string Value);

public sealed record DocPage(List<DocRow> Rows, int Total, bool HasMore, int PageNo, List<DocTotal> Totals);

/// <summary>Part 10a: one photo of a document.</summary>
public sealed record DocPhoto(long MediaId, DocumentMediaRole Role, DocumentMediaBy AddedBy, DateTime CapturedAt, string Driver);

/// <summary>Part 10a: one field of a document, by its type's definition. Missing = a needed field the AI did not find.</summary>
public sealed record DocFieldView(string Name, string? Value, bool Required)
{
    public bool Missing => Required && Value is null;
}

/// <summary>Part 10a: everything the document page shows.</summary>
public sealed record DocDetail(
    Document Doc,
    string TypeName,
    string? Vehicle,
    string Driver,
    List<DocFieldView> Fields,
    List<(string Name, string Value)> Extra,
    List<string> Reasons,
    List<DocPhoto> Photos,
    long? EventId,
    DateTime? EventAt,
    string? EventType,
    long? NewerId,
    long? OlderId);

/// <summary>
/// Part 10a: the Documents list and document page, for the office (all the company's documents) and for a driver
/// (only his own; read-only). Totals leave out rejected documents.
/// </summary>
public class DocumentLists(AppDbContext db)
{
    public const int PageSize = 40;

    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    /// <summary>The documents that match the filters.</summary>
    public IQueryable<Document> Filtered(DocFilter f)
    {
        var q = db.Documents.AsNoTracking().Where(d => d.CompanyId == f.CompanyId);
        if (f.Driver is int me)
            q = q.Where(d => d.DriverId == me);
        if (f.DriverId is int driverId)
            q = q.Where(d => d.DriverId == driverId);
        if (f.VehicleId is int vehicleId)
            q = q.Where(d => d.VehicleId == vehicleId);
        if (f.TypeId is int typeId)
            q = q.Where(d => d.DocumentTypeId == typeId);
        if (f.Status is ExtractedStatus status)
            q = q.Where(d => d.Status == status);
        if (f.Flagged)
            q = q.Where(d => d.NeedsReview);
        // DocDate is South African time as printed; CreatedAt is UTC (+2 = South African time).
        if (f.From is DateOnly from)
        {
            var start = from.ToDateTime(TimeOnly.MinValue);
            q = q.Where(d => (d.DocDate ?? d.CreatedAt.AddHours(2)) >= start);
        }
        if (f.To is DateOnly to)
        {
            var end = to.AddDays(1).ToDateTime(TimeOnly.MinValue);
            q = q.Where(d => (d.DocDate ?? d.CreatedAt.AddHours(2)) < end);
        }
        if (!string.IsNullOrWhiteSpace(f.Search))
        {
            var s = f.Search.Trim();
            var compact = s.Replace(" ", "").Replace("-", "");
            long? number = long.TryParse(s, NumberStyles.None, Inv, out var n) ? n : null;
            q = q.Where(d =>
                (number != null && d.Id == number) ||
                d.Text1!.Contains(s) || d.Text2!.Contains(s) || d.Text3!.Contains(s) || d.Text4!.Contains(s) ||
                d.Text5!.Contains(s) || d.Text6!.Contains(s) || d.Text7!.Contains(s) || d.Text8!.Contains(s) ||
                d.Text9!.Contains(s) || d.Text10!.Contains(s) || d.Text11!.Contains(s) || d.Text12!.Contains(s) ||
                (compact.Length > 0 && db.Vehicles.Any(v => v.Id == d.VehicleId &&
                    v.RegistrationNo.Replace(" ", "").Replace("-", "").Contains(compact))));
        }
        return q;
    }

    /// <summary>One page of the list, newest first, with the totals of everything that matches.</summary>
    public async Task<DocPage> PageAsync(DocFilter f, int pageNo, CancellationToken ct = default)
    {
        var q = Filtered(f);
        var total = await q.CountAsync(ct);
        pageNo = Math.Clamp(pageNo, 1, Math.Max(1, (total + PageSize - 1) / PageSize));

        var docs = await q
            .OrderByDescending(d => d.DocDate ?? d.CreatedAt.AddHours(2)).ThenByDescending(d => d.Id)
            .Skip((pageNo - 1) * PageSize)
            .Take(PageSize + 1)
            .ToListAsync(ct);
        var hasMore = docs.Count > PageSize;
        docs = docs.Take(PageSize).ToList();

        var ids = docs.Select(d => d.Id).ToList();
        var photoCounts = await db.DocumentMedia.AsNoTracking()
            .Where(l => ids.Contains(l.DocumentId))
            .GroupBy(l => l.DocumentId)
            .Select(g => new { g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.Key, x => x.Count, ct);
        var types = await TypesByIdAsync(ct);
        var drivers = await DriverNamesAsync(docs.Select(d => d.DriverId), ct);
        var vehicles = await VehicleRegsAsync(docs.Select(d => d.VehicleId), ct);

        var rows = docs.Select(d =>
        {
            var (name, def) = TypeOf(d, types);
            return new DocRow(
                d.Id, d.MediaId, photoCounts.GetValueOrDefault(d.Id, 1), name,
                d.DocDate ?? Sast.FromUtc(d.CreatedAt), d.DocDate is not null,
                d.VehicleId is int v ? vehicles.GetValueOrDefault(v) : null,
                drivers.GetValueOrDefault(d.DriverId, "?"),
                d.Status, d.NeedsReview, KeyFields(d, def),
                DocText.DuplicateOf((d.ReviewReasons ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)));
        }).ToList();

        return new DocPage(rows, total, hasMore, pageNo, await TotalsAsync(q, f, types, ct));
    }

    /// <summary>
    /// The sums under the filters. With one type picked: its money fields and its first number field (litres on a
    /// fuel slip). Otherwise: the count and the main amount (Money1 is the total on every first-release type).
    /// </summary>
    private async Task<List<DocTotal>> TotalsAsync(IQueryable<Document> q, DocFilter f, Dictionary<int, (DocumentType Type, DocTypeDefinition? Def)> types, CancellationToken ct)
    {
        var sums = await q.Where(d => d.Status != ExtractedStatus.Rejected)
            .GroupBy(d => 1)
            .Select(g => new
            {
                Count = g.Count(),
                Money1 = g.Sum(d => d.Money1), Money2 = g.Sum(d => d.Money2), Money3 = g.Sum(d => d.Money3),
                Money4 = g.Sum(d => d.Money4), Money5 = g.Sum(d => d.Money5), Money6 = g.Sum(d => d.Money6),
                Num1 = g.Sum(d => d.Num1), Num2 = g.Sum(d => d.Num2), Num3 = g.Sum(d => d.Num3), Num4 = g.Sum(d => d.Num4),
                Num5 = g.Sum(d => d.Num5), Num6 = g.Sum(d => d.Num6), Num7 = g.Sum(d => d.Num7), Num8 = g.Sum(d => d.Num8),
            })
            .FirstOrDefaultAsync(ct);
        var list = new List<DocTotal>();
        if (sums is null)
            return list;
        list.Add(new("Documents", sums.Count.ToString(Inv) + (f.Status == ExtractedStatus.Rejected ? "" : " (not rejected)")));

        var bySlot = new Dictionary<string, decimal?>
        {
            ["Money1"] = sums.Money1, ["Money2"] = sums.Money2, ["Money3"] = sums.Money3,
            ["Money4"] = sums.Money4, ["Money5"] = sums.Money5, ["Money6"] = sums.Money6,
            ["Num1"] = sums.Num1, ["Num2"] = sums.Num2, ["Num3"] = sums.Num3, ["Num4"] = sums.Num4,
            ["Num5"] = sums.Num5, ["Num6"] = sums.Num6, ["Num7"] = sums.Num7, ["Num8"] = sums.Num8,
        };
        if (f.TypeId is int typeId && types.TryGetValue(typeId, out var t) && t.Def is { } def)
        {
            foreach (var field in def.Fields.Where(x => x.Slot.StartsWith("Money", StringComparison.Ordinal)))
                list.Add(new(field.Name, Rand(bySlot.GetValueOrDefault(field.Slot))));
            if (def.Fields.FirstOrDefault(x => x.Slot.StartsWith("Num", StringComparison.Ordinal)) is { } num)
                list.Add(new(num.Name, Number(bySlot.GetValueOrDefault(num.Slot))));
        }
        else
            list.Add(new("Amount (all types)", Rand(sums.Money1)));
        return list;
    }

    /// <summary>One document with its photos, fields, event and the documents before and after it in the list.</summary>
    public async Task<DocDetail?> DetailAsync(DocFilter f, long id, CancellationToken ct = default)
    {
        var doc = await db.Documents.AsNoTracking().Include(d => d.Lines)
            .FirstOrDefaultAsync(d => d.Id == id && d.CompanyId == f.CompanyId && (f.Driver == null || d.DriverId == f.Driver), ct);
        if (doc is null)
            return null;
        doc.Lines = doc.Lines.OrderBy(l => l.LineNo).ToList();

        var types = await TypesByIdAsync(ct);
        var (typeName, def) = TypeOf(doc, types);
        var fields = (def?.Fields ?? new List<DocField>())
            .Select(x => new DocFieldView(x.Name, DocumentSlots.Show(DocumentSlots.Get(doc, x.Slot)), x.Required))
            .ToList();

        var photos = await db.DocumentMedia.AsNoTracking()
            .Where(l => l.DocumentId == doc.Id)
            .OrderBy(l => l.Seq).ThenBy(l => l.Id)
            .Select(l => new DocPhoto(l.MediaId, l.Role, l.AddedBy, l.Media!.CapturedAt, l.Media.Driver!.FullName))
            .ToListAsync(ct);
        if (photos.Count == 0)
        {
            // Not back-filled yet (the app has not restarted since part 10a): the document's own photo.
            photos.Add(new DocPhoto(doc.MediaId, DocumentMediaRole.Cover, DocumentMediaBy.Ai, doc.CreatedAt, ""));
        }

        // The event of the cover photo (a document belongs to the event of its own photo).
        var ev = await db.EventMedia.AsNoTracking()
            .Where(l => l.MediaId == doc.MediaId && l.Event!.CompanyId == f.CompanyId)
            .Select(l => new { l.EventId, At = (DateTime?)(l.Event!.StartAt ?? l.Event.FirstAt), Type = l.Event.EventType!.Name })
            .FirstOrDefaultAsync(ct);

        // Newer and older in the same order as the list, with the same filters.
        var at = doc.DocDate ?? doc.CreatedAt.AddHours(2);
        var q = Filtered(f);
        var newer = await q
            .Where(d => (d.DocDate ?? d.CreatedAt.AddHours(2)) > at || ((d.DocDate ?? d.CreatedAt.AddHours(2)) == at && d.Id > doc.Id))
            .OrderBy(d => d.DocDate ?? d.CreatedAt.AddHours(2)).ThenBy(d => d.Id)
            .Select(d => (long?)d.Id).FirstOrDefaultAsync(ct);
        var older = await q
            .Where(d => (d.DocDate ?? d.CreatedAt.AddHours(2)) < at || ((d.DocDate ?? d.CreatedAt.AddHours(2)) == at && d.Id < doc.Id))
            .OrderByDescending(d => d.DocDate ?? d.CreatedAt.AddHours(2)).ThenByDescending(d => d.Id)
            .Select(d => (long?)d.Id).FirstOrDefaultAsync(ct);

        var drivers = await DriverNamesAsync(new[] { doc.DriverId }, ct);
        var vehicles = await VehicleRegsAsync(new[] { doc.VehicleId }, ct);
        var reasons = (doc.ReviewReasons ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();

        return new DocDetail(
            doc, typeName,
            doc.VehicleId is int v ? vehicles.GetValueOrDefault(v) : null,
            drivers.GetValueOrDefault(doc.DriverId, "?"),
            fields, ExtraFields(doc.ExtraJson), reasons, photos,
            ev?.EventId, ev?.At, ev?.Type, newer, older);
    }

    // ---- Filter lists ----

    /// <summary>Drivers who have documents (office filter).</summary>
    public async Task<List<SelectListItem>> DriverOptionsAsync(int companyId, CancellationToken ct = default)
    {
        var ids = await db.Documents.AsNoTracking().Where(d => d.CompanyId == companyId).Select(d => d.DriverId).Distinct().ToListAsync(ct);
        return await db.Users.AsNoTracking().Where(u => ids.Contains(u.Id))
            .OrderBy(u => u.FullName)
            .Select(u => new SelectListItem(u.FullName, u.Id.ToString()))
            .ToListAsync(ct);
    }

    /// <summary>Vehicles that have documents (of this driver, on the driver page).</summary>
    public async Task<List<SelectListItem>> VehicleOptionsAsync(int companyId, int? driver, CancellationToken ct = default)
    {
        var ids = await db.Documents.AsNoTracking()
            .Where(d => d.CompanyId == companyId && d.VehicleId != null && (driver == null || d.DriverId == driver))
            .Select(d => d.VehicleId!.Value).Distinct().ToListAsync(ct);
        return await db.Vehicles.AsNoTracking().Where(v => ids.Contains(v.Id))
            .OrderBy(v => v.RegistrationNo)
            .Select(v => new SelectListItem(v.RegistrationNo, v.Id.ToString()))
            .ToListAsync(ct);
    }

    /// <summary>Document types that have documents.</summary>
    public async Task<List<SelectListItem>> TypeOptionsAsync(int companyId, int? driver, CancellationToken ct = default)
    {
        var ids = await db.Documents.AsNoTracking()
            .Where(d => d.CompanyId == companyId && d.DocumentTypeId != null && (driver == null || d.DriverId == driver))
            .Select(d => d.DocumentTypeId!.Value).Distinct().ToListAsync(ct);
        return await db.DocumentTypes.AsNoTracking().Where(t => ids.Contains(t.Id))
            .OrderBy(t => t.Name)
            .Select(t => new SelectListItem(t.Name, t.Id.ToString()))
            .ToListAsync(ct);
    }

    // ---- Helpers ----

    private async Task<Dictionary<int, (DocumentType Type, DocTypeDefinition? Def)>> TypesByIdAsync(CancellationToken ct)
    {
        var rows = await db.DocumentTypes.AsNoTracking().ToListAsync(ct);
        return rows.ToDictionary(t => t.Id, t => (t, DocTypeDefinitions.Parse(t.Definition, out _)));
    }

    private static (string Name, DocTypeDefinition? Def) TypeOf(Document d, Dictionary<int, (DocumentType Type, DocTypeDefinition? Def)> types) =>
        d.DocumentTypeId is int id && types.TryGetValue(id, out var t) ? (t.Type.Name, t.Def) : (d.DocType, null);

    private async Task<Dictionary<int, string>> DriverNamesAsync(IEnumerable<int> ids, CancellationToken ct)
    {
        var list = ids.Distinct().ToList();
        return await db.Users.AsNoTracking().Where(u => list.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.FullName, ct);
    }

    private async Task<Dictionary<int, string>> VehicleRegsAsync(IEnumerable<int?> ids, CancellationToken ct)
    {
        var list = ids.Where(i => i is not null).Select(i => i!.Value).Distinct().ToList();
        return await db.Vehicles.AsNoTracking().Where(v => list.Contains(v.Id)).ToDictionaryAsync(v => v.Id, v => v.RegistrationNo, ct);
    }

    /// <summary>What the list shows of a document: its place, its first amount and its first number (litres, kg …).</summary>
    private static List<(string, string)> KeyFields(Document d, DocTypeDefinition? def)
    {
        var list = new List<(string, string)>();
        if (def is null)
            return list;
        if (def.Place is string place && def.Fields.FirstOrDefault(x => string.Equals(x.Name, place, StringComparison.OrdinalIgnoreCase)) is { } pf
            && DocumentSlots.Show(DocumentSlots.Get(d, pf.Slot)) is string pv)
            list.Add((pf.Name, pv));
        if (def.Fields.FirstOrDefault(x => x.Slot.StartsWith("Money", StringComparison.Ordinal)) is { } mf
            && DocumentSlots.Get(d, mf.Slot) is decimal money)
            list.Add((mf.Name, Rand(money)));
        if (def.Fields.FirstOrDefault(x => x.Slot.StartsWith("Num", StringComparison.Ordinal)) is { } nf
            && DocumentSlots.Get(d, nf.Slot) is decimal num)
            list.Add((nf.Name, Number(num)));
        return list;
    }

    /// <summary>Fields the AI read that are not in the type's definition (ExtraJson "unknownFields").</summary>
    private static List<(string, string)> ExtraFields(string? json)
    {
        var list = new List<(string, string)>();
        if (string.IsNullOrWhiteSpace(json))
            return list;
        try
        {
            if (JsonNode.Parse(json)?["unknownFields"] is JsonObject unknown)
            {
                foreach (var (k, v) in unknown)
                {
                    if (v is not null)
                        list.Add((k, v is JsonValue ? DocumentSlots.Text(v) ?? v.ToJsonString() : v.ToJsonString()));
                }
            }
        }
        catch (System.Text.Json.JsonException)
        {
        }
        return list;
    }

    /// <summary>"R 1 234.50".</summary>
    public static string Rand(decimal? v) => v is decimal n ? "R " + n.ToString("#,##0.00", Inv).Replace(",", " ") : "-";

    /// <summary>"1 234.5".</summary>
    public static string Number(decimal? v) => v is decimal n ? n.ToString("#,##0.###", Inv).Replace(",", " ") : "-";
}
