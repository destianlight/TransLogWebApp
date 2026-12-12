using System.Globalization;
using System.Text;
using Microsoft.EntityFrameworkCore;
using TransLogWebApp.Ai;
using TransLogWebApp.Data;

namespace TransLogWebApp.Documents;

/// <summary>
/// Part 11b: the filters of the expense report. Driver = the driver whose own expenses these are (driver page, locked);
/// DriverId and VehicleId = the office filters; NoVehicle = only documents with no vehicle. Dates are South African days of
/// the document's own date (or of when it was read). ByGroup = totals per Group instead of per category. Category or
/// Group (with ByGroup) = the row that was tapped, to list its documents.
/// </summary>
public sealed record ExpenseFilter(
    int CompanyId,
    int? Driver = null,
    int? DriverId = null,
    int? VehicleId = null,
    bool NoVehicle = false,
    DateOnly? From = null,
    DateOnly? To = null,
    bool ByGroup = false,
    string? Pick = null)
{
    /// <summary>The filters as a query string, with or without the picked row.</summary>
    public string Query(bool withPick = true, bool? byGroup = null)
    {
        var parts = new List<string>();
        if (DriverId is int d) parts.Add($"driverId={d}");
        if (NoVehicle) parts.Add("vehicleId=none");
        else if (VehicleId is int v) parts.Add($"vehicleId={v}");
        if (From is DateOnly f) parts.Add($"from={f:yyyy-MM-dd}");
        if (To is DateOnly t) parts.Add($"to={t:yyyy-MM-dd}");
        if (byGroup ?? ByGroup) parts.Add("by=group");
        if (withPick && !string.IsNullOrEmpty(Pick)) parts.Add("pick=" + Uri.EscapeDataString(Pick));
        return string.Join("&", parts);
    }
}

/// <summary>Part 11b: one counted piece of a document: a line, or the document (or what is left of it after its lines).</summary>
public sealed record ExpensePart(
    long DocumentId, DateTime At, string? Vehicle, string Driver, string TypeName, string? DocNo, string? Place,
    string? Item, string Category, string Group, decimal Amount, ExtractedStatus Status);

/// <summary>Part 11b: one row of the totals (a category, or a Group).</summary>
public sealed record ExpenseSum(string Name, string? Group, int Documents, decimal Amount);

/// <summary>Part 11b: one document behind a tapped row, with its amount in that row.</summary>
public sealed record ExpenseDoc(
    long DocumentId, DateTime At, string? Vehicle, string Driver, string TypeName, string? Place, decimal Amount,
    ExtractedStatus Status, bool NeedsReview);

public sealed record ExpenseResult(List<ExpenseSum> Rows, decimal Total, int Documents, List<ExpenseDoc> Picked, List<ExpensePart> Parts)
{
    /// <summary>Part 11c: the groups in the order of the category list (for the chart colours and stacks).</summary>
    public List<string> GroupOrder { get; init; } = [];
}

/// <summary>
/// Part 11b: the expense report ("TransLog Expense Report Plan"). Only document types with an "expense" rule count.
/// Each line with a total counts under its own category; a document with no lines counts in full under its own
/// category; whatever is left of the total after the lines goes to the document's category, so the report always adds
/// up to the documents. Rejected documents never count; unchecked and approved ones do. Amounts incl. VAT.
/// </summary>
public class ExpenseReport(AppDbContext db)
{
    public const string NoCategory = "No category";
    public const string NotListed = "Not in the list";

    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    /// <summary>The default period: this month so far (South African days).</summary>
    public static (DateOnly From, DateOnly To) ThisMonth()
    {
        var today = DateOnly.FromDateTime(Sast.FromUtc(DateTime.UtcNow));
        return (new DateOnly(today.Year, today.Month, 1), today);
    }

