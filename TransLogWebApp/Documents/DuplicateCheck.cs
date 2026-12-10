using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using TransLogWebApp.Ai;
using TransLogWebApp.Data;

namespace TransLogWebApp.Documents;

/// <summary>The earlier document a new one looks like, and why.</summary>
public sealed record DuplicateMatch(long Id, string Why)
{
    /// <summary>The review reason. It must start with this text and the id (DocText.DuplicateOf reads it).</summary>
    public string Reason => $"Possible duplicate of document {Id} ({Why}).";
}

/// <summary>
/// Part 10d: looks for an earlier document of the company that may be the same slip. Any of these flags it:
/// <list type="number">
/// <item>The same slip number and amount, whatever the date (the date may be misread).</item>
/// <item>The same slip date and amount, and the same slip number or the same slip time. With neither a number nor a time
/// to compare, the date and amount are enough.</item>
/// <item>All the fields of one of the type's own "duplicate" lists.</item>
/// </list>
/// By 2 and 3, two slips with different numbers and no shared slip time are two purchases. Text is compared without
/// spaces, punctuation, capitals and leading zeros.
/// </summary>
public static partial class DuplicateCheck
{
    /// <summary>Field names that hold a slip's own number (an order or job number is not one).</summary>
    private static readonly string[] NumberFields = ["SlipNo", "ReceiptNo", "InvoiceNo", "DocNo", "TicketNo", "Reference"];

    private static readonly string[] AmountFields = ["Amount", "Total"];

    private sealed record Facts(string? Number, decimal? Amount, DateTime? Day, TimeSpan? Time);

    [GeneratedRegex("(?<![0-9])0+(?=[0-9])")]
    private static partial Regex LeadingZeros();

    public static async Task<DuplicateMatch?> FindAsync(AppDbContext db, Document doc, DocumentType type, DocTypeDefinition def, CancellationToken ct)
    {
        // Only an EARLIER document can be the original: its own id, or the one this photo's document already has.
        long? ownId = doc.Id > 0 ? doc.Id : await db.Documents.AsNoTracking()
            .Where(d => d.CompanyId == doc.CompanyId && d.MediaId == doc.MediaId)
            .OrderBy(d => d.Id).Select(d => (long?)d.Id).FirstOrDefaultAsync(ct);

        var q = db.Documents.AsNoTracking()
            .Where(d => d.CompanyId == doc.CompanyId && d.MediaId != doc.MediaId && d.Status != ExtractedStatus.Rejected);
        if (ownId is long own)
            q = q.Where(d => d.Id < own);
        var recent = DateTime.UtcNow.AddDays(-180);
        if (doc.DocDate is DateTime date)
        {
            var from = date.Date.AddDays(-2);
            var to = date.Date.AddDays(3);
            q = q.Where(d => d.CreatedAt >= recent || (d.DocDate >= from && d.DocDate < to));
        }
        else
        {
            q = q.Where(d => d.CreatedAt >= recent);
        }
        var candidates = await q.OrderByDescending(d => d.Id).Take(3000).ToListAsync(ct);
        if (candidates.Count == 0)
            return null;

        // Each type keeps its number and amount in its own slots.
        var definitions = (await db.DocumentTypes.AsNoTracking().Select(t => new { t.Key, t.Definition }).ToListAsync(ct))
            .ToDictionary(t => t.Key, t => DocTypeDefinitions.Parse(t.Definition, out _), StringComparer.OrdinalIgnoreCase);
        var mine = Read(doc, def);
        var rules = Rules(type.Definition, def);

        // The oldest match is the original.
        foreach (var c in candidates.OrderBy(c => c.Id))
        {
            var theirs = Read(c, c.DocType is string key ? definitions.GetValueOrDefault(key) : null);
            var sameAmount = mine.Amount is decimal a && theirs.Amount == a;
            var sameNumber = mine.Number is not null && mine.Number == theirs.Number;
            if (sameNumber && sameAmount)
                return new(c.Id, "same slip number and amount");

            var comparableNumber = mine.Number is not null && theirs.Number is not null;
            var comparableTime = mine.Time is not null && theirs.Time is not null;
            var sameDay = mine.Day is not null && mine.Day == theirs.Day;
            var sameTime = sameDay && comparableTime && mine.Time == theirs.Time;

            if (sameDay && sameAmount)
            {
                if (sameTime)
                    return new(c.Id, "same date, time and amount");
                if (!comparableNumber && !comparableTime)
                    return new(c.Id, "same date and amount");
            }

            // The type's own lists (a delivery note has no amount, for example).
            if (comparableNumber && !sameNumber && !sameTime)
                continue;
            if (c.DocType != doc.DocType || (doc.DocDate is not null && c.DocDate is not null && Math.Abs((doc.DocDate.Value.Date - c.DocDate.Value.Date).TotalDays) > 2))
                continue;
            foreach (var rule in rules)
            {
                if (rule.All(f => Same(DocumentSlots.Get(doc, f.Slot), DocumentSlots.Get(c, f.Slot))))
                    return new(c.Id, "same " + string.Join(", ", rule.Select(f => f.Name)));
            }
        }
        return null;
    }

