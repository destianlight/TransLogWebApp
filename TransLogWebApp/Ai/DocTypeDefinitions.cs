using System.Text.Json;
using System.Text.RegularExpressions;

namespace TransLogWebApp.Ai;

/// <summary>One field of a document type: where it is saved (slot) and the short help the AI gets (hint).</summary>
public record DocField(string Name, string Slot, string? Hint, bool Required);

/// <summary>
/// A document type definition, read from its json text. Rules (optional) are the type's own instructions for the
/// extractor, one per line (for example "Litres is diesel or petrol only, never AdBlue").
/// </summary>
public record DocTypeDefinition(
    string Key,
    string Name,
    string? Group,
    string? EventHint,
    string? UseWhen,
    string? Place,
    string? Date,
    List<DocField> Fields,
    bool UseLines,
    string? LinesNote,
    List<string> LineCategories,
    List<string> Categories,
    string? Rules = null,
    bool ExpenseCategories = false,
    bool ExpenseLineCategories = false,
    DocExpense? Expense = null)
{
    /// <summary>The header field that holds the category (the field named "Category"), when the type has a category list.</summary>
    public DocField? CategoryField => Categories.Count == 0 && !ExpenseCategories
        ? null
        : Fields.FirstOrDefault(f => string.Equals(f.Name, "Category", StringComparison.OrdinalIgnoreCase));
}

/// <summary>
/// Part 11b: how a document type counts in the expense report ("expense" in the definition). Amount = the field with the
/// document's total; CategoryField = the field holding its category (Product on a Fuel Slip, Category on a receipt), or
/// Category = one fixed category for the whole type (Tolls on a Toll Slip). Lines with a total count under their own
/// category; whatever is left of the total goes to the document's category ("lines": false = lines never count, e.g. axle
/// weights). A type without "expense" never counts.
/// </summary>
public record DocExpense(string Amount, string? CategoryField, string? Category, bool Lines = true);

/// <summary>
/// Part 7a2: reads and checks a document type's json Definition. Only what the code needs is checked; any other
/// property is allowed and kept as typed (checks, duplicate, notes ...), so a definition designed with another AI can
/// carry more than today's code uses.
/// </summary>
public static partial class DocTypeDefinitions
{
    /// <summary>The slots on the Document table (see "TL Event Sourcing Data Model"): name prefix and how many.</summary>
    public static readonly (string Prefix, int Count, string SqlType)[] SlotKinds =
    [
        ("Money", 6, "money, 2 decimals"),
        ("Num", 8, "number, 3 decimals"),
        ("Text", 12, "text up to 200"),
        ("Note", 3, "text up to 1000"),
        ("Date", 4, "date and time"),
        ("Bool", 4, "yes / no"),
    ];

    [GeneratedRegex("^[A-Za-z][A-Za-z0-9]*$")]
    private static partial Regex NamePattern();

    public static bool IsSlot(string slot)
    {
        foreach (var (prefix, count, _) in SlotKinds)
        {
            if (slot.StartsWith(prefix, StringComparison.Ordinal) &&
                int.TryParse(slot.AsSpan(prefix.Length), out var n) && n >= 1 && n <= count &&
                slot == prefix + n)
                return true;
        }
        return false;
    }

    /// <summary>All slot names in order, for the help text on the page.</summary>
    public static string SlotList() =>
        string.Join(", ", SlotKinds.Select(k => $"{k.Prefix}1–{k.Prefix}{k.Count} ({k.SqlType})"));

    /// <summary>Reads the json. Returns null with the problems when it cannot be used.</summary>
    public static DocTypeDefinition? Parse(string? json, out List<string> errors)
    {
        errors = [];
        if (string.IsNullOrWhiteSpace(json))
        {
            errors.Add("The definition is empty.");
            return null;
        }

        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(json, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
        }
        catch (JsonException ex)
        {
            errors.Add($"Not valid json: {ex.Message}");
            return null;
        }

        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                errors.Add("The definition must be one json object { ... }.");
                return null;
            }

