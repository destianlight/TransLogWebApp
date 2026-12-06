using Microsoft.EntityFrameworkCore;

namespace TransLogWebApp.Data;

/// <summary>
/// Starting data, added only where it is missing. Settings are added one by one (a new setting in a later version
/// appears by itself). Groups and event types are added once, when both lists are empty, so a rename or a switch-off
/// by the system admin is never undone.
/// </summary>
public static class SystemSeed
{
    private record Seed(string Code, string Name, bool Moment = false, string? Description = null, bool Locked = false);

    private static readonly (string Group, Seed[] Types)[] Plan =
    [
        ("Driver & Travel", new Seed[]
        {
            new("Stop", "Stop", Description: "Generic, reason not known yet"),
            new("Depot", "Depot", Description: "Arrive at or leave base"),
            new("Rest", "Rest", Description: "Break, meal, coffee, toilet"),
            new("Sleep", "Sleep", Description: "Overnight or long rest"),
            new("Waiting", "Waiting", Description: "Queue or gate, nothing else visible"),
            new("TrafficDelay", "Traffic Delay", Moment: true, Description: "Closure, roadworks, jam"),
        }),
        ("Cargo", new Seed[]
        {
            new("Load", "Load", Description: "Cargo going onto the truck or trailer at a depot, farm, mine or warehouse. Collection note, loading bay, forklift, cargo being loaded."),
            new("Offload", "Offload", Description: "Cargo coming off at the customer or destination. Delivery note or POD, offloading bay, empty trailer after delivery."),
        }),
        ("Vehicle", new Seed[]
        {
            new("Refuel", "Refuel", Description: "Diesel or AdBlue taken at a fuel station or depot pump. Fuel slip, pump, open fuel tank or filler neck."),
            new("TrailerChange", "Trailer Change", Description: "Trailer hitched, unhitched or swapped. Coupling, landing legs, trailer numbers. Note old and new trailer if visible."),
            new("VehicleChange", "Vehicle Change", Description: "Driver moves to another truck or tractor unit. Different registration or truck from the linked one."),
            new("Breakdown", "Breakdown", Description: "Unplanned stop for a fault, puncture, overheating or tow. Flat tyre, open bonnet, warning lights, tow truck, roadside repair."),
            new("Maintenance", "Maintenance", Description: "Planned service or repair at a workshop or yard. Workshop, job card, parts or service invoice."),
            new("Wash", "Wash", Description: "Truck or trailer washed at a wash bay. Wash bay, water spray, wash receipt."),
        }),
        ("Road & Compliance", new Seed[]
        {
            new("Weighbridge", "Weighbridge", Description: "Truck weighed (axle or gross). Weighbridge ticket, scale, weighbridge site."),
            new("TollGate", "Toll Gate", Moment: true, Description: "Passing a toll plaza. Toll slip, toll booth. A moment, the truck does not stop for long."),
            new("BorderCrossing", "Border Crossing", Description: "At a border post: queue, customs, immigration or clearance. Border post signs, customs documents, long queue."),
            new("Inspection", "Inspection", Description: "Roadblock, traffic or police stop, or vehicle or load inspection. Officers, roadblock, inspection or traffic notice."),
        }),
        ("Incidents", new Seed[]
        {
            new("Accident", "Accident", Description: "Collision or crash involving the truck. Vehicle damage, other vehicles involved, police or emergency services."),
            new("CargoDamage", "Cargo Damage", Moment: true, Description: "Damaged, wet, shifted or spilled cargo, seen at any time. Photos of the damaged load or packaging."),
            new("SecurityIncident", "Security Incident", Description: "Theft, hijacking, break-in, fuel theft or a threat. Broken seals, cut tarps, missing cargo, damage from forced entry."),
        }),
        ("System", new Seed[]
        {
            new("Unknown", "Unknown", Description: "The analysis could not tell what happened", Locked: true),
        }),
    ];

