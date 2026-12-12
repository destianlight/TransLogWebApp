using System.Globalization;
using System.Text;
using Microsoft.EntityFrameworkCore;
using TransLogWebApp.Ai;
using TransLogWebApp.Data;

namespace TransLogWebApp.Documents;

/// <summary>
/// Part 13a: the filters of the fuel report. Driver = the driver whose own fills these are (driver page, locked);
/// DriverId and VehicleId = the office filters; NoVehicle = only slips with no vehicle. Dates are South African days of
/// the slip's own date and time. Product = Diesel or Petrol (empty = both). ByDriver = rows per driver instead of per
/// vehicle. Pick = the tapped row ("v12", "v0" = no vehicle, "d7"), to list its fills.
/// </summary>
public sealed record FuelFilter(
    int CompanyId,
    int? Driver = null,
    int? DriverId = null,
    int? VehicleId = null,
    bool NoVehicle = false,
    DateOnly? From = null,
    DateOnly? To = null,
    string? Product = null,
    bool ByDriver = false,
    string? Pick = null)
{
    public string Query(bool withPick = true, bool? byDriver = null)
    {
        var parts = new List<string>();
        if (DriverId is int d) parts.Add($"driverId={d}");
        if (NoVehicle) parts.Add("vehicleId=none");
        else if (VehicleId is int v) parts.Add($"vehicleId={v}");
        if (From is DateOnly f) parts.Add($"from={f:yyyy-MM-dd}");
        if (To is DateOnly t) parts.Add($"to={t:yyyy-MM-dd}");
        if (!string.IsNullOrEmpty(Product)) parts.Add("product=" + Uri.EscapeDataString(Product));
        if (byDriver ?? ByDriver) parts.Add("by=driver");
        if (withPick && !string.IsNullOrEmpty(Pick)) parts.Add("pick=" + Uri.EscapeDataString(Pick));
        return string.Join("&", parts);
    }

    /// <summary>km/L is shown only per vehicle for the whole fleet (no km/L per driver for now, plan decision 5).</summary>
    public bool ShowKm => Driver is null && DriverId is null && !ByDriver;
}

/// <summary>Part 13a: where a fill's odometer came from.</summary>
public enum OdoSource
{
    None = 0,

    /// <summary>Written or printed on the slip.</summary>
    Slip = 1,

    /// <summary>An odometer reading (dashboard photo) in the same event.</summary>
    Dash = 2,

    /// <summary>Both, and they agree.</summary>
    Both = 3,
}

/// <summary>Part 13a: one fuel slip as a fill, with the interval since the vehicle's last fill with an odometer.</summary>
public sealed class FuelFill
{
    public long DocumentId { get; init; }
    public DateTime At { get; init; }
    public int? VehicleId { get; init; }
    public string? Vehicle { get; init; }
    public int DriverId { get; init; }
    public string Driver { get; init; } = "?";
    public string? Station { get; init; }
    public string? SlipNo { get; init; }
    public string Product { get; init; } = "Other";
    public decimal? Litres { get; init; }

    /// <summary>What the fuel itself cost: the slip total less its non-fuel lines (AdBlue, oil, shop items).</summary>
    public decimal? FuelRand { get; init; }

    public decimal? SlipTotal { get; init; }
    public decimal AdBlue { get; init; }
    public decimal? SlipOdo { get; init; }
    public decimal? DashOdo { get; init; }
    public decimal? Odo { get; set; }
    public OdoSource Source { get; set; }
    public ExtractedStatus Status { get; init; }
    public bool NeedsReview { get; init; }

    /// <summary>km since the last fill with an odometer (empty when there is no interval).</summary>
    public decimal? Km { get; set; }

    /// <summary>Litres of the interval: this fill plus any fills in between that had no odometer.</summary>
    public decimal? IntervalLitres { get; set; }

    public decimal? IntervalRand { get; set; }
    public decimal? KmPerL { get; set; }

    /// <summary>The vehicle's normal km/L this interval was judged against (empty while it is still learning).</summary>
    public decimal? Normal { get; set; }

    public bool Orange { get; set; }
    public List<string> Flags { get; } = [];

    /// <summary>Price per litre, always calculated: fuel Rand ÷ litres.</summary>
    public decimal? PricePerL => Litres is > 0 && FuelRand is decimal r ? r / Litres.Value : null;

    public string? FlagText => Flags.Count == 0 ? null : string.Join("; ", Flags);
}

