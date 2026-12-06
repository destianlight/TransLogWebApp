using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using TransLogWebApp.Ai;
using TransLogWebApp.Data;

namespace TransLogWebApp.Pages.SysAdmin.Ai;

/// <summary>Part 7a2: the document types the AI reads (one global list kept by TransLog).</summary>
public class DocTypesModel(AppDbContext db) : PageModel
{
    public record Row(DocumentType Type, int Fields, bool Lines, bool Valid);

    public List<Row> Rows { get; private set; } = [];

    public async Task OnGetAsync()
    {
        var types = await db.DocumentTypes.AsNoTracking()
            .OrderByDescending(t => t.IsActive).ThenBy(t => t.SortOrder).ThenBy(t => t.Name).ToListAsync();
        Rows = types.Select(t =>
        {
            var def = DocTypeDefinitions.Parse(t.Definition, out _);
            return new Row(t, def?.Fields.Count ?? 0, def?.UseLines ?? false, def is not null);
        }).ToList();
    }
}
