using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using TransLogWebApp.Data;

namespace TransLogWebApp.Pages.SysAdmin;

public class IndexModel(AppDbContext db) : PageModel
{
    public record Row(int Id, string Name, int Users, DateTime CreatedAt, bool IsActive);

    public List<Row> Companies { get; private set; } = [];

    public async Task OnGetAsync()
    {
        Companies = await db.Companies.AsNoTracking()
            .OrderBy(c => c.Name)
            .Select(c => new Row(c.Id, c.Name, db.Users.Count(u => u.CompanyId == c.Id), c.CreatedAt, c.IsActive))
            .ToListAsync();
    }
}
