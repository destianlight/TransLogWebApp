using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace TransLogWebApp.Pages.Driver;

/// <summary>
/// The driver home is a plain static file, so the phone can keep it and open it without internet.
/// This page only checks the login (the folder policy) and hands the file over.
/// </summary>
public class IndexModel(IWebHostEnvironment env) : PageModel
{
    public IActionResult OnGet()
    {
        Response.Headers.CacheControl = "no-cache";
        return PhysicalFile(Path.Combine(env.WebRootPath, "driver-app", "home.html"), "text/html; charset=utf-8");
    }
}
