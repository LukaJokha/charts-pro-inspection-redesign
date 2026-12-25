using Inspection.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace Inspection.Api.Reports;

/// <summary>The flat's list of defects over all visits. Changed only by a submitted report or by a person who closes one.</summary>
public sealed class DefectRegister(AppDbContext db, AuditLog audit, TimeProvider time)
{
    /// <summary>What a visit is compared with: every defect still open, and those closed during this very visit.</summary>
    public async Task<List<(Defect Defect, Finding Latest)>> OpenForAsync(Visit visit, CancellationToken ct)
    {
        var defects = await db.Defects.AsNoTracking()
            .Where(d => d.FlatId == visit.FlatId && (d.Status == DefectStatus.Open || d.ClosedInVisitId == visit.Id)).ToListAsync(ct);
        var ids = defects.Select(d => d.LatestFindingId).ToList();
        var findings = await db.Findings.AsNoTracking().Where(f => ids.Contains(f.Id)).ToDictionaryAsync(f => f.Id, ct);
        return defects.Where(d => findings.ContainsKey(d.LatestFindingId)).OrderByDescending(d => d.LastSeenOn).ThenBy(d => d.Id)
            .Select(d => (d, findings[d.LatestFindingId])).ToList();
    }

    /// <summary>
    /// Adds a submitted report to the list: an approved finding continues the defect it was matched with, or opens a new one.
    /// "Gone" and "Not photographed" change nothing; the defect stays open until somebody closes it.
    /// </summary>
    public async Task ApplyAsync(Visit visit, CancellationToken ct)
    {
        if (visit.DefectsAppliedAt is not null) return;
        // Late work is followed by the schedule, visit by visit, not as a defect.
        var approved = await db.Findings.Where(f => f.VisitId == visit.Id && f.Kind == FindingKind.Ai && f.Decision == FindingDecision.Approved).OrderBy(f => f.CreatedAt).ThenBy(f => f.SortOrder).ToListAsync(ct);
        var pairs = await db.ComparisonItems.AsNoTracking().Where(c => c.VisitId == visit.Id && c.PreviousFindingId != null && c.CurrentFindingId != null)
            .Select(c => new { Current = c.CurrentFindingId!.Value, Previous = c.PreviousFindingId!.Value }).ToListAsync(ct);
        // One finding of this visit may continue several defects (two close problems described together).
        var matches = pairs.ToLookup(p => p.Current, p => p.Previous);
        var stillVisible = await db.ComparisonItems.AsNoTracking().Where(c => c.VisitId == visit.Id && c.Change == ComparisonChange.StillVisible && c.PreviousFindingId != null)
            .Select(c => c.PreviousFindingId!.Value).ToListAsync(ct);
        var previous = pairs.Select(p => p.Previous).Concat(stillVisible).ToList();
        var defectOf = await db.Findings.AsNoTracking().Where(f => previous.Contains(f.Id) && f.DefectId != null).ToDictionaryAsync(f => f.Id, f => f.DefectId!.Value, ct);
        var defectIds = defectOf.Values.ToList();
        // LastSeenOn can also advance without a new picture. Compare with the visit
        // that supplied the current picture, including its same-day sequence number.
        var pictures = await (from d in db.Defects
                              where defectIds.Contains(d.Id)
                              join finding in db.Findings on d.LatestFindingId equals finding.Id
                              join source in db.Visits on finding.VisitId equals source.Id
                              select new { Defect = d, source.VisitDate, source.Number })
            .ToDictionaryAsync(row => row.Defect.Id, ct);
        var defects = pictures.ToDictionary(p => p.Key, p => p.Value.Defect);

        foreach (var f in approved)
        {
            var continued = matches[f.Id].Where(defectOf.ContainsKey).Select(p => defects.GetValueOrDefault(defectOf[p])).OfType<Defect>().Distinct().ToList();
            for (var k = 0; k < continued.Count; k++)
            {
                var d = continued[k];
                if (d.Status == DefectStatus.Closed)
                {
                    // Closed, but the same report says that it is still there.
                    audit.Record(visit.ProjectId, Actor.System, "defect.reopened", "defect", d.Id, after: new { f.Title }, reason: "An approved finding shows that it is still there.");
                    (d.Status, d.ClosedById, d.ClosedAt, d.ClosedInVisitId, d.ClosedComment) = (DefectStatus.Open, null, null, null, null);
                }
                // The finding becomes the picture of the first one; the others keep their own description and are only "seen again".
                var picture = pictures[d.Id];
                if (k == 0 && (visit.VisitDate > picture.VisitDate ||
                    (visit.VisitDate == picture.VisitDate && visit.Number >= picture.Number)))
                    d.LatestFindingId = f.Id;
                if (visit.VisitDate > d.LastSeenOn) d.LastSeenOn = visit.VisitDate;
            }
            if (continued.Count > 0) { f.DefectId = continued[0].Id; continue; }
            var defect = new Defect
            {
                Id = Guid.CreateVersion7(), ProjectId = visit.ProjectId, FlatId = visit.FlatId, Status = DefectStatus.Open,
                OpenedVisitId = visit.Id, OpenedOn = visit.VisitDate, LatestFindingId = f.Id, LastSeenOn = visit.VisitDate,
            };
            db.Defects.Add(defect);
            f.DefectId = defect.Id;
        }
        // Seen again without a new finding: still the old picture, but it was there on this date.
        foreach (var d in stillVisible.Where(defectOf.ContainsKey).Select(p => defects.GetValueOrDefault(defectOf[p])).OfType<Defect>())
            if (visit.VisitDate > d.LastSeenOn) d.LastSeenOn = visit.VisitDate; // a visit dated earlier, submitted later, does not move it back
        visit.DefectsAppliedAt = time.GetUtcNow();
    }

    /// <summary>
    /// Reports submitted before the list existed, oldest first. What such a report called "gone" is closed here, because
    /// that is how the app treated it then; everything else stays open.
    /// </summary>
    public async Task<int> BackfillAsync(CancellationToken ct)
    {
        var visits = await db.Visits.Where(v => v.Status == ReportStatus.Submitted && v.DefectsAppliedAt == null)
            .OrderBy(v => v.VisitDate).ThenBy(v => v.Number).ToListAsync(ct);
        foreach (var visit in visits)
        {
            await ApplyAsync(visit, ct);
            await db.SaveChangesAsync(ct);
            var gone = await db.ComparisonItems.AsNoTracking().Where(c => c.VisitId == visit.Id && c.Change == ComparisonChange.Gone && c.PreviousFindingId != null).Select(c => c.PreviousFindingId!.Value).ToListAsync(ct);
            var ids = await db.Findings.Where(f => gone.Contains(f.Id) && f.DefectId != null).Select(f => f.DefectId!.Value).ToListAsync(ct);
            foreach (var d in await db.Defects.Where(d => ids.Contains(d.Id) && d.Status == DefectStatus.Open).ToListAsync(ct))
                (d.Status, d.ClosedAt, d.ClosedComment) = (DefectStatus.Closed, visit.SubmittedAt, "An earlier report said that it is gone.");
            await db.SaveChangesAsync(ct);
        }
        return visits.Count;
    }
}
