using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace TransLogWebApp.Pages.SysAdmin;

/// <summary>The companies list is the SysAdmin home page. This address only sends there.</summary>
public class CompaniesModel : PageModel
{
    public IActionResult OnGet() => LocalRedirect("/sysadmin");
}
