using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using TransLogWebApp.Security;

namespace TransLogWebApp.Data;

/// <summary>
/// Runs at startup: applies database migrations, makes sure the roles exist, adds the starting settings, event groups and
/// event types where they are missing, and creates the first system admin from the server settings SysAdmin:Email and
/// SysAdmin:Password when there is none yet. After that the settings are ignored.
/// </summary>
public static class DbInitializer
{
    public static async Task RunAsync(IServiceProvider services, IConfiguration config, ILogger logger)
    {
        if (string.IsNullOrWhiteSpace(config.GetConnectionString("Default")))
        {
            logger.LogWarning("ConnectionStrings:Default is not set: starting without a database.");
            return;
        }

        using var scope = services.CreateScope();
        var sp = scope.ServiceProvider;

        var db = sp.GetRequiredService<AppDbContext>();
        if ((await db.Database.GetPendingMigrationsAsync()).Any())
            await db.Database.MigrateAsync();

        // Part 10a: every document has its own photo as its cover in DocumentMedia (documents from before part 10a).
        var added = await db.Database.ExecuteSqlRawAsync(
            "INSERT INTO DocumentMedia (DocumentId, MediaId, Seq, Role, AddedBy, AddedAt) " +
            "SELECT d.Id, d.MediaId, 0, 0, 0, d.CreatedAt FROM Documents d " +
            "WHERE NOT EXISTS (SELECT 1 FROM DocumentMedia l WHERE l.DocumentId = d.Id AND l.MediaId = d.MediaId)");
        if (added > 0)
            logger.LogInformation("Part 10a: {Count} documents got their photo as cover.", added);

        // Part 11a1: events the office confirmed count as all correct, so checks still open on them are marked done
        // (Office 1 = Done; Status 1 = Met). Safe to run on every start: it only touches open checks of confirmed events.
        var marked = await db.Database.ExecuteSqlRawAsync(
            "UPDATE c SET c.Office = 1, c.OfficeNote = 'Confirmed', c.OfficeByUserId = e.ConfirmedByUserId, c.OfficeAt = e.ConfirmedAt " +
            "FROM EventChecks c JOIN Events e ON e.Id = c.EventId " +
            "WHERE e.ConfirmedAt IS NOT NULL AND c.Office = 0 AND c.Status <> 1");
        if (marked > 0)
        {
            await db.Database.ExecuteSqlRawAsync(
                "UPDATE e SET e.ChecksMissing = (SELECT COUNT(*) FROM EventChecks c WHERE c.EventId = e.Id AND c.Office = 0 AND c.Status IN (2, 3)) " +
                "FROM Events e WHERE e.ConfirmedAt IS NOT NULL");
            logger.LogInformation("Part 11a1: {Count} open checks on confirmed events marked done.", marked);
        }

        // Part 10d: fingerprints of the photos already here, so they cannot be sent again.
        await TransLogWebApp.Capture.PhotoHash.BackfillAsync(db, sp.GetRequiredService<TransLogWebApp.Capture.MediaStorage>(), logger);

        var roles = sp.GetRequiredService<RoleManager<AppRole>>();
        foreach (var name in Roles.All)
        {
            if (!await roles.RoleExistsAsync(name))
                await roles.CreateAsync(new AppRole(name));
        }

        // Starting settings, event groups and event types. This must run before the system admin check below, which returns early.
        await SystemSeed.RunAsync(db);

        // Part 7a1: the DeepSeek provider, its starting price and the rate settings.
        await TransLogWebApp.Ai.AiSeeds.RunAsync(db);

        // Part 7a2: the starting prompts and the 7 first-release document types.
        await TransLogWebApp.Ai.AiPromptSeeds.RunAsync(db, logger);

        // Part 11a: the expense category list (and the Fuel Slip and General Receipt switched to it), then kept in memory.
        await TransLogWebApp.Ai.ExpenseCategoryList.SeedAsync(db, logger);

        var users = sp.GetRequiredService<UserManager<AppUser>>();
        if ((await users.GetUsersInRoleAsync(Roles.SysAdmin)).Count > 0)
            return;

        var email = config["SysAdmin:Email"]?.Trim();
        var password = config["SysAdmin:Password"];
        if (string.IsNullOrWhiteSpace(email) || string.IsNullOrEmpty(password))
        {
            logger.LogWarning("There is no system admin yet and SysAdmin:Email / SysAdmin:Password are not set.");
            return;
        }

        var admin = new AppUser { FullName = "System admin", IsActive = true, CreatedAt = DateTime.UtcNow };
        Logins.Apply(admin, email, null);
        var created = await users.CreateAsync(admin, password);
        if (!created.Succeeded)
        {
            logger.LogError("Could not create the first system admin: {Errors}",
                string.Join("; ", created.Errors.Select(e => e.Description)));
            return;
        }
        await users.AddToRoleAsync(admin, Roles.SysAdmin);
        logger.LogInformation("First system admin created ({Email}).", email);
    }
}
