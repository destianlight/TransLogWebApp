using System.Globalization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.AspNetCore.DataProtection.Repositories;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using TransLogWebApp.Data;
using TransLogWebApp.Security;

// South Africa only: en-ZA, but with "." as the decimal separator.
var culture = (CultureInfo)new CultureInfo("en-ZA").Clone();
culture.NumberFormat.NumberDecimalSeparator = ".";
culture.NumberFormat.NumberGroupSeparator = " ";
culture.NumberFormat.CurrencyDecimalSeparator = ".";
culture.NumberFormat.CurrencyGroupSeparator = " ";
CultureInfo.DefaultThreadCurrentCulture = culture;
CultureInfo.DefaultThreadCurrentUICulture = culture;
CultureInfo.CurrentCulture = culture;
CultureInfo.CurrentUICulture = culture;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddHttpClient();

// Reverse geocoding for media GPS only. Order: shared cache, TransLog Geo, Nominatim, Geoapify.
builder.Services.Configure<TransLogWebApp.Places.AddressOptions>(builder.Configuration.GetSection(TransLogWebApp.Places.AddressOptions.Section));
builder.Services.AddSingleton<TransLogWebApp.Places.AddressOptionsStore>();
builder.Services.AddHttpClient(TransLogWebApp.Places.AddressOptions.HttpName, c =>
{
    c.Timeout = Timeout.InfiniteTimeSpan; // each provider has its own timeout
    c.DefaultRequestHeaders.UserAgent.ParseAdd("TransLog/1.0 (+https://trans-log.duckdns.org)");
});
builder.Services.AddSingleton<TransLogWebApp.Places.IAddressLookup, TransLogWebApp.Places.GeoAddressLookup>();
builder.Services.AddSingleton<TransLogWebApp.Places.IAddressLookup, TransLogWebApp.Places.NominatimLookup>();
builder.Services.AddSingleton<TransLogWebApp.Places.IAddressLookup, TransLogWebApp.Places.GeoapifyLookup>();
builder.Services.AddSingleton<TransLogWebApp.Places.AddressSkipper>();
builder.Services.AddScoped<TransLogWebApp.Places.AddressResolver>();
builder.Services.AddScoped<TransLogWebApp.Places.AddressFiller>();
builder.Services.AddScoped<TransLogWebApp.Places.GeoNearbyLookup>();
builder.Services.AddScoped<TransLogWebApp.Places.GeoapifyNearbyLookup>();
builder.Services.AddHostedService<TransLogWebApp.Places.AddressWorker>();
// Keeps TransLog Geo awake (uses Address:GeoUrl).
builder.Services.AddHostedService<TransLogWebApp.Places.GeoPingWorker>();
// Part 7a1: AI. Test button (short), AI calls (long: a photo can take a while), exchange rate.
builder.Services.AddHttpClient(TransLogWebApp.Ai.AiProviders.HttpName, c => c.Timeout = TimeSpan.FromSeconds(20));
builder.Services.AddHttpClient(TransLogWebApp.Ai.AiClientFactory.HttpName, c => c.Timeout = TimeSpan.FromSeconds(180));
builder.Services.AddHttpClient(TransLogWebApp.Ai.HttpRateFetcher.HttpName, c => c.Timeout = TimeSpan.FromSeconds(15));
builder.Services.AddHttpContextAccessor();

// ---- Database ----
builder.Services.AddDbContext<AppDbContext>((sp, options) =>
{
    var cs = sp.GetRequiredService<IConfiguration>().GetConnectionString("Default");
    if (string.IsNullOrWhiteSpace(cs))
        throw new InvalidOperationException("ConnectionStrings:Default is not set. Put it in appsettings.Production.json on the server.");
    options.UseSqlServer(cs, sql => sql.UseCompatibilityLevel(160)); // SQL Server 2022
});

