using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using TransLogWebApp.Data;

namespace TransLogWebApp.Ai;

/// <summary>
/// Part 11a: the expense category list (table ExpenseCategories), kept in memory so a document type definition that says
/// "categories": "expense" (at the top for its Category field, or inside "lines") gets the active names without a database
/// call. Loaded at startup and again after every change on the SysAdmin Categories page.
/// </summary>
public static class ExpenseCategoryList
{
    /// <summary>The word in a definition that means "use the expense category list".</summary>
    public const string Marker = "expense";

    private static volatile IReadOnlyList<string> names = [];

    /// <summary>The active category names, in sort order.</summary>
    public static IReadOnlyList<string> Names => names;

    public static async Task LoadAsync(AppDbContext db, CancellationToken ct = default)
    {
        names = await db.ExpenseCategories.AsNoTracking()
            .Where(c => c.IsActive)
            .OrderBy(c => c.SortOrder).ThenBy(c => c.Name)
            .Select(c => c.Name)
            .ToListAsync(ct);
    }

    /// <summary>The name as it is in the list when it matches whatever the case ("diesel" becomes "Diesel"), else the value as given.</summary>
    public static string? Canonical(string? value, IReadOnlyList<string> list)
    {
        if (value is null)
            return null;
        return list.FirstOrDefault(n => string.Equals(n, value.Trim(), StringComparison.OrdinalIgnoreCase)) ?? value;
    }

    /// <summary>The starting list agreed 12 Dec 2026 ("TransLog Expense Report Plan" section 2): group, names.</summary>
    public static readonly (string Group, string[] Names)[] Starting =
    [
        ("Fuel", ["Diesel", "Petrol", "AdBlue"]),
        ("Vehicle", ["Tyres", "Repairs & parts", "Servicing", "Oil & lubricants", "Wash", "Licences & permits"]),
        ("Driver", ["Meals", "Accommodation", "Airtime & data"]),
        ("Road", ["Tolls", "Parking", "Fines", "Border & customs fees", "Weighbridge fees"]),
        ("Other", ["Cargo handling", "Other"]),
    ];

    /// <summary>
    /// Startup: when the table is still empty, adds the starting list and switches the Fuel Slip and General Receipt
    /// definitions to the list (a new version of each, the old one kept in the history). Then loads the list.
    /// </summary>
    public static async Task SeedAsync(AppDbContext db, ILogger logger)
    {
        if (!await db.ExpenseCategories.AnyAsync())
        {
            var now = DateTime.UtcNow;
            var order = 0;
            foreach (var (group, list) in Starting)
            {
                foreach (var name in list)
                {
                    db.ExpenseCategories.Add(new ExpenseCategory
                    {
                        Name = name,
                        Group = group,
                        SortOrder = order += 10,
                        IsActive = true,
                        UpdatedAt = now,
                    });
                }
            }
            await db.SaveChangesAsync();

            foreach (var key in new[] { "FuelSlip", "GeneralReceipt" })
            {
                var type = await db.DocumentTypes.FirstOrDefaultAsync(t => t.Key == key);
                if (type is null || UseList(type.Definition) is not string text || text == type.Definition)
                    continue;
                db.DocumentTypeHistories.Add(new DocumentTypeHistory
                {
                    DocumentTypeId = type.Id,
                    Version = type.Version,
                    Definition = type.Definition,
                    SavedAt = type.UpdatedAt,
                    SavedById = type.UpdatedById,
                });
                type.Version++;
                type.Definition = text;
                type.UpdatedAt = now;
                type.UpdatedById = null;
                logger.LogInformation("Part 11a: {Key} now uses the expense category list (v{Version}).", key, type.Version);
            }
            await db.SaveChangesAsync();
        }

        // Part 11b: how the starting types count in the expense report, added once to types that have no "expense" yet.
        foreach (var (key, rule) in ExpenseRules)
        {
            var type = await db.DocumentTypes.FirstOrDefaultAsync(t => t.Key == key);
            if (type is null || AddRule(type.Definition, rule) is not string text)
                continue;
            db.DocumentTypeHistories.Add(new DocumentTypeHistory
            {
                DocumentTypeId = type.Id,
                Version = type.Version,
                Definition = type.Definition,
                SavedAt = type.UpdatedAt,
                SavedById = type.UpdatedById,
            });
            type.Version++;
            type.Definition = text;
            type.UpdatedAt = DateTime.UtcNow;
            type.UpdatedById = null;
            logger.LogInformation("Part 11b: {Key} now counts in the expense report (v{Version}).", key, type.Version);
        }
        await db.SaveChangesAsync();

        await LoadAsync(db);
    }

