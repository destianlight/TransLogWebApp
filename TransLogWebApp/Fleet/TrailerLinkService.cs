using System.Globalization;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.EntityFrameworkCore;
using TransLogWebApp.Data;
using TransLogWebApp.Timeline;

namespace TransLogWebApp.Fleet;

/// <summary>A choice in a Type box. A switched-off type that is still on the item shows "(off)".</summary>
public record TypeOption(int Id, string Name);

/// <summary>The lists behind the Type boxes. Switched-off types are only offered when the item already has them.</summary>
public static class TypeChoices
{
    public static async Task<List<TypeOption>> VehicleTypesAsync(AppDbContext db, int? currentId) =>
        await db.VehicleTypes.AsNoTracking()
            .Where(t => t.IsActive || t.Id == currentId)
            .OrderBy(t => t.Name)
            .Select(t => new TypeOption(t.Id, t.IsActive ? t.Name : t.Name + " (off)"))
            .ToListAsync();

    public static async Task<List<TypeOption>> TrailerTypesAsync(AppDbContext db, int? currentId) =>
        await db.TrailerTypes.AsNoTracking()
            .Where(t => t.IsActive || t.Id == currentId)
            .OrderBy(t => t.Name)
            .Select(t => new TypeOption(t.Id, t.IsActive ? t.Name : t.Name + " (off)"))
            .ToListAsync();
}

public enum TrailerLinkResult
{
    Linked,
    AlreadyLinked,

    /// <summary>The trailer is hitched to another vehicle and the caller has not confirmed moving it.</summary>
    TakenByOther,

    NotFound,

    /// <summary>The vehicle or the trailer is switched off.</summary>
    Inactive,
}

public record TrailerLinkOutcome(TrailerLinkResult Result, string? OtherVehicle = null, DateTime? Since = null);

/// <summary>A vehicle's open trailer link, for the pages.</summary>
public record TrailerOnVehicle(int TrailerId, string Trailer, DateTime Since);

/// <summary>A trailer's open link, for the pages.</summary>
public record TrailerHolder(int VehicleId, string Vehicle, DateTime Since);

/// <summary>
/// Hitches trailers to vehicles. One trailer at a time per vehicle, and a trailer is behind one vehicle at a time.
/// Every change is a history row: a link is closed (UnlinkedAt) and never deleted. Every method takes the company id
/// of the signed-in user, so ids from another company are "not found".
/// </summary>
public class TrailerLinkService(AppDbContext db)
{
    /// <summary>
    /// Hitches the trailer to the vehicle. The vehicle's old trailer is unhitched. A trailer that is behind another vehicle
    /// is only moved when <paramref name="takeOver"/> is true; its old link is then closed too.
    /// </summary>
    public async Task<TrailerLinkOutcome> LinkAsync(int companyId, int vehicleId, int trailerId, LinkSource by, int? actorId, bool takeOver)
    {
        var vehicle = await db.Vehicles.AsNoTracking()
            .Where(v => v.Id == vehicleId && v.CompanyId == companyId)
            .Select(v => new { v.Id, v.IsActive })
            .FirstOrDefaultAsync();
        var trailer = await db.Trailers.AsNoTracking()
            .Where(t => t.Id == trailerId && t.CompanyId == companyId)
            .Select(t => new { t.Id, t.IsActive })
            .FirstOrDefaultAsync();
        if (vehicle is null || trailer is null)
            return new TrailerLinkOutcome(TrailerLinkResult.NotFound);
        if (!vehicle.IsActive || !trailer.IsActive)
            return new TrailerLinkOutcome(TrailerLinkResult.Inactive);

        var mine = await db.VehicleTrailerLinks
            .FirstOrDefaultAsync(l => l.CompanyId == companyId && l.VehicleId == vehicleId && l.UnlinkedAt == null);
        if (mine is not null && mine.TrailerId == trailerId)
            return new TrailerLinkOutcome(TrailerLinkResult.AlreadyLinked);

        var theirs = await db.VehicleTrailerLinks
            .Include(l => l.Vehicle)
            .FirstOrDefaultAsync(l => l.CompanyId == companyId && l.TrailerId == trailerId && l.UnlinkedAt == null);
        if (theirs is not null && !takeOver)
            return new TrailerLinkOutcome(TrailerLinkResult.TakenByOther, theirs.Vehicle?.RegistrationNo, theirs.LinkedAt);

        // Close first, then open: two saves in one transaction, because the database allows only one open
        // link per vehicle and per trailer.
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

        db.VehicleTrailerLinks.Add(new VehicleTrailerLink
        {
            CompanyId = companyId,
            VehicleId = vehicleId,
            TrailerId = trailerId,
            LinkedAt = now,
            LinkedBy = by,
            LinkedByUserId = actorId,
        });
        await db.SaveChangesAsync();

        // Part 8a: a Trailer Change marker on this vehicle, and on the vehicle the trailer was taken from.
        var trailerName = await Markers.TrailerNameAsync(db, trailerId);
        var vehicleName = await Markers.VehicleNameAsync(db, vehicleId);
        var swapped = mine is null ? "" : $" (unhitched {await Markers.TrailerNameAsync(db, mine.TrailerId)})";
        await Markers.AddAsync(db, companyId, vehicleId, null, MarkerType.TrailerChange,
            $"Trailer {trailerName} hitched to {vehicleName}{swapped}, {Markers.By(by)}.",
            new { fromTrailerId = mine?.TrailerId, toTrailerId = (int?)trailerId, by = by.ToString() }, by, actorId, now);
        if (theirs is not null)
        {
            await Markers.AddAsync(db, companyId, theirs.VehicleId, null, MarkerType.TrailerChange,
                $"Trailer {trailerName} moved to {vehicleName}, {Markers.By(by)}.",
                new { fromTrailerId = (int?)trailerId, toTrailerId = (int?)null, movedToVehicleId = vehicleId, by = by.ToString() }, by, actorId, now);
        }
        await db.SaveChangesAsync();
        await tx.CommitAsync();

        return new TrailerLinkOutcome(TrailerLinkResult.Linked);
    }