// ---- Login ----
builder.Services
    .AddIdentity<AppUser, AppRole>(o =>
    {
        // Simple passwords: at least 6 characters, no other rules.
        o.Password.RequiredLength = 6;
        o.Password.RequiredUniqueChars = 1;
        o.Password.RequireDigit = false;
        o.Password.RequireLowercase = false;
        o.Password.RequireUppercase = false;
        o.Password.RequireNonAlphanumeric = false;

        // 5 wrong tries locks the account for 10 minutes.
        o.Lockout.MaxFailedAccessAttempts = 5;
        o.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(10);
        o.Lockout.AllowedForNewUsers = true;

        // Drivers may have no email, so Identity's own email check is off; AppUserValidator checks that
        // emails and cell numbers are unique.
        o.User.RequireUniqueEmail = false;
        o.SignIn.RequireConfirmedAccount = false;
    })
    .AddEntityFrameworkStores<AppDbContext>()
    .AddDefaultTokenProviders()
    .AddUserValidator<AppUserValidator>()
    .AddClaimsPrincipalFactory<AppClaimsFactory>();

builder.Services.AddScoped<LoginService>();

builder.Services.ConfigureApplicationCookie(o =>
{
    o.Cookie.Name = "translog.auth";
    o.LoginPath = "/company/login";
    o.LogoutPath = "/logout";
    o.ExpireTimeSpan = TimeSpan.FromDays(30);
    o.SlidingExpiration = true;
    // Not logged in: each area sends you to its own login page.
    o.Events.OnRedirectToLogin = ctx =>
    {
        if (ctx.Request.Headers["X-Requested-With"] == "XMLHttpRequest")
        {
            ctx.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return Task.CompletedTask;
        }
        var path = ctx.Request.Path;
        var target = path.StartsWithSegments("/driver", StringComparison.OrdinalIgnoreCase) ? "/driver/login"
            : path.StartsWithSegments("/sysadmin", StringComparison.OrdinalIgnoreCase) ? "/sysadmin/login"
            : "/company/login";
        var back = Uri.EscapeDataString(ctx.Request.PathBase + ctx.Request.Path + ctx.Request.QueryString);
        ctx.Response.Redirect($"{target}?{ctx.Options.ReturnUrlParameter}={back}");
        return Task.CompletedTask;
    };
    // Logged in but not allowed (for example an Owner opening /sysadmin): answer "not found".
    o.Events.OnRedirectToAccessDenied = ctx =>
    {
        ctx.Response.StatusCode = StatusCodes.Status404NotFound;
        return Task.CompletedTask;
    };
});

// The login cookie is checked against the database every minute (setting Login:RecheckSeconds, default 60).
// A disabled user or company, a changed password, or a login on another device logs this one out within that time:
// each login gets a new security stamp (LoginService), so one account = one device.
builder.Services.AddOptions<SecurityStampValidatorOptions>()
    .Configure<IConfiguration>((o, config) =>
        o.ValidationInterval = TimeSpan.FromSeconds(Math.Max(0, config.GetValue("Login:RecheckSeconds", 60))));

// ---- Keys that lock the login cookie ----
// Saved as files in App_Data/keys (setting DataProtection:KeysPath), so logins survive app restarts and deploys.
// Without this the keys live only in memory and every app pool recycle on Plesk logs everybody out.
// Deploy never deletes App_Data; IIS never serves it.
builder.Services.AddDataProtection().SetApplicationName("TransLog");
builder.Services.AddOptions<KeyManagementOptions>()
    .Configure<IConfiguration, IWebHostEnvironment, ILoggerFactory>((o, config, env, logs) =>
    {
        var path = config["DataProtection:KeysPath"];
        var folder = string.IsNullOrWhiteSpace(path) ? Path.Combine(env.ContentRootPath, "App_Data", "keys") : path;
        o.XmlRepository = new FileSystemXmlRepository(new DirectoryInfo(folder), logs);
    });

