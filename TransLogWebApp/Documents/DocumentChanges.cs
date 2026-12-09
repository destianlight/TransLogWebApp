using System.Globalization;
using System.Text.Json;
using TransLogWebApp.Ai;
using TransLogWebApp.Data;

namespace TransLogWebApp.Documents;

/// <summary>Part 10b: one changed value in the history ("f" field, "o" old, "n" new; values as shown on the page).</summary>
public sealed record DocChange(string F, string? O, string? N);

/// <summary>
/// Part 10b: what a document looks like as text (its type, fields by name, lines), and what changed between two looks.
/// Used for the history (DocumentLog.Changes) by the office editor and by an AI re-read.
/// </summary>
public static class DocumentChanges
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>The document as name → text: "Type", every field of the definition, "Lines".</summary>
    public static Dictionary<string, string?> Snapshot(Document d, string typeName, DocTypeDefinition? def)
    {
        var map = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase) { ["Type"] = typeName };
        foreach (var f in def?.Fields ?? new List<DocField>())
            map[f.Name] = DocumentSlots.Show(DocumentSlots.Get(d, f.Slot));
        map["Lines"] = LinesText(d.Lines);
        return map;
    }

    /// <summary>"2 × Diesel 50 L R 1 000.00; Oil …" (empty when there are no lines).</summary>
    public static string? LinesText(IEnumerable<DocumentLine> lines)
    {
        var parts = lines.OrderBy(l => l.LineNo).Select(l =>
        {
            var bits = new List<string>();
            if (!string.IsNullOrWhiteSpace(l.Description)) bits.Add(l.Description!);
            if (!string.IsNullOrWhiteSpace(l.Code)) bits.Add("(" + l.Code + ")");
            if (l.Qty is decimal q) bits.Add(q.ToString("0.###", Inv) + (l.Unit is string u ? " " + u : ""));
            else if (l.Unit is string unit) bits.Add(unit);
            if (l.UnitPrice is decimal p) bits.Add("@ " + p.ToString("0.00##", Inv));
            if (l.Discount is decimal disc) bits.Add("less " + disc.ToString("0.00", Inv));
            if (l.Vat is decimal vat) bits.Add("VAT " + vat.ToString("0.00", Inv));
            if (l.LineTotal is decimal t) bits.Add("= " + t.ToString("0.00", Inv));
            if (!string.IsNullOrWhiteSpace(l.Category)) bits.Add("[" + l.Category + "]");
            if (!string.IsNullOrWhiteSpace(l.Note)) bits.Add("note: " + l.Note);
            return string.Join(" ", bits);
        }).Where(s => s.Length > 0).ToList();
        return parts.Count == 0 ? null : string.Join("; ", parts);
    }

    /// <summary>Every name whose text differs (fields only in one of the two count as changed too).</summary>
    public static List<DocChange> Diff(Dictionary<string, string?> before, Dictionary<string, string?> after)
    {
        var list = new List<DocChange>();
        foreach (var key in before.Keys.Concat(after.Keys).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var o = before.GetValueOrDefault(key);
            var n = after.GetValueOrDefault(key);
            if (!string.Equals(o, n, StringComparison.Ordinal))
                list.Add(new DocChange(key, o, n));
        }
        return list;
    }

    public static string? ToJson(List<DocChange> changes) =>
        changes.Count == 0 ? null : JsonSerializer.Serialize(changes, Json);

    public static List<DocChange> FromJson(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return [];
        try
        {
            return JsonSerializer.Deserialize<List<DocChange>>(json, Json) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }
}