            var key = Str(root, "key");
            var name = Str(root, "name");
            if (key is null || !NamePattern().IsMatch(key) || key.Length > TransLogWebApp.Data.DocumentType.MaxKey)
                errors.Add($"\"key\" is needed: letters and digits only, starting with a letter, at most {TransLogWebApp.Data.DocumentType.MaxKey} characters (e.g. \"FuelSlip\").");
            if (name is null || name.Length > TransLogWebApp.Data.DocumentType.MaxName)
                errors.Add($"\"name\" is needed, at most {TransLogWebApp.Data.DocumentType.MaxName} characters.");

            var group = Str(root, "group");
            if (group is { Length: > TransLogWebApp.Data.DocumentType.MaxGroup })
                errors.Add($"\"group\" can be at most {TransLogWebApp.Data.DocumentType.MaxGroup} characters.");

            var fields = new List<DocField>();
            if (!root.TryGetProperty("fields", out var fieldsEl) || fieldsEl.ValueKind != JsonValueKind.Array || fieldsEl.GetArrayLength() == 0)
            {
                errors.Add("\"fields\" is needed: a list with at least one field { \"name\", \"slot\", \"hint\" }.");
            }
            else
            {
                var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var slots = new HashSet<string>(StringComparer.Ordinal);
                var i = 0;
                foreach (var f in fieldsEl.EnumerateArray())
                {
                    i++;
                    if (f.ValueKind != JsonValueKind.Object)
                    {
                        errors.Add($"Field {i} is not an object.");
                        continue;
                    }
                    var fName = Str(f, "name");
                    var slot = Str(f, "slot");
                    var label = fName ?? $"field {i}";
                    if (fName is null || !NamePattern().IsMatch(fName))
                        errors.Add($"Field {i}: \"name\" is needed, letters and digits only (e.g. \"Amount\").");
                    else if (!names.Add(fName))
                        errors.Add($"Field name {fName} is used twice.");
                    if (slot is null || !IsSlot(slot))
                        errors.Add($"{label}: \"slot\" must be one of {SlotList()}.");
                    else if (!slots.Add(slot))
                        errors.Add($"{label}: slot {slot} is already used by another field.");
                    var req = f.TryGetProperty("req", out var r) ? r.ValueKind == JsonValueKind.True
                        : f.TryGetProperty("required", out var r2) && r2.ValueKind == JsonValueKind.True;
                    fields.Add(new DocField(fName ?? "", slot ?? "", Str(f, "hint") ?? Str(f, "aiHint"), req));
                }
            }