    public async Task<ExpenseResult> RunAsync(ExpenseFilter f, CancellationToken ct = default)
    {
        var types = (await db.DocumentTypes.AsNoTracking().ToListAsync(ct))
            .Select(t => (Type: t, Def: DocTypeDefinitions.Parse(t.Definition, out _)))
            .Where(x => x.Def?.Expense is not null)
            .ToDictionary(x => x.Type.Id, x => x);
        var typeIds = types.Keys.ToList();

        var q = db.Documents.AsNoTracking().Include(d => d.Lines)
            .Where(d => d.CompanyId == f.CompanyId && d.DocumentTypeId != null && typeIds.Contains(d.DocumentTypeId.Value) &&
                        d.Status != ExtractedStatus.Rejected);
        if (f.Driver is int me)
            q = q.Where(d => d.DriverId == me);
        if (f.DriverId is int driverId)
            q = q.Where(d => d.DriverId == driverId);
        if (f.NoVehicle)
            q = q.Where(d => d.VehicleId == null);
        else if (f.VehicleId is int vehicleId)
            q = q.Where(d => d.VehicleId == vehicleId);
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
        var docs = await q.ToListAsync(ct);

        var cats = await db.ExpenseCategories.AsNoTracking().ToListAsync(ct);
        var catOf = cats.ToDictionary(c => c.Name, c => c, StringComparer.OrdinalIgnoreCase);
        var names = cats.Select(c => c.Name).ToList();
        var driverIds = docs.Select(d => d.DriverId).Distinct().ToList();
        var drivers = await db.Users.AsNoTracking().Where(u => driverIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.FullName, ct);
        var vehicleIds = docs.Where(d => d.VehicleId != null).Select(d => d.VehicleId!.Value).Distinct().ToList();
        var vehicles = await db.Vehicles.AsNoTracking().Where(v => vehicleIds.Contains(v.Id)).ToDictionaryAsync(v => v.Id, v => v.RegistrationNo, ct);

        var parts = new List<ExpensePart>();
        foreach (var d in docs)
        {
            var (type, def) = types[d.DocumentTypeId!.Value];
            var rule = def!.Expense!;
            var amountField = def.Fields.First(x => x.Name == rule.Amount);
            var total = DocumentSlots.Get(d, amountField.Slot) as decimal?;

            var header = rule.CategoryField is string cf && def.Fields.FirstOrDefault(x => x.Name == cf) is { } catField
                ? DocumentSlots.Get(d, catField.Slot) as string
                : rule.Category;
            header = string.IsNullOrWhiteSpace(header) ? NoCategory : ExpenseCategoryList.Canonical(header, names)!.Trim();

            var at = d.DocDate ?? Sast.FromUtc(d.CreatedAt);
            var vehicle = d.VehicleId is int v ? vehicles.GetValueOrDefault(v) : null;
            var driver = drivers.GetValueOrDefault(d.DriverId, "?");
            var docNo = def.Fields.Where(x => x.Name.EndsWith("No", StringComparison.Ordinal) && x.Slot.StartsWith("Text", StringComparison.Ordinal))
                .Select(x => DocumentSlots.Get(d, x.Slot) as string).FirstOrDefault(x => !string.IsNullOrWhiteSpace(x));
            var place = def.Place is string p && def.Fields.FirstOrDefault(x => x.Name == p) is { } pf ? DocumentSlots.Get(d, pf.Slot) as string : null;

            ExpensePart Part(string? item, string category, decimal amount) =>
                new(d.Id, at, vehicle, driver, type.Name, docNo, place, item, category,
                    catOf.TryGetValue(category, out var c) ? c.Group : NotListed, amount, d.Status);

            var lines = rule.Lines ? d.Lines.Where(l => l.LineTotal is not null).OrderBy(l => l.LineNo).ToList() : new List<DocumentLine>();
            var sumLines = 0m;
            foreach (var l in lines)
            {
                var cat = string.IsNullOrWhiteSpace(l.Category) ? header : ExpenseCategoryList.Canonical(l.Category, names)!.Trim();
                parts.Add(Part(l.Description ?? $"Line {l.LineNo}", cat, l.LineTotal!.Value));
                sumLines += l.LineTotal.Value;
            }
            // What is left of the total after the lines (all of it when there are no lines).
            var rest = (total ?? sumLines) - sumLines;
            if (Math.Abs(rest) >= 0.005m)
                parts.Add(Part(lines.Count == 0 ? null : "Rest of the document", header, rest));
        }

        // Rows in the order of the category list; categories not in the list last.
        int Order(string name) => catOf.TryGetValue(name, out var c) ? c.SortOrder : int.MaxValue;
        var rows = f.ByGroup
            ? parts.GroupBy(x => x.Group, StringComparer.OrdinalIgnoreCase)
                .Select(g => (Sort: g.Min(x => Order(x.Category)), Row: new ExpenseSum(g.First().Group, null, g.Select(x => x.DocumentId).Distinct().Count(), g.Sum(x => x.Amount))))
                .OrderBy(x => x.Sort).ThenBy(x => x.Row.Name).Select(x => x.Row).ToList()
            : parts.GroupBy(x => x.Category, StringComparer.OrdinalIgnoreCase)
                .Select(g => (Sort: Order(g.Key), Row: new ExpenseSum(g.First().Category, g.First().Group, g.Select(x => x.DocumentId).Distinct().Count(), g.Sum(x => x.Amount))))
                .OrderBy(x => x.Sort).ThenBy(x => x.Row.Name).Select(x => x.Row).ToList();

        var picked = new List<ExpenseDoc>();
        if (!string.IsNullOrEmpty(f.Pick))
        {
            var byId = docs.ToDictionary(d => d.Id);
            picked = PickedParts(parts, f)
                .GroupBy(x => x.DocumentId)
                .Select(g => new ExpenseDoc(g.Key, g.First().At, g.First().Vehicle, g.First().Driver, g.First().TypeName, g.First().Place,
                    g.Sum(x => x.Amount), g.First().Status, byId[g.Key].NeedsReview))
                .OrderByDescending(x => x.At).ThenByDescending(x => x.DocumentId)
                .ToList();
        }

        var groupOrder = parts.GroupBy(x => x.Group, StringComparer.OrdinalIgnoreCase)
            .OrderBy(g => g.Min(x => Order(x.Category))).ThenBy(g => g.Key)
            .Select(g => g.First().Group).ToList();
        return new ExpenseResult(rows, parts.Sum(x => x.Amount), parts.Select(x => x.DocumentId).Distinct().Count(), picked, parts)
        {
            GroupOrder = groupOrder,
        };
    }

