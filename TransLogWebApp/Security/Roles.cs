using System.Globalization;
using System.Security.Claims;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using TransLogWebApp.Data;

namespace TransLogWebApp.Security;

public static class Roles
{
    /// <summary>TransLog staff. Not tied to a company.</summary>
    public const string SysAdmin = "SysAdmin";

    public const string Owner = "Owner";
    public const string Admin = "Admin";
    public const string Manager = "Manager";
    public const string Capturer = "Capturer";
    public const string Viewer = "Viewer";

    /// <summary>A driver of a company. Opens only the Driver area.</summary>
    public const string Driver = "Driver";

    public static readonly string[] All = [SysAdmin, Owner, Admin, Manager, Capturer, Viewer, Driver];

    /// <summary>Office roles of a company: they open the company area.</summary>
    public static readonly string[] Company = [Owner, Admin, Manager, Capturer, Viewer];

    /// <summary>
    /// Roles an Owner or Admin can give (and change) in the company area. Owners are made and changed by TransLog only,
    /// so an Admin never touches an Owner.
    /// </summary>
    public static readonly string[] CompanyGive = [Admin, Manager, Capturer, Viewer];
}

public static class Policies
{
    public const string SysAdmin = "SysAdmin";

    /// <summary>Any office user of a company.</summary>
    public const string CompanyMember = "CompanyMember";

    /// <summary>An Owner or Admin of a company: manages the company's users.</summary>
    public const string CompanyAdmin = "CompanyAdmin";

    /// <summary>Owner, Admin or Manager of a company: adds and changes vehicles, and manages drivers. Other office roles only look at vehicles.</summary>
    public const string FleetEdit = "FleetEdit";

    /// <summary>The Owner of a company: company settings.</summary>
    public const string CompanyOwner = "CompanyOwner";

    /// <summary>A driver of a company.</summary>
    public const string DriverMember = "DriverMember";
}

public static class AppClaims
{
    public const string CompanyId = "translog:company_id";
    public const string FullName = "translog:full_name";
    public const string CompanyName = "translog:company_name";
}

/// <summary>The three login pages, and the three areas they open.</summary>
public enum LoginArea
{
    Driver,
    Company,
    SysAdmin,
}

public static class ClaimsPrincipalExtensions
{
    public static int? GetUserId(this ClaimsPrincipal user) =>
        int.TryParse(user.FindFirstValue(ClaimTypes.NameIdentifier), NumberStyles.Integer, CultureInfo.InvariantCulture, out var id) ? id : null;

    public static int? GetCompanyId(this ClaimsPrincipal user) =>
        int.TryParse(user.FindFirstValue(AppClaims.CompanyId), NumberStyles.Integer, CultureInfo.InvariantCulture, out var id) ? id : null;

    public static string GetFullName(this ClaimsPrincipal user) =>
        user.FindFirstValue(AppClaims.FullName) is { Length: > 0 } name ? name : user.Identity?.Name ?? "";

    public static string GetCompanyName(this ClaimsPrincipal user) =>
        user.FindFirstValue(AppClaims.CompanyName) ?? "";

    /// <summary>The area a logged-in user belongs to, or null when he belongs to none (for example a company user without a company).</summary>
    public static LoginArea? GetArea(this ClaimsPrincipal user)
    {
        if (user.IsInRole(Roles.SysAdmin))
            return LoginArea.SysAdmin;
        if (user.GetCompanyId() is null)
            return null;
        return user.IsInRole(Roles.Driver) ? LoginArea.Driver : LoginArea.Company;
    }

    /// <summary>Where a logged-in user starts: his own area.</summary>
    public static string HomePath(this ClaimsPrincipal user) => user.GetArea() switch
    {
        LoginArea.SysAdmin => "/sysadmin",
        LoginArea.Driver => "/driver",
        LoginArea.Company => "/company",
        _ => "/",
    };

    public static string GetRoleName(this ClaimsPrincipal user) =>
        Roles.All.FirstOrDefault(user.IsInRole) ?? "";
}

/// <summary>Adds the company id, company name and full name to the login cookie (rebuilt every minute by the security stamp check).</summary>
public class AppClaimsFactory(UserManager<AppUser> users, RoleManager<AppRole> roles, IOptions<IdentityOptions> options, AppDbContext db)
    : UserClaimsPrincipalFactory<AppUser, AppRole>(users, roles, options)
{
    protected override async Task<ClaimsIdentity> GenerateClaimsAsync(AppUser user)
    {
        var identity = await base.GenerateClaimsAsync(user);
        identity.AddClaim(new Claim(AppClaims.FullName, user.FullName));
        if (user.CompanyId is int companyId)
        {
            identity.AddClaim(new Claim(AppClaims.CompanyId, companyId.ToString(CultureInfo.InvariantCulture)));
            var name = await db.Companies.Where(c => c.Id == companyId).Select(c => c.Name).FirstOrDefaultAsync();
            identity.AddClaim(new Claim(AppClaims.CompanyName, name ?? ""));
        }
        return identity;
    }
}