    /// <summary>Part 11b: the "expense" rule of each starting type that counts as an expense.</summary>
    private static readonly (string Key, string Rule)[] ExpenseRules =
    [
        ("FuelSlip", """{ "amount": "Amount", "categoryField": "Product" }"""),
        ("GeneralReceipt", """{ "amount": "Total", "categoryField": "Category" }"""),
        ("WeighbridgeTicket", """{ "amount": "Fee", "category": "Weighbridge fees", "lines": false }"""),
        ("TollSlip", """{ "amount": "Amount", "category": "Tolls" }"""),
    ];

    /// <summary>The definition with "expense" added, or null when it already has one (or cannot be read).</summary>
    private static string? AddRule(string definition, string rule)
    {
        try
        {
            if (JsonNode.Parse(definition, documentOptions: new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip }) is not JsonObject root ||
                root.ContainsKey("expense"))
                return null;
            root["expense"] = JsonNode.Parse(rule);
            var text = root.ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
            // Only when the type still reads with the rule (field names changed by hand = left alone).
            return DocTypeDefinitions.Parse(text, out _) is { Expense: not null } ? text : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// The definition with its category lists replaced by "expense": the top "categories" when it is a list, and the lines'
    /// categories when the type has lines. The old Fuel Slip rule about "category AdBlue or Other" is brought up to date.
    /// Null when the json cannot be read or nothing needed changing.
    /// </summary>
    private static string? UseList(string definition)
    {
        JsonNode? node;
        try
        {
            node = JsonNode.Parse(definition, documentOptions: new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
        }
        catch (JsonException)
        {
            return null;
        }
        if (node is not JsonObject root)
            return null;

        var changed = false;
        if (root["categories"] is JsonArray)
        {
            root["categories"] = Marker;
            changed = true;
        }
        if (root["lines"] is JsonObject lines && lines["use"]?.GetValueKind() == JsonValueKind.True &&
            lines["categories"]?.GetValueKind() != JsonValueKind.String)
        {
            lines["categories"] = Marker;
            changed = true;
        }
        if (root["rules"] is JsonArray rules)
        {
            for (var i = 0; i < rules.Count; i++)
            {
                if (rules[i]?.GetValueKind() == JsonValueKind.String && rules[i]!.GetValue<string>() is string r && r.Contains("(category AdBlue or Other,", StringComparison.Ordinal))
                {
                    rules[i] = r.Replace("(category AdBlue or Other,", "(category AdBlue, Oil & lubricants or the closest one from the list,", StringComparison.Ordinal);
                    changed = true;
                }
            }
        }

        if (!changed)
            return null;
        return root.ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
    }

    /// <summary>
    /// A rename also renames the category on the documents: on every line, and in the Category field of every document
    /// type that uses the list. Returns how many lines and documents changed.
    /// </summary>
    public static async Task<(int Lines, int Documents)> RenameOnDocumentsAsync(AppDbContext db, string oldName, string newName)
    {
        var lines = await db.DocumentLines.Where(l => l.Category == oldName)
            .ExecuteUpdateAsync(s => s.SetProperty(l => l.Category, newName));

        var docs = 0;
        var types = await db.DocumentTypes.AsNoTracking().ToListAsync();
        foreach (var t in types)
        {
            var def = DocTypeDefinitions.Parse(t.Definition, out _);
            if (def is not { ExpenseCategories: true } || def.CategoryField is not { } field ||
                !field.Slot.StartsWith("Text", StringComparison.Ordinal) || !DocTypeDefinitions.IsSlot(field.Slot))
                continue;
            // The column name comes from a checked slot name (Text1 ... Text12), never from typed text.
#pragma warning disable EF1002
            docs += await db.Database.ExecuteSqlRawAsync(
                $"UPDATE Documents SET [{field.Slot}] = {{0}} WHERE DocumentTypeId = {{1}} AND [{field.Slot}] = {{2}}",
                newName, t.Id, oldName);
#pragma warning restore EF1002
        }
        return (lines, docs);
    }
}
