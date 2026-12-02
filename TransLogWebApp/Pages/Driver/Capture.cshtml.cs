using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace TransLogWebApp.Pages.Driver;

/// <summary>
/// Part 6b1: the camera, the review screen and the media list. Like the home page it is a plain static file
/// (wwwroot/driver-app/capture.html) that the phone can keep; this page only checks the login and hands it over.
/// </summary>
public class CaptureModel(IWebHostEnvironment env) : PageModel
{
    public IActionResult OnGet()
    {
        Response.Headers.CacheControl = "no-cache";
        return PhysicalFile(Path.Combine(env.WebRootPath, "driver-app", "capture.html"), "text/html; charset=utf-8");
    }
}