/// <summary>Part 13a: one row of the totals (a vehicle, a driver, or the fleet).</summary>
public sealed record FuelRow(
    string Key, string Name, int Fills, decimal Litres, decimal Rand, decimal? PricePerL,
    decimal? Km, decimal? KmPerL, decimal? RandPerKm, decimal AdBlue, decimal? AdBluePercent, int Orange);

public sealed record FuelResult(List<FuelRow> Rows, FuelRow Total, List<FuelFill> Fills, List<FuelFill> Picked, string? PickName);

/// <summary>
/// Part 13a: the fuel report ("TransLog Fuel Report Plan"). Only Fuel Slips count, with the same rule as the expense
/// report (rejected never). Each fill's odometer is the slip's or a dashboard reading in the same event, whichever
/// there is; when both are there and differ, the reading wins and the fill is orange. Intervals run from one fill with
/// an odometer to the next, over the vehicle's whole history, so a fill's colour is the same in every report. A
/// vehicle's normal km/L is the median of its last good intervals; an interval too far from it is orange.
/// </summary>
public class FuelReport(AppDbContext db)
{
    public const string DocTypeKey = "FuelSlip";
    public static readonly string[] Products = ["Diesel", "Petrol"];

    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    /// <summary>The settings this needs (SysAdmin > Settings, under Other settings).</summary>
    public async Task<(int Normal, decimal Band, int Min, decimal OdoMatch)> SettingsAsync()
    {
        var n = Math.Clamp(await db.GetIntSettingAsync(SettingKeys.FuelNormalIntervals, SettingKeys.DefaultFuelNormalIntervals), 1, 100);
        var band = Math.Clamp(await db.GetDoubleSettingAsync(SettingKeys.FuelNormalBandPercent, SettingKeys.DefaultFuelNormalBandPercent), 1, 500);
        var min = Math.Clamp(await db.GetIntSettingAsync(SettingKeys.FuelMinIntervals, SettingKeys.DefaultFuelMinIntervals), 1, 100);
        var match = Math.Clamp(await db.GetDoubleSettingAsync(SettingKeys.FuelOdoMatchPercent, SettingKeys.DefaultFuelOdoMatchPercent), 0, 50);
        return (n, (decimal)band, Math.Min(min, n), (decimal)match);
    }

