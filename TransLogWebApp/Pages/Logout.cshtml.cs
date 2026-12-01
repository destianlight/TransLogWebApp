using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using TransLogWebApp.Data;
using TransLogWebApp.Security;

namespace TransLogWebApp.Pages;

[AllowAnonymous]
public class LogoutModel(SignInManager<AppUser> signIn) : PageModel
{
    public IActionResult OnGet() => Redirect("/");

    public async Task<IActionResult> OnPostAsync()
    {
        var area = User.GetArea();
        await signIn.SignOutAsync();
        return area switch
        {
            LoginArea.Driver => LocalRedirect("/driver/login"),
            LoginArea.SysAdmin => LocalRedirect("/sysadmin/login"),
            _ => LocalRedirect("/"),
        };
    }
}