// ---- Who may open what: everything needs a login unless a page says [AllowAnonymous] ----
builder.Services.AddAuthorizationBuilder()
    .SetFallbackPolicy(new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build())
    .AddPolicy(Policies.SysAdmin, p => p.RequireRole(Roles.SysAdmin))
    .AddPolicy(Policies.CompanyMember, p => p.RequireRole(Roles.Company).RequireClaim(AppClaims.CompanyId))
    .AddPolicy(Policies.CompanyAdmin, p => p.RequireRole(Roles.Owner, Roles.Admin).RequireClaim(AppClaims.CompanyId))
    .AddPolicy(Policies.FleetEdit, p => p.RequireRole(Roles.Owner, Roles.Admin, Roles.Manager).RequireClaim(AppClaims.CompanyId))
    .AddPolicy(Policies.CompanyOwner, p => p.RequireRole(Roles.Owner).RequireClaim(AppClaims.CompanyId))
    .AddPolicy(Policies.DriverMember, p => p.RequireRole(Roles.Driver).RequireClaim(AppClaims.CompanyId));

builder.Services.AddRazorPages(o =>
{
    o.Conventions.AuthorizeFolder("/SysAdmin", Policies.SysAdmin);
    o.Conventions.AuthorizeFolder("/Company", Policies.CompanyMember);
    o.Conventions.AuthorizeFolder("/Company/Users", Policies.CompanyAdmin);
    o.Conventions.AuthorizeFolder("/Company/Drivers", Policies.FleetEdit);
    o.Conventions.AuthorizePage("/Company/Links", Policies.FleetEdit);
    o.Conventions.AuthorizePage("/Company/Settings", Policies.CompanyOwner);
    o.Conventions.AuthorizePage("/Company/QuickPicks", Policies.FleetEdit);
    o.Conventions.AuthorizePage("/Company/Checks", Policies.FleetEdit);
    o.Conventions.AuthorizePage("/Company/Vehicles/New", Policies.FleetEdit);
    o.Conventions.AuthorizePage("/Company/Vehicles/Edit", Policies.FleetEdit);
    o.Conventions.AuthorizePage("/Company/Trailers/New", Policies.FleetEdit);
    o.Conventions.AuthorizePage("/Company/Trailers/Edit", Policies.FleetEdit);
    o.Conventions.AuthorizeFolder("/Driver", Policies.DriverMember);
    o.Conventions.AllowAnonymousToPage("/SysAdmin/Login");
    o.Conventions.AllowAnonymousToPage("/Company/Login");
    o.Conventions.AllowAnonymousToPage("/Driver/Login");
});

builder.Services.AddScoped<TransLogWebApp.Storage.PhotoService>();
builder.Services.AddScoped<TransLogWebApp.Fleet.LinkService>();
builder.Services.AddScoped<TransLogWebApp.Fleet.TrailerLinkService>();
builder.Services.AddScoped<TransLogWebApp.Capture.MediaStorage>();
builder.Services.AddScoped<TransLogWebApp.Capture.UploadKeys>();

// Part 7a1: AI providers, prices, the AI log and the daily exchange rate.
builder.Services.AddSingleton<TransLogWebApp.Ai.AiKeys>();
builder.Services.AddSingleton<TransLogWebApp.Ai.IAiClientFactory, TransLogWebApp.Ai.AiClientFactory>();
builder.Services.AddSingleton<TransLogWebApp.Ai.AiLog>();
builder.Services.AddScoped<TransLogWebApp.Ai.AiProviders>();
builder.Services.AddScoped<TransLogWebApp.Ai.PriceCheck>();
builder.Services.AddScoped<TransLogWebApp.Ai.IRateFetcher, TransLogWebApp.Ai.HttpRateFetcher>();
builder.Services.AddScoped<TransLogWebApp.Ai.ExchangeRates>();
builder.Services.AddScoped<TransLogWebApp.Ai.CompanyChecks>();
builder.Services.AddHostedService<TransLogWebApp.Ai.RateUpdater>();
// Part 7a3: the AI queue. Photos uploaded while the AI is on are analysed in the background, one at a time.
builder.Services.AddSingleton<TransLogWebApp.Ai.AiQueueState>();
builder.Services.AddScoped<TransLogWebApp.Ai.PhotoAnalyser>();
builder.Services.AddScoped<TransLogWebApp.Ai.PhotoJob>();
builder.Services.AddScoped<TransLogWebApp.Ai.AiQueue>();
builder.Services.AddHostedService<TransLogWebApp.Ai.AiWorker>();
// Part 8a: the event timeline.
builder.Services.AddSingleton<TransLogWebApp.Timeline.TimelineState>();
builder.Services.AddScoped<TransLogWebApp.Timeline.EventMatcher>();
builder.Services.AddScoped<TransLogWebApp.Timeline.TimelineBuilder>();
builder.Services.AddScoped<TransLogWebApp.Timeline.EventChecker>();
builder.Services.AddHostedService<TransLogWebApp.Timeline.TimelineWorker>();
// Part 8c: the timeline screens (feed and office corrections).
builder.Services.AddScoped<TransLogWebApp.Timeline.TimelineFeed>();
builder.Services.AddScoped<TransLogWebApp.Documents.DocumentLists>();
builder.Services.AddScoped<TransLogWebApp.Documents.DocumentEditor>();
builder.Services.AddScoped<TransLogWebApp.Documents.ExpenseReport>();
// Part 13a: the fuel report.
builder.Services.AddScoped<TransLogWebApp.Documents.FuelReport>();
builder.Services.AddScoped<TransLogWebApp.Timeline.TimelineEditor>();
builder.Services.AddScoped<TransLogWebApp.Timeline.TimelineMap>();

