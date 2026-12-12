using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.RazorPages;
using TransLogWebApp.Ai;
using TransLogWebApp.Data;
using TransLogWebApp.Places;
using TransLogWebApp.Timeline;

namespace TransLogWebApp.Pages.SysAdmin;

/// <summary>
/// Part 12a: the POI heat map. Every place where confirmed events happened (all companies), one circle per grid cell of
/// about 200 m: bigger = more events, colour = the busiest type's group. Read only: it is counted from the events each
/// time, so there is nothing to recount.
/// </summary>
public class PlacesModel(AppDbContext db) : PageModel
{
    /// <summary>Rows in the table under the map.</summary>
    public const int TableRows = 50;

    public List<HeatSpot> Spots { get; private set; } = [];

    public int Events { get; private set; }

    public bool Capped { get; private set; }

    public int Radius { get; private set; }

    public int MinSamples { get; private set; }

    public double StrongShare { get; private set; }

    public async Task OnGetAsync(CancellationToken ct)
    {
        (Radius, MinSamples, StrongShare) = await PlaceHeat.SettingsAsync(db);
        (Spots, Events, Capped) = await PlaceHeat.MapAsync(db, ct);
    }

    public static string Breakdown(HeatSpot s) =>
        PlaceHeat.Breakdown(new HeatAnswer(s.Total, 0, s.Types, true));

    /// <summary>The spots for places-map.js.</summary>
    public string MapJson() => JsonSerializer.Serialize(Spots.Select(s => new
    {
        lat = Math.Round(s.Lat, 6),
        lng = Math.Round(s.Lng, 6),
        n = s.Total,
        top = s.Types.FirstOrDefault()?.Name ?? "",
        colour = TimelineText.GroupColour(s.Types.FirstOrDefault()?.GroupId ?? 0),
        text = Breakdown(s),
        last = Sast.FromUtc(s.LastAt).ToString("d MMM yyyy", CultureInfo.InvariantCulture),
    }));
}
