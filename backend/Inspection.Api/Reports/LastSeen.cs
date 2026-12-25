using Inspection.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace Inspection.Api.Reports;

/// <summary>
/// What each place of a flat showed when it was last checked. A visit rarely photographs every room again, and a finished
/// room does not become unfinished because nobody went in: a place not checked now keeps its last known state.
/// </summary>
public sealed class LastSeen
{
    public sealed record State(SeenState Seen, DateOnly VisitDate, int Number);

    private readonly Dictionary<(Guid Flat, Guid PackageKey, Guid? Room), State> states = [];

    /// <param name="before">Only visits before this one; null = all submitted visits.</param>
    public static async Task<LastSeen> LoadAsync(AppDbContext db, IReadOnlyCollection<Guid> flatIds, Visit? before, CancellationToken ct)
    {
        var result = new LastSeen();
        if (flatIds.Count == 0) return result;
        var visits = db.Visits.AsNoTracking().Where(v => flatIds.Contains(v.FlatId) && v.Status == ReportStatus.Submitted);
        if (before is not null) visits = visits.Where(v => v.VisitDate < before.VisitDate || (v.VisitDate == before.VisitDate && v.Number < before.Number));
        var rows = await (from c in db.PackageChecks.AsNoTracking()
                          where c.Seen != SeenState.NotChecked
                          join v in visits on c.VisitId equals v.Id
                          join p in db.WorkPackages on c.PackageId equals p.Id
                          select new { v.FlatId, p.Key, c.RoomId, c.Seen, v.VisitDate, v.Number }).ToListAsync(ct);
        foreach (var r in rows.OrderByDescending(r => r.VisitDate).ThenByDescending(r => r.Number))
            result.states.TryAdd((r.FlatId, r.Key, r.RoomId), new(r.Seen, r.VisitDate, r.Number));
        return result;
    }

    /// <summary>The place's own last state, or the whole flat's when that was checked later. Null = never checked.</summary>
    public State? Of(Guid flat, Guid packageKey, Guid? room)
    {
        var own = states.GetValueOrDefault((flat, packageKey, room));
        var whole = states.GetValueOrDefault((flat, packageKey, null));
        return own is null || (whole is not null && (whole.VisitDate, whole.Number).CompareTo((own.VisitDate, own.Number)) > 0) ? whole : own;
    }
}
