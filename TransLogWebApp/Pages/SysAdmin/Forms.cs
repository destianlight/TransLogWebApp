using System.ComponentModel.DataAnnotations;
using TransLogWebApp.Data;
using CompanyEntity = TransLogWebApp.Data.Company;

namespace TransLogWebApp.Pages.SysAdmin;

/// <summary>The company's own details. Only the name is required.</summary>
public class CompanyForm
{
    [Required(ErrorMessage = "Enter the company name."), StringLength(150)]
    public string Name { get; set; } = "";

    [StringLength(30)]
    public string? RegistrationNo { get; set; }

    [StringLength(30)]
    public string? VatNo { get; set; }

    [EmailAddress(ErrorMessage = "Enter a valid email."), StringLength(256)]
    public string? Email { get; set; }

    [StringLength(30)]
    public string? Phone { get; set; }

    [StringLength(300)]
    public string? Address { get; set; }

    public static CompanyForm From(CompanyEntity c) => new()
    {
        Name = c.Name,
        RegistrationNo = c.RegistrationNo,
        VatNo = c.VatNo,
        Email = c.Email,
        Phone = c.Phone,
        Address = c.Address,
    };

    public void CopyTo(CompanyEntity c)
    {
        c.Name = Name.Trim();
        c.RegistrationNo = Clean(RegistrationNo);
        c.VatNo = Clean(VatNo);
        c.Email = Clean(Email);
        c.Phone = Clean(Phone);
        c.Address = Clean(Address);
    }

    private static string? Clean(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();
}

/// <summary>The Owner of a new company: all four are required (he needs a way to log in).</summary>
public class NewOwnerForm
{
    [Required(ErrorMessage = "Enter the full name."), StringLength(150)]
    public string FullName { get; set; } = "";

    [Required(ErrorMessage = "Enter the email."), EmailAddress(ErrorMessage = "Enter a valid email."), StringLength(256)]
    public string Email { get; set; } = "";

    /// <summary>Unique on the whole platform; also works as the login.</summary>
    [Required(ErrorMessage = "Enter the cell number."), StringLength(25)]
    public string Cell { get; set; } = "";

    [Required(ErrorMessage = "Enter a password."), StringLength(100, MinimumLength = 6, ErrorMessage = "Use at least 6 characters.")]
    public string Password { get; set; } = "";
}
