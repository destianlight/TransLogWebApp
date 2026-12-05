using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;
using TransLogWebApp.Data;
using TransLogWebApp.Fleet;
using TransLogWebApp.Security;

namespace TransLogWebApp.Pages.Company.Vehicles;

/// <summary>What the Add vehicle and Edit vehicle pages let the user type.</summary>
public class VehicleForm
{
    [Required(ErrorMessage = "Enter the registration number."), StringLength(30)]
    public string RegistrationNo { get; set; } = "";

    [StringLength(30)]
    public string? FleetNo { get; set; }

    /// <summary>Null = no type chosen.</summary>
    public int? VehicleTypeId { get; set; }

    [StringLength(50)]
    public string? Make { get; set; }

    [StringLength(50)]
    public string? Model { get; set; }

    [StringLength(50)]
    public string? Variant { get; set; }

    public DateOnly? LicenceDiscExpiry { get; set; }

    public DateOnly? RoadworthyExpiry { get; set; }

    /// <summary>Null = no manager.</summary>
    public int? ManagerId { get; set; }

    public static VehicleForm From(Vehicle v) => new()
    {
        RegistrationNo = v.RegistrationNo,
        FleetNo = v.FleetNo,
        VehicleTypeId = v.VehicleTypeId,
        Make = v.Make,
        Model = v.Model,
        Variant = v.Variant,
        LicenceDiscExpiry = v.LicenceDiscExpiry,
        RoadworthyExpiry = v.RoadworthyExpiry,
        ManagerId = v.ManagerId,
    };

    /// <summary>Copies the typed values onto the vehicle. The plate must already be normalised.</summary>
    public void CopyTo(Vehicle v, string plate)
    {
        v.RegistrationNo = plate;
        v.FleetNo = Clean(FleetNo);
        v.VehicleTypeId = VehicleTypeId;
        v.Make = Clean(Make);
        v.Model = Clean(Model);
        v.Variant = Clean(Variant);
        v.LicenceDiscExpiry = LicenceDiscExpiry;
        v.RoadworthyExpiry = RoadworthyExpiry;
        v.ManagerId = ManagerId;
    }

    private static string? Clean(string? text) =>
        string.IsNullOrWhiteSpace(text) ? null : text.Trim();
}

/// <summary>A choice in the Manager box.</summary>
public record ManagerOption(int Id, string Name);

internal static class VehicleChecks
{
    /// <summary>
    /// The people who can be picked as manager: active users of the company with the Manager role,
    /// plus the truck's current manager (so a switched-off manager still shows until someone changes it).
    /// </summary>
    public static async Task<List<ManagerOption>> ManagersAsync(AppDbContext db, int companyId, int? currentManagerId)
    {
        var rows = await (from u in db.Users.AsNoTracking()
                          join ur in db.UserRoles on u.Id equals ur.UserId
                          join r in db.Roles on ur.RoleId equals r.Id
                          where u.CompanyId == companyId && r.Name == Roles.Manager && (u.IsActive || u.Id == currentManagerId)
                          orderby u.FullName
                          select new ManagerOption(u.Id, u.FullName)).ToListAsync();
        return rows;
    }

    /// <summary>Checks the registration, the type and the manager. Returns the normalised plate; errors go to the model state.</summary>
    public static async Task<string?> CheckAsync(
        Microsoft.AspNetCore.Mvc.ModelBinding.ModelStateDictionary state,
        AppDbContext db, int companyId, VehicleForm form, List<ManagerOption> managers, List<TypeOption> types, int exceptVehicleId)
    {
        var plate = Plates.Normalize(form.RegistrationNo);
        if (!string.IsNullOrWhiteSpace(form.RegistrationNo))
        {
            if (!Plates.IsValid(plate))
                state.AddModelError("Form.RegistrationNo", "Use 2 to 20 letters and digits.");
            else if (await db.Vehicles.AnyAsync(v => v.CompanyId == companyId && v.RegistrationNo == plate && v.Id != exceptVehicleId))
                state.AddModelError("Form.RegistrationNo", $"{plate} is already one of your vehicles.");
        }

        if (form.VehicleTypeId is int typeId && !types.Any(t => t.Id == typeId))
            state.AddModelError("Form.VehicleTypeId", "Choose a type from the list.");

        if (form.ManagerId is int managerId && !managers.Any(m => m.Id == managerId))
            state.AddModelError("Form.ManagerId", "Choose a manager from the list.");

        return plate;
    }
}
