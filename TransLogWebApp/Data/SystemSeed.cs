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
            new("Load", "Load", Description: "Cargo going on at a depot, farm, mine or warehouse"),
            new("Offload", "Offload", Description: "Cargo coming off at the customer or destination"),
        }),
        ("Vehicle", new Seed[]
        {
            new("Refuel", "Refuel", Description: "Diesel or AdBlue at a station or depot pump"),
            new("TrailerChange", "Trailer Change", Description: "Trailer hitched, unhitched or swapped"),
            new("VehicleChange", "Vehicle Change", Description: "Driver moves to another truck or tractor unit"),
            new("Breakdown", "Breakdown", Description: "Unplanned stop for a fault, puncture or tow"),
            new("Maintenance", "Maintenance", Description: "Planned service or repair at a workshop or yard"),
            new("Wash", "Wash", Description: "Truck or trailer washed at a wash bay"),
        }),
        ("Road & Compliance", new Seed[]
        {
            new("Weighbridge", "Weighbridge", Description: "Axle or gross weighing"),
            new("TollGate", "Toll Gate", Moment: true, Description: "Passing a toll plaza"),
            new("BorderCrossing", "Border Crossing", Description: "Border post, customs or immigration queue and clearance"),
            new("Inspection", "Inspection", Description: "Roadblock, traffic or police stop, vehicle or load check"),
        }),
        ("Incidents", new Seed[]
        {
            new("Accident", "Accident", Description: "Collision or crash involving the truck"),
            new("CargoDamage", "Cargo Damage", Moment: true, Description: "Damaged, wet or spilled cargo"),
            new("SecurityIncident", "Security Incident", Description: "Theft, hijacking, break-in or threat"),
        }),
        ("System", new Seed[]
        {
            new("Unknown", "Unknown", Description: "The analysis could not tell what happened", Locked: true),
        }),
    ];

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
    /// Gives a seeded type its starting description when it has none (types seeded before descriptions existed).
    /// Matched by Code. A description typed by the system admin is never overwritten.
    /// </summary>
    private static async Task FillMissingDescriptionsAsync(AppDbContext db)
    {
        var wanted = Plan.SelectMany(g => g.Types)
            .Where(t => t.Description is not null)
            .ToDictionary(t => t.Code, t => t.Description!);

        var empty = await db.EventTypes
            .Where(t => t.Description == null || t.Description == "")
            .ToListAsync();

        var changed = false;
        foreach (var type in empty)
        {
            if (wanted.TryGetValue(type.Code, out var description))
            {
                type.Description = description;
                changed = true;
            }
        }

        if (changed)
            await db.SaveChangesAsync();
    }
}
