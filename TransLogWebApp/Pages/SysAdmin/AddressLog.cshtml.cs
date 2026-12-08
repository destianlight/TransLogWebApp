using System.Globalization;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using TransLogWebApp.Data;
namespace TransLogWebApp.Pages.SysAdmin;
public class AddressLogModel(AppDbContext db) : PageModel
{
 public List<AddressLookupLog> Lines { get; private set; } = [];
 public async Task OnGetAsync() => Lines = await db.AddressLookupLogs.AsNoTracking().OrderByDescending(x=>x.Id).Take(100).ToListAsync();
 public static string OutcomeText(AddressOutcome x) => x switch { AddressOutcome.SavedReused=>"Saved address reused", AddressOutcome.Geo=>"TransLog Geo", AddressOutcome.Nominatim=>"Nominatim", AddressOutcome.Geoapify=>"Geoapify", AddressOutcome.NothingHere=>"No address there", _=>"Failed" };
 public static string Point(decimal a, decimal b) => a.ToString("0.000000",CultureInfo.InvariantCulture)+", "+b.ToString("0.000000",CultureInfo.InvariantCulture);
}