    public async Task<FuelResult> RunAsync(FuelFilter f, CancellationToken ct = default)
    {
        var empty = new FuelResult([], Sum("all", "Total", [], f.ShowKm), [], [], null);
        var type = await db.DocumentTypes.AsNoTracking().FirstOrDefaultAsync(t => t.Key == DocTypeKey, ct);
        if (type is null)
            return empty;
        var def = DocTypeDefinitions.Parse(type.Definition, out _);
        string? Slot(string name) => def?.Fields.FirstOrDefault(x => x.Name == name)?.Slot;
        var sAmount = Slot("Amount");
        var sLitres = Slot("Litres");
        var sOdo = Slot("OdoOnSlip");
        var sProduct = Slot("Product");
        var sStation = Slot(def?.Place ?? "Station");
        var sSlipNo = Slot("SlipNo");
        var sAt = Slot(def?.Date ?? "SlipAt");

        // The whole history up to the end of the period: intervals and the normal look back past the period's start.
        var q = db.Documents.AsNoTracking().Include(d => d.Lines)
            .Where(d => d.CompanyId == f.CompanyId && d.DocumentTypeId == type.Id && d.Status != ExtractedStatus.Rejected);
        if (f.Driver is int me)
            q = q.Where(d => d.DriverId == me);
        if (f.NoVehicle)
            q = q.Where(d => d.VehicleId == null);
        else if (f.VehicleId is int vehicleId)
            q = q.Where(d => d.VehicleId == vehicleId);
        if (f.To is DateOnly to)
        {
            // One day spare: the slip's own time (Date1) may differ from DocDate / CreatedAt; the exact cut is made below.
            var end = to.AddDays(2).ToDateTime(TimeOnly.MinValue);
            q = q.Where(d => (d.DocDate ?? d.CreatedAt.AddHours(2)) < end);
        }
        var docs = await q.ToListAsync(ct);
        if (docs.Count == 0)
            return empty;

        var cats = await db.ExpenseCategories.AsNoTracking().Select(c => c.Name).ToListAsync(ct);
        var driverIds = docs.Select(d => d.DriverId).Distinct().ToList();
        var drivers = await db.Users.AsNoTracking().Where(u => driverIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.FullName, ct);
        var vehicleIds = docs.Where(d => d.VehicleId != null).Select(d => d.VehicleId!.Value).Distinct().ToList();
        var vehicles = await db.Vehicles.AsNoTracking().Where(v => vehicleIds.Contains(v.Id)).ToDictionaryAsync(v => v.Id, v => v.RegistrationNo, ct);

        // Dashboard odometer readings in the same event as each slip (or on the slip's own photo).
        var mediaIds = docs.Select(d => d.MediaId).Distinct().ToList();
        var links = await db.EventMedia.AsNoTracking().Where(l => mediaIds.Contains(l.MediaId))
            .Select(l => new { l.MediaId, l.EventId }).ToListAsync(ct);
        var eventIds = links.Select(l => l.EventId).Distinct().ToList();
        var members = await db.EventMedia.AsNoTracking().Where(l => eventIds.Contains(l.EventId))
            .Select(l => new { l.MediaId, l.EventId }).ToListAsync(ct);
        var readingMedia = members.Select(m => m.MediaId).Concat(mediaIds).Distinct().ToList();
        var readings = await db.Readings.AsNoTracking()
            .Where(r => r.CompanyId == f.CompanyId && readingMedia.Contains(r.MediaId) && r.ReadingType == "odometer" &&
                        r.Status != ExtractedStatus.Rejected && r.Value != null && r.Value > 0)
            .Select(r => new { r.MediaId, r.VehicleId, r.ReadAt, Value = r.Value!.Value })
            .ToListAsync(ct);
        var readingsByMedia = readings.ToLookup(r => r.MediaId);
        var eventsOfMedia = links.ToLookup(l => l.MediaId, l => l.EventId);
        var mediaOfEvent = members.ToLookup(m => m.EventId, m => m.MediaId);

        var (normalN, band, minN, odoMatch) = await SettingsAsync();

        var fills = new List<FuelFill>();
        foreach (var d in docs)
        {
            decimal? Dec(string? slot) => slot is null ? null : DocumentSlots.Get(d, slot) as decimal?;
            string? Txt(string? slot) => slot is null ? null : (DocumentSlots.Get(d, slot) as string)?.Trim();
            var at = (sAt is null ? null : DocumentSlots.Get(d, sAt) as DateTime?) ?? d.DocDate ?? Sast.FromUtc(d.CreatedAt);

            // Lines: fuel (no category, Diesel, Petrol) or not (AdBlue, oil, shop items).
            decimal nonFuel = 0, fuelLines = 0, adBlue = 0;
            var anyFuelLine = false;
            string? lineProduct = null;
            foreach (var l in d.Lines)
            {
                var cat = ExpenseCategoryList.Canonical(l.Category, cats)?.Trim();
                var isFuel = string.IsNullOrEmpty(cat) || Products.Contains(cat, StringComparer.OrdinalIgnoreCase);
                if (string.Equals(cat, "AdBlue", StringComparison.OrdinalIgnoreCase))
                    adBlue += l.Qty ?? 0;
                if (isFuel)
                {
                    anyFuelLine = true;
                    fuelLines += l.LineTotal ?? 0;
                    if (!string.IsNullOrEmpty(cat))
                        lineProduct ??= cat;
                }
                else
                    nonFuel += l.LineTotal ?? 0;
            }
            var amount = Dec(sAmount);
            decimal? fuelRand = amount is decimal a ? a - nonFuel : anyFuelLine ? fuelLines : (decimal?)null;
            if (fuelRand < 0)
                fuelRand = null;

            var product = Txt(sProduct) ?? lineProduct;
            product = Products.FirstOrDefault(p => string.Equals(p, product, StringComparison.OrdinalIgnoreCase)) ?? "Other";

            var slipOdo = Dec(sOdo) is decimal so && so > 0 ? so : (decimal?)null;

            // The reading closest in time to the slip, from the slip's photo or any photo of its event(s).
            var candidates = eventsOfMedia[d.MediaId].SelectMany(e => mediaOfEvent[e]).Append(d.MediaId).Distinct()
                .SelectMany(m => readingsByMedia[m])
                .Where(rd => rd.VehicleId == null || rd.VehicleId == d.VehicleId);
            var dash = candidates.OrderBy(rd => Math.Abs((Sast.FromUtc(rd.ReadAt) - at).Ticks)).FirstOrDefault()?.Value;

            var fill = new FuelFill
            {
                DocumentId = d.Id,
                At = at,
                VehicleId = d.VehicleId,
                Vehicle = d.VehicleId is int v ? vehicles.GetValueOrDefault(v) : null,
                DriverId = d.DriverId,
                Driver = drivers.GetValueOrDefault(d.DriverId, "?"),
                Station = Txt(sStation),
                SlipNo = Txt(sSlipNo),
                Product = product,
                Litres = Dec(sLitres) is decimal lt && lt > 0 ? lt : (decimal?)null,
                FuelRand = fuelRand,
                SlipTotal = amount,
                AdBlue = adBlue,
                SlipOdo = slipOdo,
                DashOdo = dash,
                Status = d.Status,
                NeedsReview = d.NeedsReview,
            };

            // Either-or; both and they agree = confirmed; both and they differ = the reading wins, orange.
            if (slipOdo is decimal s && dash is decimal r)
            {
                var agree = Math.Abs(s - r) <= r * odoMatch / 100m;
                fill.Odo = r;
                fill.Source = agree ? OdoSource.Both : OdoSource.Dash;
                if (!agree)
                {
                    fill.Orange = true;
                    fill.Flags.Add($"Slip odometer {Km0(s)} and dashboard {Km0(r)} differ");
                }
            }
            else if (dash is decimal r2)
            {
                fill.Odo = r2;
                fill.Source = OdoSource.Dash;
            }
            else if (slipOdo is decimal s2)
            {
                fill.Odo = s2;
                fill.Source = OdoSource.Slip;
            }
            fills.Add(fill);
        }

        foreach (var g in fills.Where(x => x.VehicleId != null).GroupBy(x => x.VehicleId))
            Intervals(g.OrderBy(x => x.At).ThenBy(x => x.DocumentId).ToList(), normalN, band, minN);

        // What the report shows: the period and the filters.
        var shown = fills.Where(x =>
                (f.From is not DateOnly fd || x.At >= fd.ToDateTime(TimeOnly.MinValue)) &&
                (f.To is not DateOnly to2 || x.At < to2.AddDays(1).ToDateTime(TimeOnly.MinValue)) &&
                (f.DriverId is not int dr || x.DriverId == dr) &&
                (string.IsNullOrEmpty(f.Product) || string.Equals(x.Product, f.Product, StringComparison.OrdinalIgnoreCase)))
            .OrderByDescending(x => x.At).ThenByDescending(x => x.DocumentId)
            .ToList();

        var rows = f.ByDriver
            ? shown.GroupBy(x => x.DriverId)
                .Select(g => Sum("d" + g.Key, g.First().Driver, g.ToList(), false))
                .OrderBy(x => x.Name).ToList()
            : shown.GroupBy(x => x.VehicleId ?? 0)
                .Select(g => Sum("v" + g.Key, g.First().Vehicle ?? "No vehicle", g.ToList(), f.ShowKm))
                .OrderBy(x => x.Key == "v0" ? 1 : 0).ThenBy(x => x.Name).ToList();

        var picked = string.IsNullOrEmpty(f.Pick) ? new List<FuelFill>() : PickedFills(shown, f.Pick).ToList();
        var pickName = string.IsNullOrEmpty(f.Pick) ? null : rows.FirstOrDefault(x => x.Key == f.Pick)?.Name;
        return new FuelResult(rows, Sum("all", "Total", shown, f.ShowKm), shown, picked, pickName);
    }