    /// <summary>
    /// Part 7a2: the short descriptions given by evdesc1, replaced by the fuller AI hints. A description is only
    /// replaced while it is still exactly the short text (so one changed by the system admin is never touched).
    /// </summary>
    private static readonly Dictionary<string, string> ShortDescriptions = new(StringComparer.Ordinal)
    {
        ["Load"] = "Cargo going on at a depot, farm, mine or warehouse",
        ["Offload"] = "Cargo coming off at the customer or destination",
        ["Refuel"] = "Diesel or AdBlue at a station or depot pump",
        ["TrailerChange"] = "Trailer hitched, unhitched or swapped",
        ["VehicleChange"] = "Driver moves to another truck or tractor unit",
        ["Breakdown"] = "Unplanned stop for a fault, puncture or tow",
        ["Maintenance"] = "Planned service or repair at a workshop or yard",
        ["Wash"] = "Truck or trailer washed at a wash bay",
        ["Weighbridge"] = "Axle or gross weighing",
        ["TollGate"] = "Passing a toll plaza",
        ["BorderCrossing"] = "Border post, customs or immigration queue and clearance",
        ["Inspection"] = "Roadblock, traffic or police stop, vehicle or load check",
        ["Accident"] = "Collision or crash involving the truck",
        ["CargoDamage"] = "Damaged, wet or spilled cargo",
        ["SecurityIncident"] = "Theft, hijacking, break-in or threat",
    };

    public static async Task RunAsync(AppDbContext db)
    {
        var now = DateTime.UtcNow;

        if (!await db.SystemSettings.AnyAsync(s => s.Key == SettingKeys.DistanceCutoffMetres))
        {
            db.SystemSettings.Add(new SystemSetting
            {
                Key = SettingKeys.DistanceCutoffMetres,
                Value = SettingKeys.DefaultDistanceCutoffMetres.ToString(),
                HasOwnScreen = true,
                Description = SettingKeys.DistanceCutoffDescription,
                UpdatedAt = now,
            });
            await db.SaveChangesAsync();
        }

        if (await db.EventGroups.AnyAsync() || await db.EventTypes.AnyAsync())
        {
            await FillMissingDescriptionsAsync(db);
            return;
        }

        var typeOrder = 0;
        var groupOrder = 0;
        foreach (var (groupName, types) in Plan)
        {
            var group = new EventGroup { Name = groupName, SortOrder = ++groupOrder, IsActive = true, CreatedAt = now };
            db.EventGroups.Add(group);
            foreach (var t in types)
            {
                db.EventTypes.Add(new EventType
                {
                    Group = group,
                    Code = t.Code,
                    Name = t.Name,
                    Description = t.Description,
                    IsMoment = t.Moment,
                    IsLocked = t.Locked,
                    IsActive = true,
                    SortOrder = ++typeOrder,
                    CreatedAt = now,
                });
            }
        }
        await db.SaveChangesAsync();
    }

    /// <summary>
    /// Gives a seeded type its starting description when it has none (types seeded before descriptions existed), or
    /// when it still has the short evdesc1 text. Matched by Code. A description typed by the system admin is never
    /// overwritten.
    /// </summary>
    private static async Task FillMissingDescriptionsAsync(AppDbContext db)
    {
        var wanted = Plan.SelectMany(g => g.Types)
            .Where(t => t.Description is not null)
            .ToDictionary(t => t.Code, t => t.Description!);

        var types = await db.EventTypes.ToListAsync();

        var changed = false;
        foreach (var type in types)
        {
            if (!wanted.TryGetValue(type.Code, out var description) || type.Description == description)
                continue;
            var empty = string.IsNullOrWhiteSpace(type.Description);
            var stillShort = ShortDescriptions.TryGetValue(type.Code, out var shortText) && type.Description == shortText;
            if (empty || stillShort)
            {
                type.Description = description;
                changed = true;
            }
        }

        if (changed)
            await db.SaveChangesAsync();
    }
}
