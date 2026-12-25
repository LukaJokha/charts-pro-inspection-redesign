using Inspection.Api.Ai;
using Inspection.Api.Data;
using Inspection.Api.Photos;
using Inspection.Api.Reports;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Inspection.Api.Jobs;

/// <summary>
/// Runs AI jobs from the ai_jobs table, one at a time per instance. Jobs are claimed with
/// FOR UPDATE SKIP LOCKED, so several instances can share the queue; a crashed run is picked up again
/// when its lease runs out.
/// </summary>
public sealed class AiJobWorker(IServiceScopeFactory scopes, JobSignal signal, IOptions<AiOptions> options, ILogger<AiJobWorker> log)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            bool worked;
            try
            {
                worked = await RunOneAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                log.LogError(ex, "AI worker loop failed; continuing.");
                worked = false;
            }
            if (!worked)
            {
                try { await signal.WaitAsync(options.Value.PollInterval, stoppingToken); }
                catch (OperationCanceledException) { return; }
            }
        }
    }

    /// <summary>Claims and runs one job. Returns false when the queue is empty.</summary>
    public async Task<bool> RunOneAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var time = scope.ServiceProvider.GetRequiredService<TimeProvider>();
        var now = time.GetUtcNow();
        var lease = now + options.Value.JobLease;

        var claimed = await db.Database.SqlQuery<Guid>($"""
            UPDATE ai_jobs SET status = 'Running', started_at = {now}, locked_until = {lease}
            WHERE id = (
                SELECT id FROM ai_jobs
                WHERE status = 'Queued' OR (status = 'Running' AND locked_until < {now})
                ORDER BY created_at
                LIMIT 1
                FOR UPDATE SKIP LOCKED)
            RETURNING id AS "Value"
            """).ToListAsync(ct);
        if (claimed.Count == 0) return false;

        var processor = scope.ServiceProvider.GetRequiredService<AiJobProcessor>();
        await processor.ProcessAsync(claimed[0], ct);
        return true;
    }
}