var app = builder.Build();

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error");
    app.UseHsts();
}

// Migrations, roles and the first system admin. A failure is logged and the site still starts.
try
{
    await DbInitializer.RunAsync(app.Services, app.Configuration, app.Logger);
}
catch (Exception ex)
{
    app.Logger.LogError(ex, "Startup database step failed.");
    StartupState.Error = ex.ToString();
}

// Load database-backed address settings after the database has been initialized.
try
{
    using var addressScope = app.Services.CreateScope();
    var addressDb = addressScope.ServiceProvider.GetRequiredService<AppDbContext>();
    var store = app.Services.GetRequiredService<TransLogWebApp.Places.AddressOptionsStore>();
    var protector = app.Services.GetRequiredService<Microsoft.AspNetCore.DataProtection.IDataProtectionProvider>().CreateProtector("TransLog.AddressSettings.v1");
    var current = store.CurrentValue;
    var url = await addressDb.GetSettingAsync("Address.GeoUrl"); if (!string.IsNullOrWhiteSpace(url)) current.GeoUrl = url;
    var geo = await addressDb.GetSettingAsync("Address.GeoKey"); var geoapify = await addressDb.GetSettingAsync("Address.GeoapifyKey");
    try { current.GeoKey = string.IsNullOrWhiteSpace(geo) ? "" : protector.Unprotect(geo); } catch { current.GeoKey = ""; }
    try { current.GeoapifyKey = string.IsNullOrWhiteSpace(geoapify) ? "" : protector.Unprotect(geoapify); } catch { current.GeoapifyKey = ""; }
    var nominatim = await addressDb.GetSettingAsync("Address.Nominatim"); if (nominatim is not null) current.Nominatim = !string.Equals(nominatim, "false", StringComparison.OrdinalIgnoreCase);
    store.Update(current);
}
catch (Exception ex) { app.Logger.LogError(ex, "Could not load database-backed address settings; appsettings defaults remain active."); }

app.UseHttpsRedirection();
app.UseStaticFiles();

// Ask the browser for the phone model (Chrome hides it in the user agent). Used by the login log.
app.Use(async (ctx, next) =>
{
    ctx.Response.Headers["Accept-CH"] = "Sec-CH-UA-Model";
    await next();
});

app.UseRouting();
app.UseAuthentication();
app.UseAuthorization();
app.MapRazorPages();
TransLogWebApp.Storage.PhotoFiles.Map(app);
TransLogWebApp.Pwa.DriverAppEndpoints.Map(app);
TransLogWebApp.Capture.MediaEndpoints.Map(app);
TransLogWebApp.Capture.QuickPicks.Map(app);
TransLogWebApp.Capture.VideoChunks.Map(app);
TransLogWebApp.Capture.GpsEndpoints.Map(app);
app.Run();
