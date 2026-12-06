using System.Globalization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using TransLogWebApp.Data;

namespace TransLogWebApp.Pages.SysAdmin;

/// <summary>
/// Settings that apply to all of TransLog. Only TransLog (system admin) sees them. A setting that has its own part on this
/// page (HasOwnScreen) is shown there with its own checks; every other setting shows in the plain "Other settings" section.
/// </summary>
public class SettingsModel(AppDbContext db) : PageModel
{
    public const int MaxValue = 1000;

    /// <summary>The global distance cut-off in metres.</summary>
    public int Cutoff { get; private set; }

    /// <summary>UTC. Null until the cut-off has been saved on this page or seeded.</summary>
    public DateTime? CutoffChangedAt { get; private set; }

    /// <summary>The settings that have no screen of their own.</summary>
    public List<SystemSetting> Generic { get; private set; } = [];

    public async Task OnGetAsync() => await LoadAsync();

    public async Task<IActionResult> OnPostSaveCutoffAsync(int? metres)
    {
        if (metres is null || metres < SettingKeys.MinDistanceMetres || metres > SettingKeys.MaxDistanceMetres)
        {
            TempData["Error"] = $"The distance must be a whole number between {SettingKeys.MinDistanceMetres} and {SettingKeys.MaxDistanceMetres} metres.";
            return RedirectToPage();
        }

        var row = await db.SystemSettings.FirstOrDefaultAsync(s => s.Key == SettingKeys.DistanceCutoffMetres);
        if (row is null)
        {
            row = new SystemSetting
            {
                Key = SettingKeys.DistanceCutoffMetres,
                HasOwnScreen = true,
                Description = SettingKeys.DistanceCutoffDescription,
            };
            db.SystemSettings.Add(row);
        }
        row.Value = metres.Value.ToString(CultureInfo.InvariantCulture);
        row.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync();

        TempData["Message"] = "Distance cut-off saved.";
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostSaveGenericAsync(string? key, string? value)
    {
        var cleanValue = (value ?? "").Trim();
        if (cleanValue.Length > MaxValue)
        {
            TempData["Error"] = $"A value can be at most {MaxValue} characters.";
            return RedirectToPage();
        }

        // Only settings without a screen of their own can be changed here.
        var row = await db.SystemSettings.FirstOrDefaultAsync(s => s.Key == key && !s.HasOwnScreen);
        if (row is null)
            return NotFound();

        row.Value = cleanValue;
        row.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync();

        TempData["Message"] = $"{row.Key} saved.";
        return RedirectToPage();
    }

    private async Task LoadAsync()
    {
        var cutoffRow = await db.SystemSettings.AsNoTracking().FirstOrDefaultAsync(s => s.Key == SettingKeys.DistanceCutoffMetres);
        Cutoff = int.TryParse(cutoffRow?.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n)
            ? n
            : SettingKeys.DefaultDistanceCutoffMetres;
        CutoffChangedAt = cutoffRow?.UpdatedAt;

        Generic = await db.SystemSettings.AsNoTracking().Where(s => !s.HasOwnScreen).OrderBy(s => s.Key).ToListAsync();
    }
}