public sealed partial class AiJobProcessor(
    AppDbContext db,
    IVisionAnalyzer analyzer,
    IPhotoStorage storage,
    VisitAnalysis visits,
    ReportBuilder reports,
    DefectRegister defects,
    AuditLog audit,
    IOptions<AiOptions> options,
    TimeProvider time,
    ILogger<AiJobProcessor> log)
{
    public async Task ProcessAsync(Guid jobId, CancellationToken ct)
    {
        var job = await db.AiJobs.SingleAsync(j => j.Id == jobId, ct);
        try
        {
            switch (job.Kind)
            {
                case AiJobKind.PhotoAnalysis: await AnalyzePhotoAsync(job, ct); break;
                case AiJobKind.Comparison: await CompareAsync(job, ct); break;
                case AiJobKind.SecondReview: await SecondReviewAsync(job, ct); break;
                case AiJobKind.Placement: await PlacementAsync(job, ct); break;
            }
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            log.LogError(ex, "AI job {JobId} crashed", jobId);
            db.ChangeTracker.Clear();
            var fresh = await db.AiJobs.SingleAsync(j => j.Id == jobId, ct);
            // The result is already saved and only the refresh of the visit after it failed: the photo is analysed, not
            // failed. The visit is refreshed again when its review is opened.
            if (fresh.Status == AiJobStatus.Succeeded) return;
            fresh.Status = AiJobStatus.Failed;
            fresh.Error = "Internal error: " + ex.Message;
            fresh.FinishedAt = time.GetUtcNow();
            fresh.LockedUntil = null;
            if (fresh.PhotoId is { } pid && await db.Photos.SingleOrDefaultAsync(p => p.Id == pid, ct) is { } photo)
            {
                photo.Status = PhotoStatus.Failed;
                photo.StatusReason = "Analysis failed (internal error). Retry it.";
            }
            if (fresh.Kind == AiJobKind.Comparison && await db.Visits.SingleOrDefaultAsync(v => v.Id == fresh.VisitId, ct) is { Status: ReportStatus.Draft } v)
                v.ComparisonState = ComparisonState.Failed;
            await db.SaveChangesAsync(ct);
            // A crashed second look must not hold the report back.
            if (fresh.Kind == AiJobKind.SecondReview) await KeepAllAsync(fresh, ct);
        }
    }

    private async Task AnalyzePhotoAsync(AiJob job, CancellationToken ct)
    {
        var photo = await db.Photos.SingleAsync(p => p.Id == job.PhotoId, ct);
        var visit = await db.Visits.AsNoTracking().SingleAsync(v => v.Id == job.VisitId, ct);
        if (visit.Status != ReportStatus.Draft)
        {
            await FinishAsync(job, AiJobStatus.Failed, "The report was submitted before the analysis ran.", ct);
            return;
        }

        photo.Status = PhotoStatus.Analyzing;
        await db.SaveChangesAsync(ct);

        var original = await storage.ReadAsync(photo.Id, PhotoContentKind.Original, ct)
            ?? throw new InvalidOperationException("The photo's bytes are missing.");
        var stageNames = await db.Stages.AsNoTracking().Where(s => s.ProjectId == job.ProjectId)
            .OrderBy(s => s.SortOrder).Select(s => s.Name).ToListAsync(ct);
        var size = PhotoInspector.ModelSize(photo.Width, photo.Height);
        var trades = Inspection.Api.Reports.Trades.Shared(stageNames, options.Value.StageMapping);
        var picture = analyzer.IsDemo ? [] : PhotoInspector.Render(original.Bytes, [(0, 0, 1, 1)], (_, _) => size)[0];

        AiOutput output;
        Validated<PhotoAnalysisResult> validated;
        for (var ask = 1; ; ask++)
        {
            output = await analyzer.AnalyzePhotoAsync(new PhotoAnalysisInput(picture, size.Width, size.Height, photo.Sha256, stageNames, job.Attempt, job.ProjectId, trades), ct);
            Stamp(job, output);
            validated = output.Error is null
                ? AnalysisValidator.ValidatePhoto(output.RawJson, stageNames, size, analyzer.RuleCodes, options.Value.Mapping, trades)
                : new Validated<PhotoAnalysisResult>(null, [output.Error]);
            // An answer that does not add up (an empty title, a box outside the photo) is usually right the second time.
            if (validated.Ok || output.Error is not null || ask == 2 || analyzer.IsDemo) break;
            log.LogWarning("Photo {Photo}: {Errors}. Asking again.", photo.Id, string.Join(" ", validated.Errors.Take(3)));
        }
        if (!validated.Ok)
        {
            var reason = output.Error is null
                ? "AI output failed validation: " + string.Join(" ", validated.Errors.Take(5))
                : "AI call failed: " + output.Error;
            photo.Status = PhotoStatus.Failed;
            photo.StatusReason = Truncate(reason, 500);
            audit.Record(job.ProjectId, Actor.Ai, "ai.photo_analysis_failed", "photo", photo.Id,
                after: new { job = job.Id, job.Attempt, errors = validated.Errors }, reason: Truncate(reason, 500));
            await FinishAsync(job, AiJobStatus.Failed, reason, ct);
            await visits.RefreshAsync(visit.Id, findingsChanged: false, ct);
            return;
        }

        var result = validated.Value!;
        await using (var tx = await db.Database.BeginTransactionAsync(ct))
        {
            await db.LockVisitAsync(visit.Id, ct);
            var status = await db.Visits.Where(v => v.Id == visit.Id).Select(v => v.Status).SingleAsync(ct);
            if (status != ReportStatus.Draft)
            {
                await FinishAsync(job, AiJobStatus.Failed, "The report was submitted before the analysis finished.", ct);
                await tx.CommitAsync(ct);
                return;
            }

            // Idempotent: a re-run replaces this photo's undecided AI findings instead of adding a second set.
            var old = await db.Findings.IgnoreQueryFilters().Where(f => f.PhotoId == photo.Id && f.Kind == FindingKind.Ai && f.Decision == FindingDecision.Pending).ToListAsync(ct);
            db.Findings.RemoveRange(old);
            db.SeenElements.RemoveRange(await db.SeenElements.Where(e => e.PhotoId == photo.Id).ToListAsync(ct));
            var now = time.GetUtcNow();
            var order = 0;
            var created = result.Findings.Select(f =>
            {
                var finding = new Finding
                {
                    Id = Guid.CreateVersion7(),
                    ProjectId = job.ProjectId,
                    VisitId = visit.Id,
                    PhotoId = photo.Id,
                    AiJobId = job.Id,
                    SortOrder = order++,
                    Title = f.Title,
                    Description = f.Description,
                    Cx = f.Ellipse.Cx, Cy = f.Ellipse.Cy, Rx = f.Ellipse.Rx, Ry = f.Ellipse.Ry,
                    UnknownLabel = f.UnknownLabel,
                    CircleCut = f.CircleCut,
                    Decision = FindingDecision.Pending,
                    CreatedAt = now,
                    RuleCode = f.RuleCode,
                    Urgency = f.Urgency,
                    Question = f.Question,
                };
                FindingGroups.Set(finding, f.ToCheck ? FindingGroups.PhotoNotEnough : f.Uncertain ? FindingGroups.AiNotSure : null);
                return finding;
            }).ToList();
            db.Findings.AddRange(created);
            db.SeenElements.AddRange((result.Elements ?? []).Select(e => new SeenElement
            {
                Id = Guid.CreateVersion7(), ProjectId = job.ProjectId, VisitId = visit.Id, PhotoId = photo.Id, AiJobId = job.Id,
                Type = e.Type, System = e.System, Count = e.Count, Installed = e.Installed, What = e.What, Certain = e.Certain,
                Cx = e.Ellipse.Cx, Cy = e.Ellipse.Cy, Rx = e.Ellipse.Rx, Ry = e.Ellipse.Ry, CircleCut = e.CircleCut,
            }));

            job.ResultJson = Json.Serialize(result);
            photo.Status = created.Count > 0 ? PhotoStatus.Done : PhotoStatus.NoIssuesFound;
            photo.StatusReason = null;
            photo.Outside = result.Outside;
            audit.Record(job.ProjectId, Actor.Ai, "ai.photo_analyzed", "photo", photo.Id, after: new
            {
                job = job.Id,
                job.Attempt,
                job.Provider,
                findings = created.Select(f => new { f.Id, f.Title, f.Description, ellipse = new EllipseDto(f.Cx, f.Cy, f.Rx, f.Ry), f.Group, f.UncertainReason }),
                stages = result.Stages,
                elements = result.Elements?.Select(e => new { e.Type, e.System, e.Count, e.Installed, e.What }),
                result.Outside,
                openEdges = result.OpenEdges is { Count: > 0 } ? result.OpenEdges : null,
                notes = result.Notes is { Count: > 0 } ? result.Notes : null,
            });
            await FinishAsync(job, AiJobStatus.Succeeded, null, ct);
            await tx.CommitAsync(ct);
        }

        await visits.RefreshAsync(visit.Id, findingsChanged: true, ct);
    }

    private const int MaxReviewItems = 40, MaxDevicePhotos = 12, MaxPreviousPhotos = 15;

    /// <summary>The second look at a visit: close-ups of every undecided finding, and which devices on different photos are the same.</summary>
    private async Task SecondReviewAsync(AiJob job, CancellationToken ct)
    {
        var visit = await db.Visits.AsNoTracking().SingleAsync(v => v.Id == job.VisitId, ct);
        if (visit.Status != ReportStatus.Draft) { await FinishAsync(job, AiJobStatus.Failed, "The report was already submitted.", ct); return; }

        // Overdue and Missing findings come from the schedule and the drawing, not from the model: nothing for a second look.
        var findings = await db.Findings.AsNoTracking().Where(f => f.VisitId == visit.Id && f.Kind == FindingKind.Ai && f.Decision == FindingDecision.Pending)
            .OrderBy(f => f.CreatedAt).ThenBy(f => f.SortOrder).ToListAsync(ct);
        // Everything that is here now counts as looked at when this job ends, also what did not fit in: it runs once, not forever.
        var handled = findings.Select(f => f.Id).ToList();
        var handledDevices = await db.SeenElements.Where(s => s.VisitId == visit.Id).Select(s => s.Id).ToListAsync(ct);
        findings = findings.All(f => f.SecondReviewedAt is not null) ? [] : findings.Take(MaxReviewItems).ToList();
        var runs = VisitAnalysis.Runs;
        var devices = (await db.SeenElements.AsNoTracking().Where(s => s.VisitId == visit.Id && !runs.Contains(s.Type) && s.Installed == InstalledState.Installed).ToListAsync(ct))
            .GroupBy(d => d.Type).Where(g => g.Select(d => d.PhotoId).Distinct().Count() > 1).SelectMany(g => g).ToList();
        var order = await db.Photos.AsNoTracking().Where(p => p.VisitId == visit.Id).OrderBy(p => p.CapturedAt).Select(p => new { p.Id, p.Sha256 }).ToListAsync(ct);
        var photoRef = order.Select((p, i) => (p.Id, Ref: $"Ph{i + 1}")).ToDictionary(p => p.Id, p => p.Ref);
        if (devices.Select(d => d.PhotoId).Distinct().Count() > MaxDevicePhotos) devices = [];   // too much for one look: they stay separate

        if (findings.Count == 0 && devices.Count == 0)
        {
            await MarkReviewedAsync(visit.Id, handled, handledDevices, SecondReviewState.Done, ct);
            job.Provider = "rule"; job.Model = "none"; job.PromptVersion = "nothing-to-review";
            await FinishAsync(job, AiJobStatus.Succeeded, null, ct);
            await visits.RefreshAsync(visit.Id, findingsChanged: true, ct);
            return;
        }

        var items = findings.Select((f, i) => (Ref: $"F{i + 1}", f)).ToList();
        var seen = devices.Select((d, i) => (Ref: $"D{i + 1}", d)).ToList();
        var closeUps = new Dictionary<string, byte[]>();
        foreach (var group in items.GroupBy(i => i.f.PhotoId))
        {
            var original = await storage.ReadAsync(group.Key, PhotoContentKind.Original, ct) ?? throw new InvalidOperationException("The photo's bytes are missing.");
            var list = group.ToList();
            var cuts = PhotoInspector.Render(original.Bytes, list.Select(i => Around(i.f)).ToList(), (w, h) =>
            {
                var k = Math.Min(1.0, 1400.0 / Math.Max(w, h));
                return (Math.Max(1, (int)(w * k)), Math.Max(1, (int)(h * k)));
            });
            for (var i = 0; i < list.Count; i++) closeUps[list[i].Ref] = cuts[i];
        }
        var pictures = new List<ComparisonPhoto>();
        foreach (var p in order.Where(p => seen.Any(s => s.d.PhotoId == p.Id)))
            if (await storage.ReadAsync(p.Id, PhotoContentKind.Preview, ct) is { } preview) pictures.Add(new(photoRef[p.Id], preview.Bytes, p.Sha256));

        var input = new SecondReviewInput(
            items.Select(i => new ReviewItem(i.Ref, photoRef[i.f.PhotoId], i.f.Title, i.f.Description, i.f.Question, i.f.RuleCode, closeUps[i.Ref])).ToList(), pictures,
            seen.Select(s => new SeenDevice(s.Ref, photoRef[s.d.PhotoId], s.d.Type, s.d.Count, s.d.What, new(s.d.Cx, s.d.Cy, s.d.Rx, s.d.Ry))).ToList(), job.ProjectId);
        Validated<SecondReviewResult> validated;
        for (var ask = 1; ; ask++)
        {
            var output = await analyzer.ReviewVisitAsync(input, ct);
            Stamp(job, output);
            validated = output.Error is null
                ? AnalysisValidator.ValidateSecondReview(output.RawJson, items.Select(i => i.Ref).ToList(), seen.Select(s => s.Ref).ToList())
                : new Validated<SecondReviewResult>(null, [output.Error]);
            if (validated.Ok || ask == 2) break;
        }
        if (!validated.Ok)
        {
            await FinishAsync(job, AiJobStatus.Failed, "The second look failed, so all findings were kept: " + string.Join(" ", validated.Errors.Take(5)), ct);
            await KeepAllAsync(job, ct);
            return;
        }

        var result = validated.Value!;
        await using (var tx = await db.Database.BeginTransactionAsync(ct))
        {
            await db.LockVisitAsync(visit.Id, ct);
            var now = time.GetUtcNow();
            var ids = items.ToDictionary(i => i.Ref, i => i.f.Id);
            // Only what is still undecided and still there: the employee may have been faster.
            var rows = await db.Findings.Where(f => ids.Values.Contains(f.Id) && f.Decision == FindingDecision.Pending).ToDictionaryAsync(f => f.Id, ct);
            void Drop(string item, string reason)
            {
                if (rows.TryGetValue(ids[item], out var f)) (f.DroppedReason, f.SecondReviewedAt) = (Truncate(reason.Length == 0 ? "Dropped by the second look." : reason, 500), now);
            }
            foreach (var d in result.Dropped) Drop(d.Ref, d.Reason);
            // Joined by an earlier second look: they follow when their finding is joined with another one now.
            var joined = await db.Findings.IgnoreQueryFilters().Where(f => f.VisitId == visit.Id && f.MergedIntoId != null).ToListAsync(ct);
            foreach (var r in result.Findings)
            {
                if (!rows.TryGetValue(ids[r.Items[0]], out var best)) continue;
                foreach (var i in r.Items.Skip(1))
                {
                    if (!rows.TryGetValue(ids[i], out var same)) continue;
                    foreach (var j in joined.Where(j => j.MergedIntoId == same.Id)) j.MergedIntoId = best.Id;
                    same.MergedIntoId = best.Id;
                }
                var elsewhere = r.Items.Skip(1).Select(i => findings.First(f => f.Id == ids[i]).PhotoId).Concat(joined.Where(j => j.MergedIntoId == best.Id).Select(j => j.PhotoId))
                    .Where(p => p != best.PhotoId).Distinct().Count();
                best.Title = r.Title;
                best.Description = r.Description + (elsewhere > 0 ? $" Also on {elsewhere} other photo{(elsewhere == 1 ? "" : "s")}." : "");
                (best.Urgency, best.Question, best.SecondReviewedAt) = (r.Urgency, r.Question, now);
                // The draft gets its final form here, so its group too. An unknown label or a cut circle of the first look still counts.
                FindingGroups.Set(best, r.Uncertain ? FindingGroups.PhotoNotEnough : null);
                foreach (var i in r.Items.Skip(1)) Drop(i, $"Same as \"{r.Title}\".");
            }
            foreach (var f in rows.Values) f.SecondReviewedAt ??= now;
            var deviceIds = seen.ToDictionary(s => s.Ref, s => s.d.Id);
            var deviceRows = await db.SeenElements.Where(s => deviceIds.Values.Contains(s.Id)).ToDictionaryAsync(s => s.Id, ct);
            foreach (var d in deviceRows.Values) d.SameAsId = d.Id;
            foreach (var g in result.SameDevices)
                foreach (var r in g) if (deviceRows.TryGetValue(deviceIds[r], out var d)) d.SameAsId = deviceIds[g[0]];
            job.ResultJson = Json.Serialize(result);
            audit.Record(job.ProjectId, Actor.Ai, "ai.second_review", "visit", visit.Id, after: new
            {
                job = job.Id, looked = items.Count, kept = result.Findings.Select(f => f.Title),
                dropped = result.Dropped.Select(d => new { finding = findings.First(f => f.Id == ids[d.Ref]).Title, d.Reason }), sameDevices = result.SameDevices.Count,
            });
            await FinishAsync(job, AiJobStatus.Succeeded, null, ct);
            await MarkReviewedAsync(visit.Id, handled, handledDevices, SecondReviewState.Done, ct);
            await tx.CommitAsync(ct);
        }
        db.ChangeTracker.Clear();
        await visits.RefreshAsync(visit.Id, findingsChanged: true, ct);

        static (double, double, double, double) Around(Finding f)
        {
            double mx = Math.Max(f.Rx * 0.7, 0.06), my = Math.Max(f.Ry * 0.7, 0.06);
            double x0 = Math.Max(0, f.Cx - f.Rx - mx), y0 = Math.Max(0, f.Cy - f.Ry - my), x1 = Math.Min(1, f.Cx + f.Rx + mx), y1 = Math.Min(1, f.Cy + f.Ry + my);
            return (x0, y0, x1 - x0, y1 - y0);
        }
    }

    /// <summary>Without a second look nothing is dropped: the employee sees every finding of the first one.</summary>
    private async Task KeepAllAsync(AiJob job, CancellationToken ct)
    {
        await MarkReviewedAsync(job.VisitId, await db.Findings.Where(f => f.VisitId == job.VisitId).Select(f => f.Id).ToListAsync(ct),
            await db.SeenElements.Where(s => s.VisitId == job.VisitId).Select(s => s.Id).ToListAsync(ct), SecondReviewState.Failed, ct);
        db.ChangeTracker.Clear();
        await visits.RefreshAsync(job.VisitId, findingsChanged: true, ct);
    }

    private async Task MarkReviewedAsync(Guid visitId, List<Guid> findings, List<Guid> devices, SecondReviewState state, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        await db.Findings.Where(f => findings.Contains(f.Id) && f.SecondReviewedAt == null).ExecuteUpdateAsync(u => u.SetProperty(f => f.SecondReviewedAt, now), ct);
        await db.SeenElements.Where(s => devices.Contains(s.Id) && s.SameAsId == null).ExecuteUpdateAsync(u => u.SetProperty(s => s.SameAsId, s => s.Id), ct);
        await db.Visits.Where(v => v.Id == visitId && v.Status == ReportStatus.Draft).ExecuteUpdateAsync(u => u.SetProperty(v => v.SecondReviewState, state), ct);
    }

    private async Task CompareAsync(AiJob job, CancellationToken ct)
    {
        var visit = await db.Visits.SingleAsync(v => v.Id == job.VisitId, ct);
        if (visit.Status != ReportStatus.Draft)
        {
            await FinishAsync(job, AiJobStatus.Failed, "The report was already submitted.", ct);
            return;
        }
        var baseVisit = await reports.FindBaseAsync(visit, ct);
        if (baseVisit?.Id != job.BaseVisitId)
        {
            await FinishAsync(job, AiJobStatus.Failed, "Superseded: a different visit is now the comparison base.", ct);
            await visits.RefreshAsync(visit.Id, findingsChanged: true, ct);
            return;
        }

        // Everything still open in this flat, also from visits before the last one.
        var open = (await defects.OpenForAsync(visit, ct)).Select(d => d.Latest).ToList();
        // The model gets the photos of the most recently seen ones; the rest stays open without being compared.
        var shown = open.Select(f => f.PhotoId).Distinct().Take(MaxPreviousPhotos).ToHashSet();
        var previous = open.Where(f => shown.Contains(f.PhotoId)).OrderBy(f => f.CreatedAt).ThenBy(f => f.SortOrder).ToList();
        var notCompared = open.Where(f => !shown.Contains(f.PhotoId)).ToList();
        var current = await db.Findings.AsNoTracking()
            .Where(f => f.VisitId == visit.Id && f.Kind == FindingKind.Ai)
            .OrderBy(f => f.CreatedAt).ThenBy(f => f.SortOrder).ToListAsync(ct);

        var prevRefs = previous.Select((f, i) => (Ref: $"P{i + 1}", f)).ToList();
        var curRefs = current.Select((f, i) => (Ref: $"C{i + 1}", f)).ToList();

        Validated<ComparisonResult> validated;
        if (previous.Count == 0)
        {
            // Nothing to match against: every current finding is new. No model call needed.
            job.Provider = "rule"; job.Model = "none"; job.PromptVersion = "no-previous-findings";
            validated = new(new ComparisonResult(curRefs.Select(c => new ValidComparisonItem(null, c.Ref, ComparisonChange.New, "")).ToList()), []);
        }
        else
        {
            var prevPhotoIds = previous.Select(f => f.PhotoId).Distinct().ToList();
            var curPhotoIds = (await db.Photos.AsNoTracking()
                .Where(p => p.VisitId == visit.Id && (p.Status == PhotoStatus.Done || p.Status == PhotoStatus.NoIssuesFound))
                .OrderBy(p => p.CapturedAt).Select(p => p.Id).ToListAsync(ct));
            var prevPhotos = await LoadPhotosAsync("A", prevPhotoIds, ct);
            var curPhotos = await LoadPhotosAsync("B", curPhotoIds, ct);
            string PhotoRef(List<(Guid Id, ComparisonPhoto P)> list, Guid id) => list.FirstOrDefault(x => x.Id == id).P?.Ref ?? "?";

            var input = new ComparisonInput(
                prevPhotos.Select(x => x.P).ToList(),
                prevRefs.Select(p => new ComparedFinding(p.Ref, PhotoRef(prevPhotos, p.f.PhotoId), p.f.Title, p.f.Description, new EllipseDto(p.f.Cx, p.f.Cy, p.f.Rx, p.f.Ry))).ToList(),
                curPhotos.Select(x => x.P).ToList(),
                curRefs.Select(c => new ComparedFinding(c.Ref, PhotoRef(curPhotos, c.f.PhotoId), c.f.Title, c.f.Description, new EllipseDto(c.f.Cx, c.f.Cy, c.f.Rx, c.f.Ry))).ToList(),
                job.Attempt);
            for (var ask = 1; ; ask++)
            {
                var output = await analyzer.CompareAsync(input, ct);
                Stamp(job, output);
                validated = output.Error is null
                    ? AnalysisValidator.ValidateComparison(output.RawJson, prevRefs.Select(p => p.Ref).ToList(), curRefs.Select(c => c.Ref).ToList())
                    : new Validated<ComparisonResult>(null, [output.Error]);
                if (validated.Ok || output.Error is not null || ask == 2 || analyzer.IsDemo) break;
                log.LogWarning("Comparison of visit {Visit}: {Errors}. Asking again.", visit.Id, string.Join(" ", validated.Errors.Take(3)));
            }
        }

        if (!validated.Ok)
        {
            var reason = "Comparison failed: " + string.Join(" ", validated.Errors.Take(5));
            visit.ComparisonState = ComparisonState.Failed;
            audit.Record(job.ProjectId, Actor.Ai, "ai.comparison_failed", "visit", visit.Id,
                after: new { job = job.Id, job.Attempt, errors = validated.Errors }, reason: Truncate(reason, 500));
            await FinishAsync(job, AiJobStatus.Failed, reason, ct);
            return;
        }

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.LockVisitAsync(visit.Id, ct);
        await db.Entry(visit).ReloadAsync(ct);
        var nowIds = await db.Findings.Where(f => f.VisitId == visit.Id && f.Kind == FindingKind.Ai).Select(f => f.Id).ToListAsync(ct);
        if (visit.Status != ReportStatus.Draft || !nowIds.ToHashSet().SetEquals(current.Select(f => f.Id)))
        {
            // Findings changed while the model was working: discard and compare again.
            await FinishAsync(job, AiJobStatus.Failed, "Superseded: the visit's findings changed during the comparison.", ct);
            await tx.CommitAsync(ct);
            await visits.RefreshAsync(visit.Id, findingsChanged: true, ct);
            return;
        }

        await db.ComparisonItems.Where(c => c.VisitId == visit.Id).ExecuteDeleteAsync(ct);
        var prevMap = prevRefs.ToDictionary(p => p.Ref, p => p.f.Id);
        var curMap = curRefs.ToDictionary(c => c.Ref, c => c.f.Id);
        var items = validated.Value!.Items.Select(i => new ComparisonItem
        {
            Id = Guid.CreateVersion7(),
            VisitId = visit.Id,
            BaseVisitId = baseVisit!.Id,
            PreviousFindingId = i.PreviousRef is null ? null : prevMap[i.PreviousRef],
            CurrentFindingId = i.CurrentRef is null ? null : curMap[i.CurrentRef],
            Change = i.Change,
            Note = Truncate(i.Note, 500),
            AiJobId = job.Id,
        }).Concat(notCompared.Select(f => new ComparisonItem
        {
            Id = Guid.CreateVersion7(), VisitId = visit.Id, BaseVisitId = baseVisit!.Id, PreviousFindingId = f.Id, Change = ComparisonChange.NotPhotographed,
            Note = "Not compared this time: too many open defects in this flat.", AiJobId = job.Id,
        })).ToList();
        db.ComparisonItems.AddRange(items);
        visit.ComparisonState = ComparisonState.Done;
        visit.ComparisonBaseVisitId = baseVisit!.Id;
        job.ResultJson = Json.Serialize(validated.Value);
        audit.Record(job.ProjectId, job.Provider == "rule" ? Actor.System : Actor.Ai, "ai.comparison_made", "visit", visit.Id, after: new
        {
            job = job.Id,
            baseVisit = baseVisit.Id,
            items = items.Select(i => new { i.Change, i.PreviousFindingId, i.CurrentFindingId, i.Note }),
        });
        await FinishAsync(job, AiJobStatus.Succeeded, null, ct);
        await tx.CommitAsync(ct);
    }

    private async Task<List<(Guid Id, ComparisonPhoto P)>> LoadPhotosAsync(string prefix, List<Guid> ids, CancellationToken ct)
    {
        var shas = await db.Photos.AsNoTracking().Where(p => ids.Contains(p.Id)).ToDictionaryAsync(p => p.Id, p => p.Sha256, ct);
        var list = new List<(Guid, ComparisonPhoto)>();
        var n = 0;
        foreach (var id in ids)
        {
            var preview = await storage.ReadAsync(id, PhotoContentKind.Preview, ct);
            if (preview is null) continue;
            list.Add((id, new ComparisonPhoto($"{prefix}{++n}", preview.Bytes, shas[id])));
        }
        return list;
    }

    private static void Stamp(AiJob job, AiOutput output)
    {
        job.Provider = output.Provider;
        job.Model = output.Model;
        job.PromptVersion = output.PromptVersion;
        if (output.CostUsd is { } cost) job.CostUsd = (job.CostUsd ?? 0) + cost;
        job.RawOutput = output.RawJson is null ? null : Truncate(output.RawJson, 100_000);
    }

    private async Task FinishAsync(AiJob job, AiJobStatus status, string? error, CancellationToken ct)
    {
        job.Status = status;
        job.Error = error is null ? null : Truncate(error, 2000);
        job.FinishedAt = time.GetUtcNow();
        job.LockedUntil = null;
        await db.SaveChangesAsync(ct);
    }

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..max];
}