    /// <summary>
    /// Part 11c: the data for the charts, as json for expense-charts.js: the donut (the rows of the table, the small ones
    /// together), the bars over time per day / week / month (from the period's length) stacked by group, and (office) the
    /// bars per vehicle stacked by group. Links = where a tap on a slice goes (the row's documents).
    /// </summary>
    public static string ChartJson(ExpenseResult r, ExpenseFilter f, bool office, Func<string, string> pickLink)
    {
        var groups = r.GroupOrder;
        var total = r.Total;

        // Donut: slices of 3% or more, the rest as "Smaller ones" (not a link).
        var slices = new List<object>();
        var small = 0m;
        foreach (var row in r.Rows)
        {
            if (total > 0 && row.Amount > 0 && row.Amount / total >= 0.03m)
                slices.Add(new { label = row.Name, group = f.ByGroup ? row.Name : row.Group, value = row.Amount, link = pickLink(row.Name) });
            else
                small += row.Amount;
        }
        if (small > 0)
            slices.Add(new { label = "Smaller ones", group = (string?)null, value = small, link = (string?)null });

        // Bars over time: the bucket size from the period's length.
        var from = f.From ?? (r.Parts.Count > 0 ? DateOnly.FromDateTime(r.Parts.Min(x => x.At)) : DateOnly.FromDateTime(DateTime.Today));
        var to = f.To ?? (r.Parts.Count > 0 ? DateOnly.FromDateTime(r.Parts.Max(x => x.At)) : from);
        var days = to.DayNumber - from.DayNumber + 1;
        var unit = days <= 14 ? "day" : days <= 92 ? "week" : "month";
        DateOnly Bucket(DateOnly d) => unit switch
        {
            "day" => d,
            "week" => d.AddDays(-(((int)d.DayOfWeek + 6) % 7)),
            _ => new DateOnly(d.Year, d.Month, 1),
        };
        var buckets = new List<DateOnly>();
        for (var b = Bucket(from); b <= to; b = unit switch { "day" => b.AddDays(1), "week" => b.AddDays(7), _ => b.AddMonths(1) })
            buckets.Add(b);
        if (buckets.Count > 400)
            buckets = buckets.Take(400).ToList();
        var labels = buckets.Select(b => unit switch
        {
            "month" => b.ToString("MMM yyyy", Inv),
            _ => b.ToString("d MMM", Inv),
        }).ToList();
        var index = buckets.Select((b, i) => (b, i)).ToDictionary(x => x.b, x => x.i);
        var time = groups.Select(g =>
        {
            var values = new decimal[buckets.Count];
            foreach (var p in r.Parts.Where(x => string.Equals(x.Group, g, StringComparison.OrdinalIgnoreCase)))
            {
                if (index.TryGetValue(Bucket(DateOnly.FromDateTime(p.At)), out var i))
                    values[i] += p.Amount;
            }
            return new { group = g, values };
        }).ToList();

        // Bars per vehicle (office): the 15 that cost the most, stacked by group.
        object? perVehicle = null;
        if (office)
        {
            var top = r.Parts.GroupBy(x => x.Vehicle ?? "No vehicle")
                .Select(g => new { Name = g.Key, Sum = g.Sum(x => x.Amount) })
                .OrderByDescending(x => x.Sum).Take(15).Select(x => x.Name).ToList();
            perVehicle = new
            {
                labels = top,
                series = groups.Select(g => new
                {
                    group = g,
                    values = top.Select(v => r.Parts.Where(x => (x.Vehicle ?? "No vehicle") == v &&
                                                                string.Equals(x.Group, g, StringComparison.OrdinalIgnoreCase))
                        .Sum(x => x.Amount)).ToList(),
                }).ToList(),
            };
        }

        return System.Text.Json.JsonSerializer.Serialize(new
        {
            groups,
            donut = slices,
            time = new { unit, labels, series = time },
            vehicles = perVehicle,
        });
    }

