using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using TransLogWebApp.Ai;
using TransLogWebApp.Data;

namespace TransLogWebApp.Pages.SysAdmin.Ai;

/// <summary>Part 7a1: AI providers with their key status and the price that counts now.</summary>
public class ProvidersModel(AppDbContext db, AiKeys keys) : PageModel
{
    public record Row(AiProvider Provider, string KeyStatus, AiPrice? Price);

    public List<Row> Rows { get; private set; } = [];

    public decimal UsdToZar { get; private set; }

    public async Task OnGetAsync()
    {
        var now = DateTime.UtcNow;
        UsdToZar = await AiPricing.UsdToZarAsync(db);
        var providers = await db.AiProviders.AsNoTracking().OrderByDescending(p => p.IsGlobal).ThenBy(p => p.Name).ToListAsync();
        foreach (var p in providers)
            Rows.Add(new Row(p, keys.Describe(p), await AiPricing.FindAsync(db, p.Id, p.Model, now)));
    }
}