    /// <summary>
    /// The intervals of one vehicle, oldest fill first. A fill with no odometer has no interval: its litres and Rand go
    /// into the next interval. The normal = median of the last good intervals before this one; an orange interval is
    /// never learnt from. When the last few intervals (as many as the minimum) are all orange on the same side, the
    /// vehicle has really changed (other work, other engine) and the normal starts again from them.
    /// </summary>
    private static void Intervals(List<FuelFill> list, int normalN, decimal band, int minN)
    {
        FuelFill? last = null;
        decimal carryL = 0, carryR = 0;
        var good = new List<decimal>();
        var run = new List<decimal>();
        var runSide = 0;
        foreach (var x in list)
        {
            if (x.Odo is not decimal odo)
            {
                x.Orange = true;
                x.Flags.Add("No odometer");
                carryL += x.Litres ?? 0;
                carryR += x.FuelRand ?? 0;
                continue;
            }
            if (last is null)
            {
                // The vehicle's first fill with an odometer: the start of the first interval.
                last = x;
                carryL = carryR = 0;
                continue;
            }
            var km = odo - last.Odo!.Value;
            if (km <= 0)
            {
                x.Orange = true;
                x.Flags.Add(km == 0 ? "0 km since the last fill" : "Odometer lower than at the last fill");
                last = x;
                carryL = carryR = 0;
                continue;
            }
            var litres = carryL + (x.Litres ?? 0);
            if (litres <= 0)
            {
                x.Orange = true;
                x.Flags.Add("No litres");
                last = x;
                carryL = carryR = 0;
                continue;
            }
            x.Km = km;
            x.IntervalLitres = litres;
            x.IntervalRand = carryR + (x.FuelRand ?? 0);
            x.KmPerL = km / litres;
            last = x;
            carryL = carryR = 0;

            var odd = x.Orange; // the slip and dashboard odometers differ
            if (good.Count >= minN)
            {
                var normal = Median(good.Skip(Math.Max(0, good.Count - normalN)).ToList());
                x.Normal = normal;
                var dev = (x.KmPerL.Value - normal) / normal * 100m;
                if (Math.Abs(dev) > band)
                {
                    x.Orange = odd = true;
                    x.Flags.Add($"{(dev > 0 ? "Higher" : "Lower")} than normal ({normal.ToString("0.00", Inv)} km/L, {dev.ToString("+0;-0", Inv)}%)");
                    var side = Math.Sign(dev);
                    if (side != runSide)
                    {
                        run.Clear();
                        runSide = side;
                    }
                    run.Add(x.KmPerL.Value);
                    if (run.Count >= minN)
                    {
                        good.Clear();
                        good.AddRange(run);
                        run.Clear();
                        runSide = 0;
                    }
                    continue;
                }
                run.Clear();
                runSide = 0;
            }
            if (!odd)
                good.Add(x.KmPerL.Value);
        }
    }

