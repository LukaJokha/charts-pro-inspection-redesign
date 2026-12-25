using Inspection.Api.Ai;
using Inspection.Api.Data;
using Inspection.Api.Reports;
using Microsoft.EntityFrameworkCore;

namespace Inspection.Api.Jobs;

/// <summary>Wakes the worker when a job is queued, so tests and users don't wait for the poll interval.</summary>
public sealed class JobSignal
{
    private readonly SemaphoreSlim _signal = new(0);
    public void Notify() { if (_signal.CurrentCount == 0) _signal.Release(); }
    public Task WaitAsync(TimeSpan timeout, CancellationToken ct) => _signal.WaitAsync(timeout, ct);
}

/// <summary>
/// Visit-level AI state: once every photo of a draft visit has finished, merge the per-photo stage statuses into
/// the visit's stage estimates and queue the comparison with the previous submitted visit (if there is one).
/// </summary>
public sealed class VisitAnalysis(AppDbContext db, ReportBuilder reports, ElementChecks checks, ScheduleService schedule, IVisionAnalyzer analyzer, AuditLog audit, JobSignal signal, TimeProvider time,
    Microsoft.Extensions.Options.IOptions<AiOptions> ai)
{
    public AiJob NewJob(AiJobKind kind, Visit visit, Guid? photoId, Guid? baseVisitId, int attempt, Guid? requestedBy) => new()
    {
        Id = Guid.CreateVersion7(),
        Kind = kind,
        ProjectId = visit.ProjectId,
        VisitId = visit.Id,
        PhotoId = photoId,
        BaseVisitId = baseVisitId,
        Status = AiJobStatus.Queued,
        Attempt = attempt,
        CreatedAt = time.GetUtcNow(),
        RequestedById = requestedBy,
    };

    /// <param name="findingsChanged">True when the visit's set of findings changed, so the comparison must be redone.</param>
    public async Task RefreshAsync(Guid visitId, bool findingsChanged, CancellationToken ct)
    {
        var visit = await db.Visits.SingleAsync(v => v.Id == visitId, ct);
        if (visit.Status != ReportStatus.Draft) return;

        var photos = await db.Photos.Where(p => p.VisitId == visitId).ToListAsync(ct);
        if (photos.Count == 0 || photos.Any(p => !ReportBuilder.IsTerminal(p.Status))) return;

        await MergeStageEstimatesAsync(visit, photos, ct);
        // Compare only when at least one photo was analysed; otherwise wait for a retry.
        if (photos.Any(p => p.Status is PhotoStatus.Done or PhotoStatus.NoIssuesFound))
        {
            // The second look comes first: the comparison should not match findings that are about to be dropped.
            if (await NeedsSecondReviewAsync(visit, ct))
            {
                visit.SecondReviewState = SecondReviewState.Pending;
                visit.ComparisonState = ComparisonState.Pending;
                if (!await db.AiJobs.AnyAsync(j => j.VisitId == visit.Id && j.Kind == AiJobKind.SecondReview && (j.Status == AiJobStatus.Queued || j.Status == AiJobStatus.Running), ct))
                {
                    var attempt = await db.AiJobs.Where(j => j.VisitId == visit.Id && j.Kind == AiJobKind.SecondReview).Select(j => (int?)j.Attempt).MaxAsync(ct) ?? 0;
                    db.AiJobs.Add(NewJob(AiJobKind.SecondReview, visit, null, null, attempt + 1, null));
                }
                await db.SaveChangesAsync(ct);
                signal.Notify();
                return;
            }
            // One refresh of a visit at a time: two at once would list the same missing or late thing twice.
            await using var tx = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(ct) : null;
            if (!await db.LockDraftAsync(visit, ct)) return;
            await checks.RecomputeAsync(visit, ct);
            await db.SaveChangesAsync(ct);
            await QueuePlacementAsync(visit, ct);
            await schedule.RecomputeAsync(visit, ct);
            await UpdateComparisonAsync(visit, findingsChanged, ct);
            await db.SaveChangesAsync(ct);
            if (tx is not null) await tx.CommitAsync(ct);
        }
        await db.SaveChangesAsync(ct);
        signal.Notify();
    }

    /// <summary>
    /// Missing planned things get marked on the photos. Queued only when a photo has no answer yet for its missing things
    /// (<see cref="PlacementMemory.Needs"/>). Call under the visit lock, so two refreshes at once cannot queue it twice.
    /// </summary>
    private async Task QueuePlacementAsync(Visit visit, CancellationToken ct)
    {
        if (!analyzer.HasPlacement) return;
        if (await Placements.PendingAsync(db, visit.Id, ct)) return;
        var missing = await Placements.Missing(db, visit.Id).AsNoTracking().ToListAsync(ct);
        if (missing.Count == 0) return;
        var work = Placements.Work(missing, await Placements.Usable(db, visit.Id).AsNoTracking().ToListAsync(ct));
        if (work.Count == 0) return;
        var memory = new PlacementMemory(await Placements.StoresAsync(db, visit.Id, ct));
        if (!work.Any(w => memory.Needs(w.Photo, w.Targets.Select(Placements.TargetId).ToList()))) return;
        if (await Placements.KeepsCrashingAsync(db, visit.Id, ct)) return;
        var attempt = await db.AiJobs.Where(j => j.VisitId == visit.Id && j.Kind == AiJobKind.Placement).Select(j => (int?)j.Attempt).MaxAsync(ct) ?? 0;
        db.AiJobs.Add(NewJob(AiJobKind.Placement, visit, null, null, attempt + 1, null));
        await db.SaveChangesAsync(ct);
    }

    public static readonly string[] Runs = ["Pipe", "Duct", "Cable"];

    /// <summary>Findings nobody looked at twice, or the same kind of device on several photos, which may be one device.</summary>
    private async Task<bool> NeedsSecondReviewAsync(Visit visit, CancellationToken ct)
    {
        if (!analyzer.HasSecondReview) return false;
        if (await db.Findings.AnyAsync(f => f.VisitId == visit.Id && f.Kind == FindingKind.Ai && f.Decision == FindingDecision.Pending && f.SecondReviewedAt == null, ct)) return true;
        var devices = await db.SeenElements.Where(s => s.VisitId == visit.Id && !Runs.Contains(s.Type) && s.Installed == InstalledState.Installed)
            .Select(s => new { s.Type, s.PhotoId, s.SameAsId }).ToListAsync(ct);
        return devices.GroupBy(d => d.Type).Any(g => g.Any(d => d.SameAsId is null) && g.Select(d => d.PhotoId).Distinct().Count() > 1);
    }

    /// <summary>Called on review and submit: if a different visit became the comparison base, redo the comparison.</summary>
    public async Task<bool> EnsureComparisonBaseAsync(Visit visit, CancellationToken ct)
    {
        var baseVisit = await reports.FindBaseAsync(visit, ct);
        var expected = baseVisit?.Id;
        // A visit still waiting for its first analysis has no base yet; that is not stale.
        var waitingForFirstRun = visit.ComparisonState == ComparisonState.Pending && visit.ComparisonBaseVisitId is null;
        var stale = visit.ComparisonBaseVisitId != expected && !waitingForFirstRun;
        if (!stale) return true;
        await RefreshAsync(visit.Id, findingsChanged: true, ct);
        return false;
    }

    private async Task MergeStageEstimatesAsync(Visit visit, List<Photo> photos, CancellationToken ct)
    {
        var usable = photos.Where(p => p.Status is PhotoStatus.Done or PhotoStatus.NoIssuesFound).Select(p => p.Id).ToList();
        var jobs = await db.AiJobs.AsNoTracking()
            .Where(j => j.VisitId == visit.Id && j.Kind == AiJobKind.PhotoAnalysis && j.Status == AiJobStatus.Succeeded
                        && j.PhotoId != null && usable.Contains(j.PhotoId.Value))
            .OrderByDescending(j => j.Attempt)
            .ToListAsync(ct);
        var latest = jobs.GroupBy(j => j.PhotoId!.Value).Select(g => g.First()).ToList();
        var stages = await db.Stages.AsNoTracking().Where(s => s.ProjectId == visit.ProjectId).ToListAsync(ct);
        var byName = stages.ToDictionary(s => s.Name, StringComparer.OrdinalIgnoreCase);

        var best = new Dictionary<Guid, (StageStatus Status, string Reason, Guid PhotoId, Guid JobId)>();
        foreach (var job in latest)
        {
            var result = Json.Deserialize<PhotoAnalysisResult>(job.ResultJson!)!;
            foreach (var s in result.Stages)
            {
                if (!byName.TryGetValue(s.Stage, out var stage)) continue;
                if (!best.TryGetValue(stage.Id, out var cur) || ProgressService.Rank(s.Status) > ProgressService.Rank(cur.Status))
                    best[stage.Id] = (s.Status, s.Reason, job.PhotoId!.Value, job.Id);
            }
        }

        // The drawing settles a stage: what it does not plan is not expected (no sockets in the drawing, no sockets needed).
        if (visit.DrawingId is { } drawingId)
        {
            var planned = await checks.PlannedAsync(drawingId, visit.FlatId, ct);
            var covered = await StageFromDrawing.CoveredAsync(db, drawingId, ct);
            var inside = photos.Where(p => usable.Contains(p.Id) && !p.Outside).Select(p => (p.Id, p.RoomId)).ToList();
            var seen = await db.SeenElements.AsNoTracking().Where(s => s.VisitId == visit.Id)
                .Select(s => new ElementChecks.Seen(s.Id, s.PhotoId, s.Type, s.System, s.Count, s.Installed, s.SameAsId)).ToListAsync(ct);
            foreach (var stage in stages)
            {
                if (!best.TryGetValue(stage.Id, out var cur)) continue;
                if (StageFromDrawing.Decide(stage.Name, cur.Status, ai.Value.StageMapping, covered, planned, inside, seen) is { } d)
                    best[stage.Id] = (d.Status, d.Reason, cur.PhotoId, cur.JobId);
            }
        }

        var existing = await db.StageEstimates.Where(e => e.VisitId == visit.Id).ToListAsync(ct);
        var before = existing.Select(e => new { e.StageId, e.Status, e.Reason }).OrderBy(e => e.StageId).ToList();
        var now = time.GetUtcNow();
        foreach (var stage in stages)
        {
            var (status, reason, photoId, jobId) = best.TryGetValue(stage.Id, out var b)
                ? b : (StageStatus.NotVisible, "Not visible in any photo of this visit.", Guid.Empty, Guid.Empty);
            var row = existing.SingleOrDefault(e => e.StageId == stage.Id);
            if (row is null)
            {
                row = new StageEstimate { Id = Guid.CreateVersion7(), VisitId = visit.Id, StageId = stage.Id };
                db.StageEstimates.Add(row);
                existing.Add(row);
            }
            row.Status = status;
            row.Reason = reason;
            row.PhotoId = photoId == Guid.Empty ? null : photoId;
            row.AiJobId = jobId == Guid.Empty ? null : jobId;
            row.UpdatedAt = now;
        }

        var after = existing.Select(e => new { e.StageId, e.Status, e.Reason }).OrderBy(e => e.StageId).ToList();
        if (Json.Serialize(before) != Json.Serialize(after))
            audit.Record(visit.ProjectId, Actor.Ai, "ai.progress_estimated", "visit", visit.Id,
                before.Count == 0 ? null : before,
                stages.OrderBy(s => s.SortOrder).Select(s => new { stage = s.Name, status = existing.Single(e => e.StageId == s.Id).Status, reason = existing.Single(e => e.StageId == s.Id).Reason }));
    }

    private async Task UpdateComparisonAsync(Visit visit, bool findingsChanged, CancellationToken ct)
    {
        var baseVisit = await reports.FindBaseAsync(visit, ct);
        if (baseVisit is null)
        {
            visit.ComparisonState = ComparisonState.NotNeeded;
            visit.ComparisonBaseVisitId = null;
            await db.ComparisonItems.Where(c => c.VisitId == visit.Id).ExecuteDeleteAsync(ct);
            return;
        }

        var upToDate = visit.ComparisonState == ComparisonState.Done && visit.ComparisonBaseVisitId == baseVisit.Id && !findingsChanged;
        if (upToDate) return;

        visit.ComparisonState = ComparisonState.Pending;
        visit.ComparisonBaseVisitId = baseVisit.Id;
        var active = await db.AiJobs.AnyAsync(j => j.VisitId == visit.Id && j.Kind == AiJobKind.Comparison
                                                  && (j.Status == AiJobStatus.Queued || j.Status == AiJobStatus.Running), ct);
        if (active) return; // the running job re-checks its inputs when it finishes
        var attempt = await db.AiJobs.Where(j => j.VisitId == visit.Id && j.Kind == AiJobKind.Comparison)
            .Select(j => (int?)j.Attempt).MaxAsync(ct) ?? 0;
        db.AiJobs.Add(NewJob(AiJobKind.Comparison, visit, null, baseVisit.Id, attempt + 1, null));
    }
}
