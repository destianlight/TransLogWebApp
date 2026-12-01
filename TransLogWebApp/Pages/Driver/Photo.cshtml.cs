using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using TransLogWebApp.Data;
using TransLogWebApp.Security;
using TransLogWebApp.Storage;

namespace TransLogWebApp.Pages.Driver;

/// <summary>The driver changes his own photo (front camera, or the gallery).</summary>
public class PhotoModel(AppDbContext db, PhotoService photos) : PageModel
{
    public string? PhotoPath { get; private set; }

    public PhotoBox Box { get; private set; } = new(0, null, "", "", "", "user");

    public async Task<IActionResult> OnGetAsync()
    {
        var user = await MeAsync();
        if (user is null)
            return NotFound();
        Fill(user);
        return Page();
    }

    /// <summary>The photo box posts the small square JPEG here.</summary>
    public async Task<IActionResult> OnPostSaveAsync()
    {
        var user = await MeAsync();
        if (user is null)
            return NotFound();

        var (photo, error) = await PhotoService.ReadAsync(Request);
        if (photo is null)
            return BadRequest(new { ok = false, error });
        if (await photos.SaveAsync(user, photo) is { } problem)
            return BadRequest(new { ok = false, error = problem });

        TempData["Message"] = "Photo saved.";
        return new JsonResult(new { ok = true });
    }

    private async Task<AppUser?> MeAsync() =>
        User.GetUserId() is int id ? await db.Users.FirstOrDefaultAsync(u => u.Id == id) : null;

    private void Fill(AppUser user)
    {
        PhotoPath = user.PhotoPath;
        Box = new PhotoBox(user.Id, user.PhotoPath, user.FullName, "/driver/photo?handler=Save", "/driver", "user");
    }
}