    private static decimal Median(List<decimal> values)
    {
        var s = values.OrderBy(v => v).ToList();
        var mid = s.Count / 2;
        return s.Count % 2 == 1 ? s[mid] : (s[mid - 1] + s[mid]) / 2m;
    }

    /// <summary>One row of the totals. km only from intervals that end in the rows' fills.</summary>
    private static FuelRow Sum(string key, string name, List<FuelFill> list, bool showKm)
    {
        var litres = list.Sum(x => x.Litres ?? 0);
        var rand = list.Sum(x => x.FuelRand ?? 0);
        var priced = list.Where(x => x.Litres is > 0 && x.FuelRand != null).ToList();
        var pricedL = priced.Sum(x => x.Litres!.Value);
        decimal? price = pricedL > 0 ? priced.Sum(x => x.FuelRand!.Value) / pricedL : null;
        var adBlue = list.Sum(x => x.AdBlue);
        var diesel = list.Where(x => x.Product == "Diesel").Sum(x => x.Litres ?? 0);
        decimal? km = null, kmPerL = null, randPerKm = null;
        if (showKm)
        {
            var iv = list.Where(x => x.Km is > 0).ToList();
            var k = iv.Sum(x => x.Km!.Value);
            var il = iv.Sum(x => x.IntervalLitres!.Value);
            var ir = iv.Sum(x => x.IntervalRand ?? 0);
            if (k > 0)
            {
                km = k;
                kmPerL = il > 0 ? k / il : null;
                randPerKm = ir > 0 ? ir / k : null;
            }
        }
        return new FuelRow(key, name, list.Count, litres, rand, price, km, kmPerL, randPerKm, adBlue,
            diesel > 0 && adBlue > 0 ? adBlue / diesel * 100m : null, showKm ? list.Count(x => x.Orange) : 0);
    }

    public static IEnumerable<FuelFill> PickedFills(IEnumerable<FuelFill> fills, string? pick)
    {
        if (string.IsNullOrEmpty(pick) || pick.Length < 2 || !int.TryParse(pick.AsSpan(1), NumberStyles.Integer, Inv, out var id))
            return fills;
        return pick[0] switch
        {
            'v' => fills.Where(x => (x.VehicleId ?? 0) == id),
            'd' => fills.Where(x => x.DriverId == id),
            _ => fills,
        };
    }

