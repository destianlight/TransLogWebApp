using System.ComponentModel.DataAnnotations;
using TransLogWebApp.Data;
using TransLogWebApp.Fleet;
using Microsoft.EntityFrameworkCore;

namespace TransLogWebApp.Pages.Company.Trailers;

/// <summary>What the Add trailer and Edit trailer pages let the user type.</summary>
public class TrailerForm
{
    [Required(ErrorMessage = "Enter the registration number."), StringLength(30)]
    public string RegistrationNo { get; set; } = "";

    [StringLength(30)]
    public string? FleetNo { get; set; }

    /// <summary>Null = no type chosen.</summary>
    public int? TrailerTypeId { get; set; }

    [StringLength(50)]
    public string? Make { get; set; }

    [StringLength(50)]
    public string? Model { get; set; }

    public DateOnly? LicenceDiscExpiry { get; set; }

    public DateOnly? RoadworthyExpiry { get; set; }

    public static TrailerForm From(Trailer t) => new()
    {
        RegistrationNo = t.RegistrationNo,
        FleetNo = t.FleetNo,
        TrailerTypeId = t.TrailerTypeId,
        Make = t.Make,
        Model = t.Model,
        LicenceDiscExpiry = t.LicenceDiscExpiry,
        RoadworthyExpiry = t.RoadworthyExpiry,
    };

    /// <summary>Copies the typed values onto the trailer. The plate must already be normalised.</summary>
    public void CopyTo(Trailer t, string plate)
    {
        t.RegistrationNo = plate;
        t.FleetNo = Clean(FleetNo);
        t.TrailerTypeId = TrailerTypeId;
        t.Make = Clean(Make);
        t.Model = Clean(Model);
        t.LicenceDiscExpiry = LicenceDiscExpiry;
        t.RoadworthyExpiry = RoadworthyExpiry;
    }

    private static string? Clean(string? text) =>
        string.IsNullOrWhiteSpace(text) ? null : text.Trim();
}

internal static class TrailerChecks
{
    /// <summary>Checks the registration and the type. Returns the normalised plate; errors go to the model state.</summary>
    public static async Task<string?> CheckAsync(
        Microsoft.AspNetCore.Mvc.ModelBinding.ModelStateDictionary state,
        AppDbContext db, int companyId, TrailerForm form, List<TypeOption> types, int exceptTrailerId)
    {
        var plate = Plates.Normalize(form.RegistrationNo);
        if (!string.IsNullOrWhiteSpace(form.RegistrationNo))
        {
            if (!Plates.IsValid(plate))
                state.AddModelError("Form.RegistrationNo", "Use 2 to 20 letters and digits.");
            else if (await db.Trailers.AnyAsync(t => t.CompanyId == companyId && t.RegistrationNo == plate && t.Id != exceptTrailerId))
                state.AddModelError("Form.RegistrationNo", $"{plate} is already one of your trailers.");
        }

        if (form.TrailerTypeId is int typeId && !types.Any(t => t.Id == typeId))
            state.AddModelError("Form.TrailerTypeId", "Choose a type from the list.");

        return plate;
    }
}
