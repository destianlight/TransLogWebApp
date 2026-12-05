using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using TransLogWebApp.Data;

namespace TransLogWebApp.Pages.SysAdmin;

/// <summary>
/// The vehicle types and trailer types. Only TransLog (system admin) makes and changes them; a company picks one for each
/// of its vehicles and trailers. A type is never deleted, only switched off (it stays on what already has it).
/// </summary>
public class TypesModel(AppDbContext db) : PageModel
{
    public const int MaxName = 60;

    public record TypeRow(int Id, string Name, bool IsActive, int InUse);

    public record TypeGroup(string Kind, string Title, string Hint, string Noun, List<TypeRow> Rows);

    public List<TypeGroup> Groups { get; private set; } = [];

    public async Task OnGetAsync() => await LoadAsync();

    public async Task<IActionResult> OnPostAddAsync(string kind, string? name)
    {
        var clean = (name ?? "").Trim();
        if (clean.Length is 0 or > MaxName)
        {
            TempData["Error"] = $"Type a name of 1 to {MaxName} characters.";
            return RedirectToPage();
        }

        switch (kind)
        {
            case "vehicle":
                if (await db.VehicleTypes.AnyAsync(t => t.Name == clean))
                {
                    TempData["Error"] = $"There is already a vehicle type called {clean}.";
                    return RedirectToPage();
                }
                db.VehicleTypes.Add(new VehicleType { Name = clean, IsActive = true, CreatedAt = DateTime.UtcNow });
                break;
            case "trailer":
                if (await db.TrailerTypes.AnyAsync(t => t.Name == clean))
                {
                    TempData["Error"] = $"There is already a trailer type called {clean}.";
                    return RedirectToPage();
                }
                db.TrailerTypes.Add(new TrailerType { Name = clean, IsActive = true, CreatedAt = DateTime.UtcNow });
                break;
            default:
                return NotFound();
        }

        await db.SaveChangesAsync();
        TempData["Message"] = $"{clean} added.";
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostSaveAsync(string kind, int id, string? name, bool active)
    {
        var clean = (name ?? "").Trim();
        if (clean.Length is 0 or > MaxName)
        {
            TempData["Error"] = $"Type a name of 1 to {MaxName} characters.";
            return RedirectToPage();
        }

        switch (kind)
        {
            case "vehicle":
                var vt = await db.VehicleTypes.FirstOrDefaultAsync(t => t.Id == id);
                if (vt is null)
                    return NotFound();
                if (await db.VehicleTypes.AnyAsync(t => t.Name == clean && t.Id != id))
                {
                    TempData["Error"] = $"There is already a vehicle type called {clean}.";
                    return RedirectToPage();
                }
                vt.Name = clean;
                vt.IsActive = active;
                break;
            case "trailer":
                var tt = await db.TrailerTypes.FirstOrDefaultAsync(t => t.Id == id);
                if (tt is null)
                    return NotFound();
                if (await db.TrailerTypes.AnyAsync(t => t.Name == clean && t.Id != id))
                {
                    TempData["Error"] = $"There is already a trailer type called {clean}.";
                    return RedirectToPage();
                }
                tt.Name = clean;
                tt.IsActive = active;
                break;
            default:
                return NotFound();
        }

        await db.SaveChangesAsync();
        TempData["Message"] = $"{clean} saved.";
        return RedirectToPage();
    }

    private async Task LoadAsync()
    {
        var vehicleUse = await db.Vehicles.AsNoTracking()
            .Where(v => v.VehicleTypeId != null)
            .GroupBy(v => v.VehicleTypeId!.Value)
            .Select(g => new { Id = g.Key, N = g.Count() })
            .ToDictionaryAsync(x => x.Id, x => x.N);
        var trailerUse = await db.Trailers.AsNoTracking()
            .Where(t => t.TrailerTypeId != null)
            .GroupBy(t => t.TrailerTypeId!.Value)
            .Select(g => new { Id = g.Key, N = g.Count() })
            .ToDictionaryAsync(x => x.Id, x => x.N);

        var vehicleTypes = await db.VehicleTypes.AsNoTracking()
            .OrderByDescending(t => t.IsActive).ThenBy(t => t.Name).ToListAsync();
        var trailerTypes = await db.TrailerTypes.AsNoTracking()
            .OrderByDescending(t => t.IsActive).ThenBy(t => t.Name).ToListAsync();

        Groups =
        [
            new TypeGroup("vehicle", "Vehicle types",
                "For example Truck tractor, Rigid truck, Bakkie. Companies pick one for each vehicle.", "vehicle type",
                vehicleTypes.Select(t => new TypeRow(t.Id, t.Name, t.IsActive, vehicleUse.GetValueOrDefault(t.Id))).ToList()),
            new TypeGroup("trailer", "Trailer types",
                "For example Side tipper, Flat deck, Tanker. Companies pick one for each trailer.", "trailer type",
                trailerTypes.Select(t => new TypeRow(t.Id, t.Name, t.IsActive, trailerUse.GetValueOrDefault(t.Id))).ToList()),
        ];
    }
}
