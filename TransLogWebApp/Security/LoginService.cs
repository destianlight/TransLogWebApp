using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using TransLogWebApp.Data;

namespace TransLogWebApp.Security;

public enum LoginOutcome
{
    Ok,
    Failed,
    LockedOut,

    /// <summary>The password was right, but this user belongs to another login page.</summary>
    WrongPage,
}

/// <param name="UserArea">The area the typed user belongs to; only set when the password was right.</param>
public record LoginResult(LoginOutcome Outcome, LoginArea? UserArea = null);

/// <summary>
/// The one place that checks a login and signs the user in. Every login page uses it. One account = one device: a new
/// security stamp makes every older login cookie invalid at its next check (within a minute, see Program.cs).
/// Every try is written to the login log.
/// </summary>
public partial class LoginService(
    SignInManager<AppUser> signIn,
    UserManager<AppUser> users,
    AppDbContext db,
    IHttpContextAccessor http,
    ILogger<LoginService> logger)
{
    public async Task<LoginResult> SignInAsync(string login, string password, LoginArea page)
    {
        var user = await Logins.FindAsync(users, login);
        if (user is null)
        {
            await LogAsync(null, login, page, "UnknownUser");
            return new(LoginOutcome.Failed);
        }

        if (!user.IsActive || !await CompanyIsActiveAsync(user))
        {
            await LogAsync(user.Id, login, page, "Disabled");
            return new(LoginOutcome.Failed);
        }

        var check = await signIn.CheckPasswordSignInAsync(user, password, lockoutOnFailure: true);
        if (check.IsLockedOut)
        {
            await LogAsync(user.Id, login, page, "LockedOut");
            return new(LoginOutcome.LockedOut);
        }
        if (!check.Succeeded)
        {
            await LogAsync(user.Id, login, page, "WrongPassword");
            return new(LoginOutcome.Failed);
        }

        var area = await AreaOfAsync(user);
        if (area is null)
        {
            await LogAsync(user.Id, login, page, "NoArea");
            return new(LoginOutcome.Failed);
        }
        if (area != page)
        {
            await LogAsync(user.Id, login, page, "WrongPage");
            return new(LoginOutcome.WrongPage, area);
        }

        await NewSecurityStampAsync(user);
        await signIn.SignInAsync(user, isPersistent: true);
        await LogAsync(user.Id, login, page, "Ok");
        return new(LoginOutcome.Ok, area);
    }

    private async Task<LoginArea?> AreaOfAsync(AppUser user)
    {
        var roles = await users.GetRolesAsync(user);
        if (roles.Contains(Roles.SysAdmin))
            return LoginArea.SysAdmin;
        if (user.CompanyId is null)
            return null;
        if (roles.Contains(Roles.Driver))
            return LoginArea.Driver;
        return roles.Any(r => Roles.Company.Contains(r)) ? LoginArea.Company : null;
    }

    // Written straight to the table so a user check can never block a login.
    private async Task NewSecurityStampAsync(AppUser user)
    {
        var stamp = Guid.NewGuid().ToString("N").ToUpperInvariant();
        var now = DateTime.UtcNow;
        await db.Users
            .Where(u => u.Id == user.Id)
            .ExecuteUpdateAsync(s => s
                .SetProperty(u => u.SecurityStamp, stamp)
                .SetProperty(u => u.LastLoginAt, now));

        // Keep the loaded user in step, without marking it as changed.
        var entry = db.Entry(user).Property(u => u.SecurityStamp);
        entry.CurrentValue = stamp;
        entry.OriginalValue = stamp;
    }

    private async Task<bool> CompanyIsActiveAsync(AppUser user) =>
        user.CompanyId is null || await db.Companies.AnyAsync(c => c.Id == user.CompanyId && c.IsActive);

    private async Task LogAsync(int? userId, string typed, LoginArea page, string outcome)
    {
        try
        {
            var request = http.HttpContext?.Request;
            var agent = request?.Headers.UserAgent.ToString();
            // Chrome now hides the phone model in the user agent; the client hint has it (when the site uses https).
            var hint = request?.Headers["Sec-CH-UA-Model"].ToString().Trim('"', ' ');
            var model = !string.IsNullOrEmpty(hint) ? hint : ModelFromAgent(agent);
            var appVersion = request?.Headers["X-App-Version"].ToString();

            db.LoginLogs.Add(new LoginLog
            {
                At = DateTime.UtcNow,
                UserId = userId,
                LoginText = Cut(typed.Trim(), 100)!,
                Page = page.ToString(),
                Success = outcome == "Ok",
                Outcome = outcome,
                Ip = Cut(http.HttpContext?.Connection.RemoteIpAddress?.ToString(), 45),
                PhoneModel = Cut(model, 100),
                AppVersion = Cut(appVersion, 30),
                UserAgent = Cut(agent, 400),
            });
            await db.SaveChangesAsync();
        }
        catch (Exception ex)
        {
            // The log must never stop a login.
            logger.LogWarning(ex, "Could not write the login log.");
        }
    }

    private static string? Cut(string? text, int max) =>
        string.IsNullOrEmpty(text) ? null : text.Length <= max ? text : text[..max];

    /// <summary>"Mozilla/5.0 (Linux; Android 14; SM-A546B Build/...) ..." gives "SM-A546B".</summary>
    private static string? ModelFromAgent(string? agent)
    {
        if (string.IsNullOrEmpty(agent))
            return null;
        var m = AndroidModel().Match(agent);
        return m.Success ? m.Groups[1].Value.Trim() : null;
    }

    [GeneratedRegex(@"Android [^;)]+; ([^;)]+?)(?: Build/[^;)]*)?[;)]")]
    private static partial Regex AndroidModel();
}