            var fieldNames = fields.Select(f => f.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var place = Str(root, "place");
            if (place is not null && !fieldNames.Contains(place))
                errors.Add($"\"place\" names {place}, which is not one of the fields.");
            var date = Str(root, "date");
            if (date is not null && !fieldNames.Contains(date))
                errors.Add($"\"date\" names {date}, which is not one of the fields.");
            else if (date is not null && !fields.First(f => string.Equals(f.Name, date, StringComparison.OrdinalIgnoreCase)).Slot.StartsWith("Date", StringComparison.Ordinal))
                errors.Add($"\"date\" names {date}, which is not saved in a Date slot.");

            var useLines = false;
            string? linesNote = null;
            var lineCategories = new List<string>();
            var expenseLines = false;
            if (root.TryGetProperty("lines", out var linesEl))
            {
                if (linesEl.ValueKind == JsonValueKind.Object)
                {
                    useLines = linesEl.TryGetProperty("use", out var u) && u.ValueKind == JsonValueKind.True;
                    linesNote = Str(linesEl, "note");
                    expenseLines = IsMarker(linesEl, "categories");
                    lineCategories = expenseLines ? ExpenseCategoryList.Names.ToList() : StrList(linesEl, "categories");
                }
                else if (linesEl.ValueKind is JsonValueKind.True or JsonValueKind.False)
                {
                    useLines = linesEl.ValueKind == JsonValueKind.True;
                }
                else
                {
                    errors.Add("\"lines\" must be { \"use\": true } or { \"use\": false }.");
                }
            }

            if (errors.Count > 0)
                return null;

            // Part 11a: "categories": "expense" means the expense category list (SysAdmin > Categories), at the top and in "lines".
            var expense = IsMarker(root, "categories");
            if (!expense && root.TryGetProperty("categories", out var catEl) && catEl.ValueKind == JsonValueKind.String)
                errors.Add($"\"categories\" must be a list [ ... ] or \"{ExpenseCategoryList.Marker}\" (the expense category list).");
            if (linesEl.ValueKind == JsonValueKind.Object && !expenseLines &&
                linesEl.TryGetProperty("categories", out var lineCatEl) && lineCatEl.ValueKind == JsonValueKind.String)
                errors.Add($"\"lines\" \"categories\" must be a list [ ... ] or \"{ExpenseCategoryList.Marker}\" (the expense category list).");
            // Part 11b: "expense": { "amount": "Amount", "categoryField": "Product" } or { "amount": "Fee", "category": "Weighbridge fees" }.
            DocExpense? expenseRule = null;
            if (root.TryGetProperty("expense", out var expEl) && expEl.ValueKind != JsonValueKind.Null)
            {
                var amount = expEl.ValueKind == JsonValueKind.Object ? Str(expEl, "amount") : null;
                var catField = expEl.ValueKind == JsonValueKind.Object ? Str(expEl, "categoryField") : null;
                var fixedCat = expEl.ValueKind == JsonValueKind.Object ? Str(expEl, "category") : null;
                if (amount is null || fields.FirstOrDefault(x => string.Equals(x.Name, amount, StringComparison.OrdinalIgnoreCase)) is not { } af ||
                    !af.Slot.StartsWith("Money", StringComparison.Ordinal))
                    errors.Add("\"expense\" needs \"amount\": the name of a Money field (e.g. { \"amount\": \"Amount\", \"categoryField\": \"Category\" }).");
                else if (catField is not null && !fieldNames.Contains(catField))
                    errors.Add($"\"expense\" \"categoryField\" names {catField}, which is not one of the fields.");
                else if (catField is null && fixedCat is null)
                    errors.Add("\"expense\" needs \"categoryField\" (a field) or \"category\" (one fixed category).");
                else
                    expenseRule = new DocExpense(af.Name, catField is null ? null : fields.First(x => string.Equals(x.Name, catField, StringComparison.OrdinalIgnoreCase)).Name, fixedCat,
                        !(expEl.TryGetProperty("lines", out var el) && el.ValueKind == JsonValueKind.False));
            }
            if (errors.Count > 0)
                return null;

            return new DocTypeDefinition(key!, name!, group, Str(root, "eventHint"), Str(root, "useWhen"), place, date,
                fields, useLines, linesNote, lineCategories,
                expense ? ExpenseCategoryList.Names.ToList() : StrList(root, "categories"), ReadRules(root),
                expense, expenseLines, expenseRule);
        }
    }

    /// <summary>The definition laid out neatly (2 spaces), for the starting types and the "Tidy" button.</summary>
    public static string Pretty(string json)
    {
        using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
        return JsonSerializer.Serialize(doc.RootElement, new JsonSerializerOptions
        {
            WriteIndented = true,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        });
    }

    /// <summary>"rules": one text, or a list of texts. Returned as text, one "- rule" line each (or the text as typed).</summary>
    private static string? ReadRules(JsonElement root)
    {
        if (!root.TryGetProperty("rules", out var v))
            return null;
        if (v.ValueKind == JsonValueKind.String)
            return Str(root, "rules");
        if (v.ValueKind == JsonValueKind.Array)
        {
            var list = StrList(root, "rules");
            return list.Count == 0 ? null : string.Join("\n", list.Select(r => "- " + r));
        }
        return null;
    }

    /// <summary>True when the property is the text "expense" (the expense category list).</summary>
    private static bool IsMarker(JsonElement el, string name) =>
        el.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String &&
        string.Equals(v.GetString()?.Trim(), ExpenseCategoryList.Marker, StringComparison.OrdinalIgnoreCase);

    private static string? Str(JsonElement el, string name)
    {
        if (!el.TryGetProperty(name, out var v) || v.ValueKind != JsonValueKind.String)
            return null;
        var s = v.GetString()?.Trim();
        return string.IsNullOrEmpty(s) ? null : s;
    }

    private static List<string> StrList(JsonElement el, string name)
    {
        var list = new List<string>();
        if (el.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in v.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(item.GetString()))
                    list.Add(item.GetString()!.Trim());
            }
        }
        return list;
    }
}