    private static Facts Read(Document d, DocTypeDefinition? def)
    {
        var number = Clean(Value(d, def, NumberFields) as string);
        var amount = Value(d, def, AmountFields) as decimal? ?? (def is null ? null : MoneyOne(d, def));
        var time = d.DocDate is DateTime t && t.TimeOfDay != TimeSpan.Zero
            ? new TimeSpan(t.Hour, t.Minute, 0)
            : (TimeSpan?)null;
        return new(number, amount, d.DocDate?.Date, time);
    }

    private static object? Value(Document d, DocTypeDefinition? def, string[] names)
    {
        foreach (var name in names)
        {
            var field = def?.Fields.FirstOrDefault(f => string.Equals(f.Name, name, StringComparison.OrdinalIgnoreCase));
            if (field is not null && DocumentSlots.Get(d, field.Slot) is { } value)
                return value;
        }
        return null;
    }

    /// <summary>A type of the company's own may name its total differently: its first money slot.</summary>
    private static decimal? MoneyOne(Document d, DocTypeDefinition def) =>
        def.Fields.Any(f => f.Slot == "Money1") ? d.Money1 : null;

    private static string? Clean(string? text)
    {
        if (text is null)
            return null;
        var s = new string(text.Where(char.IsLetterOrDigit).ToArray()).ToUpperInvariant();
        s = LeadingZeros().Replace(s, "");
        return s.Length == 0 ? null : s;
    }

    private static bool Same(object? a, object? b) => (a, b) switch
    {
        (null, _) or (_, null) => false,
        (string x, string y) => Clean(x) is string c && c == Clean(y),
        _ => a.Equals(b),
    };

    /// <summary>"duplicate" in a definition: one list of field names, or a list of such lists (any one is enough).</summary>
    private static List<List<DocField>> Rules(string definition, DocTypeDefinition def)
    {
        var rules = new List<List<DocField>>();
        try
        {
            var node = JsonNode.Parse(definition, documentOptions: new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            if (node?["duplicate"] is not JsonArray list)
                return rules;
            var lists = list.Any(x => x is JsonArray) ? list.OfType<JsonArray>().ToList() : [list];
            foreach (var names in lists)
            {
                var fields = names.Select(DocumentSlots.Text)
                    .Select(n => def.Fields.FirstOrDefault(f => string.Equals(f.Name, n, StringComparison.OrdinalIgnoreCase)))
                    .ToList();
                // A list with an unknown name is left out rather than matched on less than it says.
                if (fields.Count > 0 && fields.All(f => f is not null))
                    rules.Add(fields.Select(f => f!).ToList());
            }
        }
        catch (JsonException)
        {
            // A definition that cannot be read has no rules.
        }
        return rules;
    }
}
