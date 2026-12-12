using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using TransLogWebApp.Ai;
using TransLogWebApp.Data;
using TransLogWebApp.Security;

namespace TransLogWebApp.Pages.SysAdmin;

/// <summary>
/// Part 11a: the expense categories. One flat, global list kept by TransLog (system admin); each category has a Group
/// label for roll-up reports. The AI picks from the active ones. Nothing is deleted, only switched off. A rename also
/// renames the category on the documents that have it.
/// </summary>
public class CategoriesModel(AppDbContext db) : PageModel
{
    public record GroupRow(string Group, List<ExpenseCategory> Categories);

    public List<GroupRow> Groups { get; private set; } = [];

    /// <summary>All group names, for the group box suggestions.</summary>
    public List<string> GroupNames { get; private set; } = [];

    /// <summary>How many document lines use each category name (for the page, so a rename is not a surprise).</summary>
    public Dictionary<string, int> LineCounts { get; private set; } = [];

    public async Task OnGetAsync()
    {
        var all = await db.ExpenseCategories.AsNoTracking().OrderBy(c => c.SortOrder).ThenBy(c => c.Name).ToListAsync();
        // Groups in the order of their first category.
        Groups = all.GroupBy(c => c.Group, StringComparer.OrdinalIgnoreCase)
            .Select(g => new GroupRow(g.First().Group, g.ToList()))
            .ToList();
        GroupNames = Groups.Select(g => g.Group).ToList();
        LineCounts = await db.DocumentLines.AsNoTracking().Where(l => l.Category != null)
            .GroupBy(l => l.Category!).Select(g => new { g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.Key, x => x.Count, StringComparer.OrdinalIgnoreCase);
    }

    public async Task<IActionResult> OnPostAddAsync(string? name, string? group, int? sortOrder)
    {
        var cleanName = Clean(name);
        var cleanGroup = Clean(group);
        if (Check(cleanName, cleanGroup) is string problem)
            return Fail(problem);
        if (await db.ExpenseCategories.AnyAsync(c => c.Name == cleanName))
            return Fail($"There is already a category called {cleanName}.");

        var order = sortOrder ?? (await db.ExpenseCategories.MaxAsync(c => (int?)c.SortOrder) ?? 0) + 10;
        db.ExpenseCategories.Add(new ExpenseCategory
        {
            Name = cleanName!,
            Group = cleanGroup!,
            SortOrder = order,
            IsActive = true,
            UpdatedAt = DateTime.UtcNow,
            UpdatedById = User.GetUserId(),
        });
        await db.SaveChangesAsync();
        await ExpenseCategoryList.LoadAsync(db);
        return Done($"{cleanName} added to {cleanGroup}.");
    }

    public async Task<IActionResult> OnPostSaveAsync(int id, string? name, string? group, int sortOrder, bool active)
    {
        var cleanName = Clean(name);
        var cleanGroup = Clean(group);
        if (Check(cleanName, cleanGroup) is string problem)
            return Fail(problem);

        var cat = await db.ExpenseCategories.FirstOrDefaultAsync(c => c.Id == id);
        if (cat is null)
            return NotFound();
        if (await db.ExpenseCategories.AnyAsync(c => c.Name == cleanName && c.Id != id))
            return Fail($"There is already a category called {cleanName}.");

        var oldName = cat.Name;
        var renamed = !string.Equals(oldName, cleanName, StringComparison.Ordinal);
        if (!renamed && cat.Group == cleanGroup && cat.SortOrder == sortOrder && cat.IsActive == active)
            return Done("Nothing changed.");

        await using var tx = await db.Database.BeginTransactionAsync();
        cat.Name = cleanName!;
        cat.Group = cleanGroup!;
        cat.SortOrder = sortOrder;
        cat.IsActive = active;
        cat.UpdatedAt = DateTime.UtcNow;
        cat.UpdatedById = User.GetUserId();
        await db.SaveChangesAsync();
        var (lines, docs) = renamed ? await ExpenseCategoryList.RenameOnDocumentsAsync(db, oldName, cleanName!) : (0, 0);
        await tx.CommitAsync();
        await ExpenseCategoryList.LoadAsync(db);

        var message = $"{cleanName} saved{(active ? "" : " (off)")}.";
        if (renamed)
            message += $" Renamed from {oldName} on {lines} {(lines == 1 ? "line" : "lines")} and {docs} {(docs == 1 ? "document" : "documents")}.";
        return Done(message);
    }

    private static string? Clean(string? text)
    {
        var t = (text ?? "").Trim();
        return t.Length == 0 ? null : t;
    }

    private static string? Check(string? name, string? group)
    {
        if (name is null || name.Length > ExpenseCategory.MaxName)
            return $"Type a category name of 1 to {ExpenseCategory.MaxName} characters.";
        if (group is null || group.Length > ExpenseCategory.MaxGroup)
            return $"Type a group of 1 to {ExpenseCategory.MaxGroup} characters (for example Fuel, Vehicle, Driver, Road, Other).";
        return null;
    }

    private IActionResult Fail(string message)
    {
        TempData["Error"] = message;
        return RedirectToPage();
    }

    private IActionResult Done(string message)
    {
        TempData["Message"] = message;
        return RedirectToPage();
    }
}
