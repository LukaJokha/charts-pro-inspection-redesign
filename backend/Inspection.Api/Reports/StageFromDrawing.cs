using Inspection.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace Inspection.Api.Reports;

/// <summary>
/// The drawing settles a stage: what the drawing does not plan is not expected. The photo model judges a stage by what such
/// work usually includes ("no boxes or sockets yet"), so a flat whose drawing plans only cables would never be done.
/// Here a stage becomes Done when everything the drawing plans for it in the flat is seen, or, when the drawing plans
/// nothing for it there, when everything the photos show of it is installed. It only ever raises a stage to Done:
/// "not seen" can also mean "not photographed", and the drawing comparison lists those separately.
/// </summary>
public static class StageFromDrawing
{
    /// <summary>Which drawing items belong to a trade: device types, and runs (pipes, ducts, cables) of its systems.</summary>
    private static readonly Dictionary<string, (string[] Types, string[] Systems)> TradeItems = new(StringComparer.OrdinalIgnoreCase)
    {
        ["electrical"] = (["Socket", "Switch", "Light", "ElectricalPanel"], ["electrical"]),
        ["heating"] = (["Boiler", "Radiator", "TowelRail"], ["heating"]),
        ["plumbing"] = (["SanitaryFixture", "FloorDrain", "Pump"], ["water", "sewer", "storm"]),
        ["ventilation"] = (["Damper", "AcUnit"], ["ventilation", "smoke", "cooling"]),
        ["windows"] = (["Window"], []),
        ["fixtures"] = (["SanitaryFixture", "Door"], []),
    };

    private static readonly string[] Runs = ["Pipe", "Duct", "Cable"];

    public static bool Belongs(string type, string? system, IEnumerable<string> trades) => trades.Any(t =>
        TradeItems.TryGetValue(t, out var items) && (Runs.Contains(type) ? system is not null && items.Systems.Contains(system) : items.Types.Contains(type)));

    public static IReadOnlyList<string> TradesOf(string stage, IReadOnlyDictionary<string, string> mapping) =>
        mapping.TryGetValue(stage, out var t) ? t.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries) : [];

    /// <summary>The trades the whole drawing plans anything for: a drawing without electrical layers says nothing about sockets.</summary>
    public static HashSet<string> Covered(IEnumerable<(string Type, string? System)> drawingItems)
    {
        var items = drawingItems.Where(i => CheckKeys.IsCompared(i.Type)).Distinct().ToList();
        return TradeItems.Keys.Where(t => items.Any(i => Belongs(i.Type, i.System, [t]))).ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// The trades the drawing really plans: in at least a quarter of the flats that have anything planned. A few stray lines
    /// (1.7 m of cable in 3 of 44 flats) are not an electrical plan, and must not make "nothing planned here" mean "nothing to do".
    /// </summary>
    public static HashSet<string> Covered(IEnumerable<(Guid Flat, string Type, string? System)> flatItems)
    {
        var items = flatItems.Where(i => CheckKeys.IsCompared(i.Type)).Distinct().ToList();
        var flats = items.Select(i => i.Flat).Distinct().Count();
        return TradeItems.Keys.Where(t => items.Where(i => Belongs(i.Type, i.System, [t])).Select(i => i.Flat).Distinct().Count() is > 0 and var n && n * 4 >= flats)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>The trades the drawing really plans for the building's flats.</summary>
    public static async Task<HashSet<string>> CoveredAsync(AppDbContext db, Guid drawingId, CancellationToken ct) =>
        Covered((await db.ExpectedElements.AsNoTracking().Where(e => e.DrawingId == drawingId && e.FlatId != null)
            .Select(e => new { Flat = e.FlatId!.Value, e.Type, e.System }).Distinct().ToListAsync(ct)).Select(e => (e.Flat, e.Type, (string?)e.System)));

    /// <summary>A stage of the photo model, judged by all the trades it stands for.</summary>
    public static (StageStatus Status, string Reason)? Decide(string stage, StageStatus aiStatus, IReadOnlyDictionary<string, string> mapping, IReadOnlySet<string> covered,
        IReadOnlyList<ElementChecks.Planned> planned, IReadOnlyList<(Guid Id, Guid? RoomId)> photos, IReadOnlyList<ElementChecks.Seen> seen) =>
        Decide(TradesOf(stage, mapping), aiStatus, covered, planned, photos, seen);

    /// <summary>The new status and reason, or null to keep what the photos said.</summary>
    /// <param name="trades">Whose items count: a stage's trades, or one package's trade (never a neighbour's radiators for plumbing).</param>
    /// <param name="aiStatus">What the photo model said (merged over the visit's photos).</param>
    /// <param name="covered">The trades the whole drawing plans anything for (<see cref="Covered"/>). The drawing only settles
    /// trades it covers: "nothing planned here" means nothing to do only when the drawing shows that kind of work at all.</param>
    /// <param name="planned">The flat's planned items.</param>
    /// <param name="photos">The visit's analysed photos inside the flat, with their room.</param>
    /// <param name="seen">What the photos show.</param>
    public static (StageStatus Status, string Reason)? Decide(IReadOnlyList<string> trades, StageStatus aiStatus, IReadOnlySet<string> covered,
        IReadOnlyList<ElementChecks.Planned> planned, IReadOnlyList<(Guid Id, Guid? RoomId)> photos, IReadOnlyList<ElementChecks.Seen> seen)
    {
        if (aiStatus == StageStatus.Done || photos.Count == 0) return null;
        var known = trades.Where(TradeItems.ContainsKey).ToList();
        if (known.Count == 0 || !known.All(covered.Contains)) return null;

        var mine = planned.Where(p => CheckKeys.IsCompared(p.Type) && Belongs(p.Type, p.System, known)).ToList();
        if (mine.Count > 0)
        {
            // Every planned item of this stage, due or not, compared with the photos.
            var keys = mine.Select(p => CheckKeys.Of(p.System, p.Type, p.Unit)).ToHashSet();
            var lines = ElementChecks.Compare(mine, photos, seen, keys);
            if (lines.Count == 0 || lines.Any(l => l.Status != CheckStatus.Present)) return null;
            var what = lines.Select(l => CheckKeys.Label(l.System, l.Type, l.Unit)).Distinct().Order().ToList();
            return (StageStatus.Done, $"Everything the drawing plans for this stage is seen: {string.Join(", ", what)}.");
        }

        // Nothing planned for it here: what the photos show of it is all there is to judge.
        if (aiStatus != StageStatus.InProgress) return null;
        var shown = seen.Where(s => photos.Any(p => p.Id == s.PhotoId) && Belongs(s.Type, s.System, known)).ToList();
        // Runs left with loose ends (cables for lamps and sockets) are first fix done; a device must be fitted.
        if (shown.Count == 0 || shown.Any(s => Runs.Contains(s.Type) ? s.Installed == InstalledState.Loose : s.Installed != InstalledState.Installed)) return null;
        var labels = shown.Select(s => CheckKeys.Label(s.System ?? "", s.Type, Runs.Contains(s.Type) ? "m" : "pcs")).Distinct().Order().ToList();
        return (StageStatus.Done, $"The drawing plans nothing more for this stage in this flat, and what the photos show is installed: {string.Join(", ", labels)}.");
    }
}
