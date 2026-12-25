using Inspection.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace Inspection.Api.Reports;

/// <summary>
/// Which work packages have anything to do in a flat. "Sockets" for the whole building is nothing for a flat where the drawing
/// has no socket: there it would stay "not checked" for good, and the flat could never be finished.
/// </summary>
/// <param name="keys">What each package delivers, over the whole drawing (<see cref="ScheduleRules.KeysOf"/>).</param>
/// <param name="planned">The check keys the drawing plans in each flat.</param>
public sealed class WorkInFlats(ScheduleService.PackageSet set, IReadOnlyDictionary<Guid, HashSet<string>> keys, IReadOnlyDictionary<Guid, HashSet<string>> planned)
{
    private readonly Dictionary<Guid, HashSet<Guid>> flatsOf = set.Packages.ToDictionary(p => p.Id, p => planned.Where(f => f.Value.Overlaps(keys[p.Id])).Select(f => f.Key).ToHashSet());

    public static async Task<WorkInFlats> LoadAsync(AppDbContext db, ScheduleService schedule, ScheduleService.PackageSet set, Guid? drawingId, CancellationToken ct)
    {
        var items = drawingId is null ? [] : (await db.ExpectedElements.AsNoTracking().Where(e => e.DrawingId == drawingId && e.FlatId != null)
                .Select(e => new { Flat = e.FlatId!.Value, e.System, e.Type, e.Unit }).Distinct().ToListAsync(ct))
            .Where(e => CheckKeys.IsCompared(e.Type)).Select(e => (e.Flat, Key: CheckKeys.Of(e.System, e.Type, e.Unit))).ToList();
        return new(set, await schedule.KeysAsync(set, drawingId, items.Select(i => i.Key).Distinct(), ct),
            items.GroupBy(i => i.Flat).ToDictionary(g => g.Key, g => g.Select(i => i.Key).ToHashSet()));
    }

    /// <summary>
    /// The package covers the flat and has work there. It is left out only when the drawing really plans its items (in at least a
    /// quarter of the flats, as in <see cref="StageFromDrawing"/>), has none in this flat, and another package of the trade remains:
    /// otherwise the trade's rating is all there is, and it is judged by that.
    /// </summary>
    public bool Has(WorkPackage p, Flat flat) => set.Covers(p, flat) && (Remains(p, flat)
        || !set.Packages.Any(q => q.Id != p.Id && string.Equals(q.Trade, p.Trade, StringComparison.OrdinalIgnoreCase) && set.Covers(q, flat) && Remains(q, flat)));

    private bool Remains(WorkPackage p, Flat flat) => keys[p.Id].Count == 0 || flatsOf[p.Id].Contains(flat.Id) || flatsOf[p.Id].Count * 4 < planned.Count || planned.Count == 0;
}
