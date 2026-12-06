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
            new("Load", "Load"),
            new("Offload", "Offload"),
        }),
        ("Vehicle", new Seed[]
        {
            new("Refuel", "Refuel"),
            new("TrailerChange", "Trailer Change"),
            new("VehicleChange", "Vehicle Change"),
            new("Breakdown", "Breakdown"),
            new("Maintenance", "Maintenance"),
            new("Wash", "Wash"),
        }),
        ("Road & Compliance", new Seed[]
        {
            new("Weighbridge", "Weighbridge"),
            new("TollGate", "Toll Gate", Moment: true),
            new("BorderCrossing", "Border Crossing"),
            new("Inspection", "Inspection"),
        }),
        ("Incidents", new Seed[]
        {
            new("Accident", "Accident"),
            new("CargoDamage", "Cargo Damage", Moment: true),
            new("SecurityIncident", "Security Incident"),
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
            return;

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
}