    /// <summary>Closes the vehicle's open trailer link. False when there was none.</summary>
    public async Task<bool> UnlinkVehicleAsync(int companyId, int vehicleId, int? actorId, LinkSource by = LinkSource.Company) =>
        await CloseAsync(await db.VehicleTrailerLinks.FirstOrDefaultAsync(l => l.CompanyId == companyId && l.VehicleId == vehicleId && l.UnlinkedAt == null), actorId, by);

    /// <summary>Closes the trailer's open link. False when there was none.</summary>
    public async Task<bool> UnlinkTrailerAsync(int companyId, int trailerId, int? actorId, LinkSource by = LinkSource.Company) =>
        await CloseAsync(await db.VehicleTrailerLinks.FirstOrDefaultAsync(l => l.CompanyId == companyId && l.TrailerId == trailerId && l.UnlinkedAt == null), actorId, by);

    private async Task<bool> CloseAsync(VehicleTrailerLink? link, int? actorId, LinkSource by)
    {
        if (link is null)
            return false;
        var now = DateTime.UtcNow;
        link.UnlinkedAt = now;
        link.UnlinkedByUserId = actorId;

        // Part 8a: unhitching is a Trailer Change on the timeline. Saved together with the link.
        await Markers.AddAsync(db, link.CompanyId, link.VehicleId, null, MarkerType.TrailerChange,
            $"Trailer {await Markers.TrailerNameAsync(db, link.TrailerId)} unhitched from {await Markers.VehicleNameAsync(db, link.VehicleId)}, {Markers.By(by)}.",
            new { fromTrailerId = (int?)link.TrailerId, toTrailerId = (int?)null, by = by.ToString() }, by, actorId, now);
        await db.SaveChangesAsync();
        return true;
    }

    /// <summary>The trailer behind the vehicle now, or null.</summary>
    public async Task<TrailerOnVehicle?> CurrentForVehicleAsync(int vehicleId)
    {
        var open = await db.VehicleTrailerLinks.AsNoTracking()
            .Where(l => l.VehicleId == vehicleId && l.UnlinkedAt == null)
            .Select(l => new { l.TrailerId, l.Trailer!.RegistrationNo, l.LinkedAt })
            .FirstOrDefaultAsync();
        return open is null ? null : new TrailerOnVehicle(open.TrailerId, open.RegistrationNo, open.LinkedAt);
    }

    /// <summary>The vehicle the trailer is behind now, or null.</summary>
    public async Task<TrailerHolder?> HolderAsync(int trailerId)
    {
        var open = await db.VehicleTrailerLinks.AsNoTracking()
            .Where(l => l.TrailerId == trailerId && l.UnlinkedAt == null)
            .Select(l => new { l.VehicleId, l.Vehicle!.RegistrationNo, l.LinkedAt })
            .FirstOrDefaultAsync();
        return open is null ? null : new TrailerHolder(open.VehicleId, open.RegistrationNo, open.LinkedAt);
    }

    /// <summary>Active trailers for a pick list; a trailer that is behind a vehicle says so.</summary>
    public async Task<List<SelectListItem>> TrailerChoicesAsync(int companyId)
    {
        var taken = await db.VehicleTrailerLinks.AsNoTracking()
            .Where(l => l.CompanyId == companyId && l.UnlinkedAt == null)
            .Select(l => new { l.TrailerId, Vehicle = l.Vehicle!.RegistrationNo })
            .ToListAsync();
        var trailers = await db.Trailers.AsNoTracking()
            .Where(t => t.CompanyId == companyId && t.IsActive)
            .OrderBy(t => t.RegistrationNo)
            .ToListAsync();

        return trailers.Select(t =>
        {
            var label = t.RegistrationNo;
            if (!string.IsNullOrEmpty(t.FleetNo))
                label += $" ({t.FleetNo})";
            var holder = taken.FirstOrDefault(x => x.TrailerId == t.Id);
            if (holder is not null)
                label += $" - on {holder.Vehicle}";
            return new SelectListItem(label, t.Id.ToString(CultureInfo.InvariantCulture));
        }).ToList();
    }

    /// <summary>Active vehicles for a pick list; a vehicle that already pulls a trailer says so.</summary>
    public async Task<List<SelectListItem>> VehicleChoicesAsync(int companyId)
    {
        var taken = await db.VehicleTrailerLinks.AsNoTracking()
            .Where(l => l.CompanyId == companyId && l.UnlinkedAt == null)
            .Select(l => new { l.VehicleId, Trailer = l.Trailer!.RegistrationNo })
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
            var has = taken.FirstOrDefault(x => x.VehicleId == v.Id);
            if (has is not null)
                label += $" - has {has.Trailer}";
            return new SelectListItem(label, v.Id.ToString(CultureInfo.InvariantCulture));
        }).ToList();
    }
}