    /// <summary>The parts of the tapped row (all parts when no row is picked).</summary>
    public static IEnumerable<ExpensePart> PickedParts(IEnumerable<ExpensePart> parts, ExpenseFilter f) =>
        string.IsNullOrEmpty(f.Pick)
            ? parts
            : parts.Where(x => string.Equals(f.ByGroup ? x.Group : x.Category, f.Pick, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// The counted pieces as a CSV file that opens cleanly in Excel: UTF-8 with BOM, commas, "." decimals, one row per
    /// line (or document). Only the tapped row's pieces when one is picked.
    /// </summary>
    public static byte[] Csv(ExpenseResult r, ExpenseFilter f, bool withDriver)
    {
        var sb = new StringBuilder();
        var head = new List<string> { "Date", "Vehicle" };
        if (withDriver) head.Add("Driver");
        head.AddRange(["Document type", "Document no", "Supplier / place", "Item", "Category", "Group", "Amount (R incl. VAT)", "Document id", "Status"]);
        sb.AppendLine(string.Join(",", head.Select(Cell)));
        foreach (var p in PickedParts(r.Parts, f).OrderBy(x => x.At).ThenBy(x => x.DocumentId))
        {
            var row = new List<string> { p.At.ToString("yyyy-MM-dd HH:mm", Inv), p.Vehicle ?? "No vehicle" };
            if (withDriver) row.Add(p.Driver);
            row.AddRange([p.TypeName, p.DocNo ?? "", p.Place ?? "", p.Item ?? "", p.Category, p.Group,
                p.Amount.ToString("0.00", Inv), p.DocumentId.ToString(Inv), DocText.StatusText(p.Status)]);
            sb.AppendLine(string.Join(",", row.Select(Cell)));
        }
        return new UTF8Encoding(encoderShouldEmitUTF8Identifier: true).GetPreamble()
            .Concat(Encoding.UTF8.GetBytes(sb.ToString())).ToArray();
    }

    /// <summary>One CSV cell: quoted when needed; a leading = + - @ is made safe so Excel does not run it as a formula.</summary>
    private static string Cell(string value)
    {
        var v = value ?? "";
        if (v.Length > 0 && "=+-@".Contains(v[0]) && !decimal.TryParse(v, NumberStyles.Number, Inv, out _))
            v = "'" + v;
        return v.IndexOfAny([',', '"', '\n', '\r']) >= 0 ? "\"" + v.Replace("\"", "\"\"") + "\"" : v;
    }
}

/// <summary>Part 11b: what the shared report partial (_ExpenseReport) needs. Office = the company page; false = a driver's own.</summary>
public sealed record ExpenseView(
    ExpenseResult Result,
    ExpenseFilter Filter,
    bool Office,
    string BaseUrl,
    string DocumentsUrl,
    List<Microsoft.AspNetCore.Mvc.Rendering.SelectListItem> Drivers,
    List<Microsoft.AspNetCore.Mvc.Rendering.SelectListItem> Vehicles);

/// <summary>Part 11b: reads the report's query string (shared by the office and driver pages).</summary>
public static class ExpenseQuery
{
    public static ExpenseFilter Read(int companyId, int? driver, int? driverId, string? vehicleId, DateOnly? from, DateOnly? to, string? by, string? pick)
    {
        if (from is null && to is null)
            (from, to) = ExpenseReport.ThisMonth();
        var noVehicle = string.Equals(vehicleId, "none", StringComparison.OrdinalIgnoreCase);
        int? vehicle = !noVehicle && int.TryParse(vehicleId, out var v) ? v : null;
        return new ExpenseFilter(companyId, driver, driver is null ? driverId : null, vehicle, noVehicle, from, to,
            string.Equals(by, "group", StringComparison.OrdinalIgnoreCase), string.IsNullOrWhiteSpace(pick) ? null : pick.Trim());
    }

    public static string FileName(ExpenseFilter f) =>
        $"expenses {f.From:yyyy-MM-dd} to {f.To:yyyy-MM-dd}{(f.Pick is string p ? " " + Safe(p) : "")}.csv";

    /// <summary>Letters, digits and spaces only, for the file name.</summary>
    private static string Safe(string text) =>
        new string(text.Select(c => char.IsLetterOrDigit(c) || c == ' ' ? c : ' ').ToArray()).Replace("  ", " ").Trim();
}
