using System.ComponentModel.DataAnnotations;

namespace TransLogWebApp.Data;

/// <summary>
/// Part 11a: one expense category (Diesel, Tyres, Meals ...). One flat, global list kept by TransLog (system admin), used
/// for the category on a General Receipt and for the line categories on every document type whose definition says
/// "categories": "expense". Group is only a label for roll-up reports (Fuel, Vehicle, Driver, Road, Other).
/// Documents keep the category as text, so a rename also renames it on the documents. Never deleted, only switched off.
/// </summary>
public class ExpenseCategory
{
    public const int MaxName = 60;
    public const int MaxGroup = 60;

    public int Id { get; set; }

    [MaxLength(MaxName)]
    public string Name { get; set; } = "";

    [MaxLength(MaxGroup)]
    public string Group { get; set; } = "";

    /// <summary>Lowest first, across all groups (the order the AI and the lists see).</summary>
    public int SortOrder { get; set; }

    public bool IsActive { get; set; } = true;

    /// <summary>UTC.</summary>
    public DateTime UpdatedAt { get; set; }

    public int? UpdatedById { get; set; }
}
