using System.Globalization;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.EntityFrameworkCore;
using TransLogWebApp.Data;
using TransLogWebApp.Security;
using TransLogWebApp.Timeline;

namespace TransLogWebApp.Fleet;

public enum LinkResult
{
    Linked,
    AlreadyLinked,

    /// <summary>The vehicle is linked to another driver and the caller has not confirmed the take-over.</summary>
    TakenByOther,

    NotFound,

    /// <summary>The driver or the vehicle is switched off.</summary>
    Inactive,
}

public record LinkOutcome(LinkResult Result, string? OtherDriver = null, DateTime? Since = null);

/// <summary>A driver's open link, for the pages.</summary>
public record CurrentLinkInfo(string Vehicle, DateTime Since);

/// <summary>A vehicle's open link, for the pages.</summary>
public record HolderInfo(int DriverId, string DriverName, DateTime Since);

/// <summary>
/// Links drivers (users with the Driver role) to vehicles. Every change is a history row: a link is closed (UnlinkedAt)
/// and never deleted. Every method takes the company id of the signed-in user, so ids from another company are "not found".
/// </summary>
public class LinkService(AppDbContext db)
{
    /// <summary>
    /// Links the driver to the vehicle. The driver's old link is closed. A vehicle that another driver has is only
    /// taken over when <paramref name="takeOver"/> is true; the other driver's link is then closed too.
    /// </summary>
    public async Task<LinkOutcome> LinkAsync(int companyId, int driverId, int vehicleId, LinkSource by, int? actorId, bool takeOver)
    {
        var driver = await (from u in db.Users.AsNoTracking()
                            join ur in db.UserRoles on u.Id equals ur.UserId
                            join r in db.Roles on ur.RoleId equals r.Id
                            where u.Id == driverId && u.CompanyId == companyId && r.Name == Roles.Driver
                            select new { u.Id, u.IsActive }).FirstOrDefaultAsync();
        var vehicle = await db.Vehicles.AsNoTracking()
            .Where(v => v.Id == vehicleId && v.CompanyId == companyId)
            .Select(v => new { v.Id, v.IsActive })
            .FirstOrDefaultAsync();
        if (driver is null || vehicle is null)
            return new LinkOutcome(LinkResult.NotFound);
        if (!driver.IsActive || !vehicle.IsActive)
            return new LinkOutcome(LinkResult.Inactive);

        var mine = await db.DriverVehicleLinks.FirstOrDefaultAsync(l => l.DriverId == driverId && l.UnlinkedAt == null);
        if (mine is not null && mine.VehicleId == vehicleId)
            return new LinkOutcome(LinkResult.AlreadyLinked);

        var theirs = await db.DriverVehicleLinks
            .Include(l => l.Driver)
            .FirstOrDefaultAsync(l => l.VehicleId == vehicleId && l.UnlinkedAt == null);
        if (theirs is not null && !takeOver)
            return new LinkOutcome(LinkResult.TakenByOther, theirs.Driver?.FullName, theirs.LinkedAt);

        // Close first, then open: two saves in one transaction, because the database allows only one open
        // link per driver and per vehicle.
        await using var tx = await db.Database.BeginTransactionAsync();
        var now = DateTime.UtcNow;

        if (mine is not null)
        {
            mine.UnlinkedAt = now;
            mine.UnlinkedByUserId = actorId;
        }
        if (theirs is not null)
        {
            theirs.UnlinkedAt = now;
            theirs.UnlinkedByUserId = actorId;
        }
        await db.SaveChangesAsync();

        db.DriverVehicleLinks.Add(new DriverVehicleLink
        {
            CompanyId = companyId,
            DriverId = driverId,
            VehicleId = vehicleId,
            LinkedAt = now,
            LinkedBy = by,
            LinkedByUserId = actorId,
        });
        await db.SaveChangesAsync();

        // Part 8a: the change goes on the timeline as markers (the old vehicle loses its driver, the new one gets him).
        var newName = await Markers.VehicleNameAsync(db, vehicleId);
        if (mine is not null)
        {
            var oldName = await Markers.VehicleNameAsync(db, mine.VehicleId);
            await Markers.AddAsync(db, companyId, mine.VehicleId, driverId, MarkerType.VehicleOff,
                $"Driver left {oldName} for {newName}, {Markers.By(by)}.",
                new { driverId, toVehicleId = vehicleId, by = by.ToString() }, by, actorId, now);
        }
        var was = mine is null ? "" : $" (was on {await Markers.VehicleNameAsync(db, mine.VehicleId)})";
        await Markers.AddAsync(db, companyId, vehicleId, driverId, MarkerType.VehicleOn,
            $"Driver linked to {newName}{was}, {Markers.By(by)}.",
            new { driverId, fromVehicleId = mine?.VehicleId, previousDriverId = theirs?.DriverId, by = by.ToString() }, by, actorId, now);
        await db.SaveChangesAsync();
        await tx.CommitAsync();

        return new LinkOutcome(LinkResult.Linked);
    }