    public static string Km0(decimal? v) => v is decimal n ? n.ToString("#,##0", Inv).Replace(",", " ") : "-";

    public static string L1(decimal? v) => v is decimal n ? n.ToString("#,##0.0", Inv).Replace(",", " ") : "-";

    public static string Two(decimal? v) => v is decimal n ? n.ToString("0.00", Inv) : "-";

    public static string SourceText(OdoSource s) => s switch
    {
        OdoSource.Slip => "slip",
        OdoSource.Dash => "dashboard",
        OdoSource.Both => "slip + dashboard",
        _ => "",
    };

    /// <summary>
    /// The fills as a CSV file that opens cleanly in Excel: UTF-8 with BOM, commas, "." decimals, one row per fill. Only
    /// the tapped row's fills when one is picked. The driver's own file has no km/L columns.
    /// </summary>
    public static byte[] Csv(FuelResult r, FuelFilter f, bool office)
    {
        var sb = new StringBuilder();
        var head = new List<string> { "Date", "Vehicle" };
        if (office) head.Add("Driver");
        head.AddRange(["Station", "Slip no", "Product", "Litres", "Fuel amount (R incl. VAT)", "Price per litre", "AdBlue (L)",
            "Slip total (R)", "Odometer", "Odometer from"]);
        if (office) head.AddRange(["km", "Interval litres", "km per litre", "Normal km per litre", "Flag"]);
        head.AddRange(["Document id", "Status"]);
        sb.AppendLine(string.Join(",", head.Select(Cell)));
        string N(decimal? v, string format) => v is decimal n ? n.ToString(format, Inv) : "";
        foreach (var x in (string.IsNullOrEmpty(f.Pick) ? r.Fills : r.Picked).OrderBy(x => x.At).ThenBy(x => x.DocumentId))
        {
            var row = new List<string> { x.At.ToString("yyyy-MM-dd HH:mm", Inv), x.Vehicle ?? "No vehicle" };
            if (office) row.Add(x.Driver);
            row.AddRange([x.Station ?? "", x.SlipNo ?? "", x.Product, N(x.Litres, "0.00"), N(x.FuelRand, "0.00"), N(x.PricePerL, "0.00"),
                x.AdBlue > 0 ? x.AdBlue.ToString("0.00", Inv) : "", N(x.SlipTotal, "0.00"), N(x.Odo, "0"), SourceText(x.Source)]);
            if (office)
                row.AddRange([N(x.Km, "0"), N(x.IntervalLitres, "0.00"), N(x.KmPerL, "0.00"), N(x.Normal, "0.00"), x.FlagText ?? ""]);
            row.AddRange([x.DocumentId.ToString(Inv), DocText.StatusText(x.Status)]);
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

/// <summary>Part 13a: what the shared report partial (_FuelReport) needs. Office = the company page; false = a driver's own.</summary>
public sealed record FuelView(
    FuelResult Result,
    FuelFilter Filter,
    bool Office,
    string BaseUrl,
    string DocumentsUrl,
    List<Microsoft.AspNetCore.Mvc.Rendering.SelectListItem> Drivers,
    List<Microsoft.AspNetCore.Mvc.Rendering.SelectListItem> Vehicles);

/// <summary>Part 13a: reads the report's query string (shared by the office and driver pages).</summary>
public static class FuelQuery
{
    public static FuelFilter Read(int companyId, int? driver, int? driverId, string? vehicleId, DateOnly? from, DateOnly? to,
        string? product, string? by, string? pick)
    {
        if (from is null && to is null)
            (from, to) = ExpenseReport.ThisMonth();
        var noVehicle = string.Equals(vehicleId, "none", StringComparison.OrdinalIgnoreCase);
        int? vehicle = !noVehicle && int.TryParse(vehicleId, out var v) ? v : null;
        var prod = FuelReport.Products.FirstOrDefault(p => string.Equals(p, product?.Trim(), StringComparison.OrdinalIgnoreCase));
        return new FuelFilter(companyId, driver, driver is null ? driverId : null, vehicle, noVehicle, from, to, prod,
            driver is null && string.Equals(by, "driver", StringComparison.OrdinalIgnoreCase),
            string.IsNullOrWhiteSpace(pick) ? null : pick.Trim());
    }

    public static string FileName(FuelFilter f) => $"fuel {f.From:yyyy-MM-dd} to {f.To:yyyy-MM-dd}.csv";
}