    /// <summary>Closes the driver's open link. False when there was none.</summary>
    public async Task<bool> UnlinkDriverAsync(int companyId, int driverId, int? actorId, LinkSource by = LinkSource.Company) =>
        await CloseAsync(await db.DriverVehicleLinks.FirstOrDefaultAsync(l => l.CompanyId == companyId && l.DriverId == driverId && l.UnlinkedAt == null), actorId, by);

    /// <summary>Closes the vehicle's open link. False when there was none.</summary>
    public async Task<bool> UnlinkVehicleAsync(int companyId, int vehicleId, int? actorId, LinkSource by = LinkSource.Company) =>
        await CloseAsync(await db.DriverVehicleLinks.FirstOrDefaultAsync(l => l.CompanyId == companyId && l.VehicleId == vehicleId && l.UnlinkedAt == null), actorId, by);

    private async Task<bool> CloseAsync(DriverVehicleLink? link, int? actorId, LinkSource by)
    {
        if (link is null)
            return false;
        var now = DateTime.UtcNow;
        link.UnlinkedAt = now;
        link.UnlinkedByUserId = actorId;

        // Part 8a: the vehicle loses its driver on the timeline. Saved together with the link.
        await Markers.AddAsync(db, link.CompanyId, link.VehicleId, link.DriverId, MarkerType.VehicleOff,
            $"Driver unlinked from {await Markers.VehicleNameAsync(db, link.VehicleId)}, {Markers.By(by)}.",
            new { driverId = link.DriverId, toVehicleId = (int?)null, by = by.ToString() }, by, actorId, now);
        await db.SaveChangesAsync();
        return true;
    }

    /// <summary>The driver's open link, or null.</summary>
    public async Task<CurrentLinkInfo?> CurrentAsync(int driverId)
    {
        var open = await db.DriverVehicleLinks.AsNoTracking()
            .Where(l => l.DriverId == driverId && l.UnlinkedAt == null)
            .Select(l => new { l.Vehicle!.RegistrationNo, l.LinkedAt })
            .FirstOrDefaultAsync();
        return open is null ? null : new CurrentLinkInfo(open.RegistrationNo, open.LinkedAt);
    }

    /// <summary>The driver who has the vehicle now, or null.</summary>
    public async Task<HolderInfo?> HolderAsync(int vehicleId)
    {
        var open = await db.DriverVehicleLinks.AsNoTracking()
            .Where(l => l.VehicleId == vehicleId && l.UnlinkedAt == null)
            .Select(l => new { l.DriverId, l.Driver!.FullName, l.LinkedAt })
            .FirstOrDefaultAsync();
        return open is null ? null : new HolderInfo(open.DriverId, open.FullName, open.LinkedAt);
    }

    /// <summary>Active vehicles for a pick list; a vehicle another driver has says so.</summary>
    public async Task<List<SelectListItem>> VehicleChoicesAsync(int companyId)
    {
        var taken = await db.DriverVehicleLinks.AsNoTracking()
            .Where(l => l.CompanyId == companyId && l.UnlinkedAt == null)
            .Select(l => new { l.VehicleId, Name = l.Driver!.FullName })
            .ToListAsync();
        var vehicles = await db.Vehicles.AsNoTracking()
            .Where(v => v.CompanyId == companyId && v.IsActive)
            .OrderBy(v => v.RegistrationNo)
            .ToListAsync();

        return vehicles.Select(v =>
        {
            var label = v.RegistrationNo;
            if (!string.IsNullOrEmpty(v.FleetNo))
                label += $" ({v.FleetNo})";
            var holder = taken.FirstOrDefault(t => t.VehicleId == v.Id);
            if (holder is not null)
                label += $" - with {holder.Name}";
            return new SelectListItem(label, v.Id.ToString(CultureInfo.InvariantCulture));
        }).ToList();
    }

    /// <summary>Active drivers for a pick list; a driver who already has a vehicle says so.</summary>
    public async Task<List<SelectListItem>> DriverChoicesAsync(int companyId)
    {
        var drivers = await (from u in db.Users.AsNoTracking()
                             join ur in db.UserRoles on u.Id equals ur.UserId
                             join r in db.Roles on ur.RoleId equals r.Id
                             where u.CompanyId == companyId && r.Name == Roles.Driver && u.IsActive
                             orderby u.FullName
                             select new { u.Id, u.FullName }).ToListAsync();
        var on = await db.DriverVehicleLinks.AsNoTracking()
            .Where(l => l.CompanyId == companyId && l.UnlinkedAt == null)
            .Select(l => new { l.DriverId, l.Vehicle!.RegistrationNo })
            .ToListAsync();

        return drivers.Select(d =>
        {
            var label = d.FullName;
            var has = on.FirstOrDefault(o => o.DriverId == d.Id);
            if (has is not null)
                label += $" - on {has.RegistrationNo}";
            return new SelectListItem(label, d.Id.ToString(CultureInfo.InvariantCulture));
        }).ToList();
    }
}
