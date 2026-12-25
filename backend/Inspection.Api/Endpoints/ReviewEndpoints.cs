using Inspection.Api.Ai;
using Inspection.Api.Data;
using Inspection.Api.Jobs;
using Inspection.Api.Reports;
using Microsoft.EntityFrameworkCore;

namespace Inspection.Api.Endpoints;

/// <param name="Waiting">The findings per group that nobody has approved or rejected yet.</param>
public sealed record DraftVisitDto(
    Guid VisitId, Guid FloorId, string FloorName, Guid FlatId, string FlatName, DateOnly VisitDate,
    int PhotoCount, int PhotosInProgress, int PhotosFailed, int PendingFindings, DateTimeOffset CreatedAt,
    int VisitNumber, GroupCounts Waiting);

/// <param name="PendingChecks">Missing items still waiting; each is also one of the waiting findings.</param>
/// <param name="Groups">All findings per group, decided or not: the counts the report will show.</param>
/// <param name="Waiting">The findings per group that nobody has approved or rejected yet.</param>
public sealed record ReviewInfo(bool CanSubmit, IReadOnlyList<string> Blockers, int PendingFindings, int PendingUncertain, ComparisonState ComparisonState,
    SecondReviewState SecondReviewState, int PendingChecks, GroupCounts Groups, GroupCounts Waiting);

public sealed record VisitReview(ReportDocument Report, ReviewInfo Review);

public sealed record FindingDto(
    Guid Id, Guid VisitId, Guid PhotoId, string Title, string Description, EllipseDto Ellipse, bool Uncertain,
    FindingDecision Decision, string? Comment, Guid? DecidedById, DateTimeOffset? DecidedAt, bool DecidedInBulk,
    FindingKind Kind, FindingGroup Group, string? UncertainReason);

public sealed record RejectRequest(string? Comment);
/// <summary>What "Approve all" in one group would do now.</summary>
public sealed record ApproveAllPreview(FindingGroup Group, int ToApprove, int AlreadyRejected, int AlreadyApproved);
/// <param name="Group">Issue or Deadline. Uncertain findings are decided one by one.</param>
/// <param name="ExpectedCount">What the person confirmed; refused when it is a different number by now.</param>
public sealed record ApproveAllRequest(FindingGroup? Group, int? ExpectedCount);
public sealed record ApproveAllResult(int Approved);

public static class ReviewEndpoints
{
    private const string EmployeeOnly = "Only the employee can review findings and submit reports; the supervisor's view is read-only.";
    private const string Locked = "This report is already submitted and cannot be changed. Corrections go into the next visit.";

    public static void MapReviewEndpoints(this RouteGroupBuilder api)
    {
        var g = api.MapGroup("/projects/{projectId:guid}").WithTags("Review");

        g.MapGet("/visits/drafts", async (Guid projectId, ProjectAccess access, AppDbContext db, CancellationToken ct) =>
        {
            var (_, err) = await access.RequireAsync(projectId, ProjectRole.Employee, "Draft reports are only visible to employees.", ct);
            if (err is not null) return err;
            var list = await db.Visits.AsNoTracking()
                .Where(v => v.ProjectId == projectId && v.Status == ReportStatus.Draft)
                .OrderByDescending(v => v.VisitDate).ThenByDescending(v => v.Number).ThenBy(v => v.Flat!.Floor!.SortOrder).ThenBy(v => v.Flat!.SortOrder)
                .Select(v => new DraftVisitDto(v.Id, v.Flat!.FloorId, v.Flat.Floor!.Name, v.FlatId, v.Flat.Name, v.VisitDate,
                    db.Photos.Count(p => p.VisitId == v.Id),
                    db.Photos.Count(p => p.VisitId == v.Id && (p.Status == PhotoStatus.Waiting || p.Status == PhotoStatus.Analyzing)),
                    db.Photos.Count(p => p.VisitId == v.Id && p.Status == PhotoStatus.Failed),
                    db.Findings.Count(f => f.VisitId == v.Id && f.Decision == FindingDecision.Pending),
                    v.CreatedAt, v.Number,
                    new GroupCounts(
                        db.Findings.Count(f => f.VisitId == v.Id && f.Decision == FindingDecision.Pending && f.Group == FindingGroup.Issue),
                        db.Findings.Count(f => f.VisitId == v.Id && f.Decision == FindingDecision.Pending && f.Group == FindingGroup.Deadline),
                        db.Findings.Count(f => f.VisitId == v.Id && f.Decision == FindingDecision.Pending && f.Group == FindingGroup.Uncertain))))
                .ToListAsync(ct);
            return TypedResults.Ok(list);
        }).Produces<List<DraftVisitDto>>();

        g.MapGet("/visits/{visitId:guid}/review", async (Guid projectId, Guid visitId, ProjectAccess access, AppDbContext db,
            ReportBuilder reports, VisitAnalysis analysis, CancellationToken ct) =>
        {
            var (_, err) = await access.RequireAsync(projectId, ProjectRole.Employee, "Draft reports are only visible to employees.", ct);
            if (err is not null) return err;
            var visit = await db.Visits.SingleOrDefaultAsync(v => v.Id == visitId && v.ProjectId == projectId, ct);
            if (visit is null) return Problems.NotFound("Visit not found.");
            if (visit.Status != ReportStatus.Draft) return Problems.Conflict("This report is already submitted; open it from the report list.");
            if (!await analysis.EnsureComparisonBaseAsync(visit, ct)) await db.Entry(visit).ReloadAsync(ct);
            var doc = await reports.BuildAsync(visit, ct);
            return TypedResults.Ok(new VisitReview(doc, Info(doc, visit)));
        }).Produces<VisitReview>();

        g.MapGet("/findings/{findingId:guid}", async (Guid projectId, Guid findingId, ProjectAccess access, AppDbContext db, CancellationToken ct) =>
        {
            var (m, err) = await access.RequireAsync(projectId, ct: ct);
            if (err is not null) return err;
            var row = await db.Findings.AsNoTracking().Where(f => f.Id == findingId && f.ProjectId == projectId)
                .Join(db.Visits, f => f.VisitId, v => v.Id, (f, v) => new { f, v.Status }).SingleOrDefaultAsync(ct);
            if (row is null || (m!.Role == ProjectRole.Supervisor && row.Status == ReportStatus.Draft)) return Problems.NotFound("Finding not found.");
            return TypedResults.Ok(ToDto(row.f));
        }).Produces<FindingDto>();

        g.MapPost("/findings/{findingId:guid}/approve", (Guid projectId, Guid findingId, ProjectAccess access, AppDbContext db, ScheduleService schedule, AuditLog audit, TimeProvider time, CancellationToken ct) =>
            DecideAsync(projectId, findingId, FindingDecision.Approved, null, access, db, schedule, audit, time, ct)).Produces<FindingDto>();

        g.MapPost("/findings/{findingId:guid}/reject", (Guid projectId, Guid findingId, RejectRequest? req, ProjectAccess access, AppDbContext db, ScheduleService schedule, AuditLog audit, TimeProvider time, CancellationToken ct) =>
            DecideAsync(projectId, findingId, FindingDecision.Rejected, req?.Comment, access, db, schedule, audit, time, ct)).Produces<FindingDto>();

        g.MapGet("/visits/{visitId:guid}/approve-all", async (Guid projectId, Guid visitId, FindingGroup? group, ProjectAccess access, AppDbContext db, CancellationToken ct) =>
        {
            var (_, err) = await access.RequireAsync(projectId, ProjectRole.Employee, EmployeeOnly, ct);
            if (err is not null) return err;
            var visit = await db.Visits.AsNoTracking().SingleOrDefaultAsync(v => v.Id == visitId && v.ProjectId == projectId, ct);
            if (visit is null) return Problems.NotFound("Visit not found.");
            if (NotInBulk(group) is { } why) return Problems.BadRequest(why);
            var decisions = await db.Findings.AsNoTracking().Where(x => x.VisitId == visitId && x.Group == group).Select(x => x.Decision).ToListAsync(ct);
            return TypedResults.Ok(new ApproveAllPreview(group!.Value, decisions.Count(d => d == FindingDecision.Pending),
                decisions.Count(d => d == FindingDecision.Rejected), decisions.Count(d => d == FindingDecision.Approved)));
        }).Produces<ApproveAllPreview>();

        g.MapPost("/visits/{visitId:guid}/approve-all", async (Guid projectId, Guid visitId, ApproveAllRequest? req, ProjectAccess access,
            AppDbContext db, AuditLog audit, TimeProvider time, CancellationToken ct) =>
        {
            var (m, err) = await access.RequireAsync(projectId, ct: ct); // role checked after the lock check: a final report is 409 for everyone
            if (err is not null) return err;
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            var visit = await db.Visits.SingleOrDefaultAsync(v => v.Id == visitId && v.ProjectId == projectId, ct);
            if (visit is null) return Problems.NotFound("Visit not found.");
            await db.LockVisitAsync(visitId, ct);
            await db.Entry(visit).ReloadAsync(ct);
            if (visit.Status != ReportStatus.Draft) return Problems.Conflict(Locked);
            if (m!.Role != ProjectRole.Employee) return Problems.Forbidden(EmployeeOnly);

            if (NotInBulk(req?.Group) is { } why) return Problems.BadRequest(why);

            var pending = await db.Findings.Where(f => f.VisitId == visitId && f.Group == req!.Group && f.Decision == FindingDecision.Pending)
                .OrderBy(f => f.CreatedAt).ThenBy(f => f.SortOrder).ToListAsync(ct);
            if (req?.ExpectedCount is { } expected && expected != pending.Count)
                return Problems.Conflict($"The findings changed since you confirmed ({pending.Count} now waiting, not {expected}). Check them again.");
            var now = time.GetUtcNow();
            var ids = pending.Select(f => f.Id).ToList();
            var checks = await db.ElementChecks.Where(c => c.VisitId == visitId && c.FindingId != null && ids.Contains(c.FindingId.Value)).ToDictionaryAsync(c => c.FindingId!.Value, ct);
            foreach (var f in pending)
            {
                f.Decision = FindingDecision.Approved;
                f.DecidedById = m!.UserId;
                f.DecidedAt = now;
                f.DecidedInBulk = true;
                f.DecisionComment = null;
                if (checks.GetValueOrDefault(f.Id) is { } check) ElementChecks.Follow(check, f);
                audit.Record(projectId, m.Actor, "finding.approved", "finding", f.Id,
                    new { Decision = FindingDecision.Pending }, new { f.Decision, bulk = true, f.Title, f.Group }, "Approve all");
            }
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return TypedResults.Ok(new ApproveAllResult(pending.Count));
        }).Produces<ApproveAllResult>();

        g.MapPost("/visits/{visitId:guid}/comparison/retry", async (Guid projectId, Guid visitId, ProjectAccess access, AppDbContext db, VisitAnalysis analysis, AuditLog audit, CancellationToken ct) =>
        {
            var (m, err) = await access.RequireAsync(projectId, ct: ct); // role checked after the lock check: a final report is 409 for everyone
            if (err is not null) return err;
            var visit = await db.Visits.SingleOrDefaultAsync(v => v.Id == visitId && v.ProjectId == projectId, ct);
            if (visit is null) return Problems.NotFound("Visit not found.");
            if (visit.Status != ReportStatus.Draft) return Problems.Conflict(Locked);
            if (m!.Role != ProjectRole.Employee) return Problems.Forbidden(EmployeeOnly);
            if (visit.ComparisonState != ComparisonState.Failed) return Problems.Conflict("Only a failed comparison can be retried.");
            audit.Record(projectId, m!.Actor, "comparison.retried", "visit", visitId);
            await db.SaveChangesAsync(ct);
            await analysis.RefreshAsync(visitId, findingsChanged: true, ct);
            return TypedResults.Accepted((string?)null);
        });

        g.MapPost("/visits/{visitId:guid}/submit", async (Guid projectId, Guid visitId, ProjectAccess access, AppDbContext db,
            ReportBuilder reports, VisitAnalysis analysis, DefectRegister defects, AuditLog audit, TimeProvider time, CancellationToken ct) =>
        {
            var (m, err) = await access.RequireAsync(projectId, ct: ct); // role checked after the lock check: a final report is 409 for everyone
            if (err is not null) return err;
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            var visit = await db.Visits.SingleOrDefaultAsync(v => v.Id == visitId && v.ProjectId == projectId, ct);
            if (visit is null) return Problems.NotFound("Visit not found.");
            await db.LockVisitAsync(visitId, ct);
            await db.Entry(visit).ReloadAsync(ct);
            if (visit.Status != ReportStatus.Draft) return Problems.Conflict(Locked);
            if (m!.Role != ProjectRole.Employee) return Problems.Forbidden(EmployeeOnly);
            if (!await analysis.EnsureComparisonBaseAsync(visit, ct))
            {
                await tx.CommitAsync(ct);
                return Problems.Conflict("An earlier visit of this flat was submitted meanwhile; the comparison is being redone. Try again in a moment.");
            }

            var doc = await reports.BuildAsync(visit, ct);
            var info = Info(doc, visit);
            if (!info.CanSubmit) return Problems.Conflict("Cannot submit yet: " + string.Join(" ", info.Blockers));

            var now = time.GetUtcNow();
            visit.Status = ReportStatus.Submitted;
            visit.SubmittedAt = now;
            visit.SubmittedById = m!.UserId;
            visit.ProgressPercent = doc.Progress.Percent;
            visit.MissingCount = doc.DrawingCheck?.Items.Count(i => i is { Status: CheckStatus.Missing, Present: false });
            // Late, unless the employee rejected the Overdue finding (the work is there).
            visit.LateCount = doc.Schedule?.Items.Count(i => i.Result == ScheduleResult.Late
                && doc.Findings.FirstOrDefault(f => f.Id == i.FindingId)?.Decision != FindingDecision.Rejected);
            var snapshot = doc with
            {
                Status = ReportStatus.Submitted, SubmittedAt = now, SubmittedBy = new PersonRef(m.UserId, m.UserName),
                // Marks still being made do not reach a submitted report: it must not say "marking…" for ever.
                DrawingCheck = doc.DrawingCheck is { } check ? check with { Placing = false } : null,
            };
            var json = Json.Serialize(snapshot);
            visit.SnapshotJson = json;
            visit.SnapshotSha256 = Hashing.Sha256Hex(json);
            await defects.ApplyAsync(visit, ct);
            audit.Record(projectId, m.Actor, "report.submitted", "visit", visitId,
                new { Status = ReportStatus.Draft },
                new { visit.Status, visit.ProgressPercent, visit.SnapshotSha256, floor = doc.Floor.Name, flat = doc.Flat.Name, date = doc.VisitDate });
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return Results.Text(json, "application/json", statusCode: 200);
        }).Produces<ReportDocument>();
    }

    /// <summary>Why this group cannot be approved all at once; null when it can.</summary>
    private static string? NotInBulk(FindingGroup? group) => group switch
    {
        FindingGroup.Issue or FindingGroup.Deadline => null,
        FindingGroup.Uncertain => "Uncertain findings cannot be approved all at once. Approve or reject each one.",
        // What a tablet with an older app sends.
        _ => "\"Approve all\" now works for one group: Issues or Deadlines. Update the app, or approve the findings one by one.",
    };

    private static async Task<IResult> DecideAsync(Guid projectId, Guid findingId, FindingDecision decision, string? comment,
        ProjectAccess access, AppDbContext db, ScheduleService schedule, AuditLog audit, TimeProvider time, CancellationToken ct)
    {
        var (m, err) = await access.RequireAsync(projectId, ct: ct); // role checked after the lock check: a final report is 409 for everyone
        if (err is not null) return err;
        comment = string.IsNullOrWhiteSpace(comment) ? null : comment.Trim();
        if (comment is { Length: > 500 }) return Problems.BadRequest("A comment can be at most 500 characters.");

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var finding = await db.Findings.SingleOrDefaultAsync(f => f.Id == findingId && f.ProjectId == projectId, ct);
        if (finding is null) return Problems.NotFound("Finding not found.");
        await db.LockVisitAsync(finding.VisitId, ct);
        var visit = await db.Visits.SingleAsync(v => v.Id == finding.VisitId, ct);
        if (visit.Status != ReportStatus.Draft) return Problems.Conflict(Locked);
        if (m!.Role != ProjectRole.Employee) return Problems.Forbidden(EmployeeOnly);
        await db.Entry(finding).ReloadAsync(ct);
        if (finding.DroppedReason is not null) return Problems.NotFound("This finding is not in the report any more. Reload the page.");

        var before = new { finding.Decision, Comment = finding.DecisionComment };
        finding.Decision = decision;
        finding.DecisionComment = decision == FindingDecision.Rejected ? comment : null;
        finding.DecidedById = m!.UserId;
        finding.DecidedAt = time.GetUtcNow();
        finding.DecidedInBulk = false;
        audit.Record(projectId, m.Actor, decision == FindingDecision.Approved ? "finding.approved" : "finding.rejected", "finding", finding.Id,
            before, new { finding.Decision, Comment = finding.DecisionComment, bulk = false, finding.Title, finding.Group }, finding.DecisionComment);
        var check = finding.Kind == FindingKind.Missing ? await db.ElementChecks.SingleOrDefaultAsync(c => c.FindingId == finding.Id, ct) : null;
        if (check is not null) ElementChecks.Follow(check, finding);
        await db.SaveChangesAsync(ct);
        if (check is not null)
        {
            // "It is there" can make a late package done.
            await schedule.RecomputeAsync(visit, ct);
            await db.SaveChangesAsync(ct);
        }
        await tx.CommitAsync(ct);
        return TypedResults.Ok(ToDto(finding));
    }

    private static ReviewInfo Info(ReportDocument doc, Visit visit)
    {
        var blockers = new List<string>();
        if (doc.Photos.Count == 0) blockers.Add("No photos yet.");
        var busy = doc.Photos.Count(p => p.Status is PhotoStatus.Waiting or PhotoStatus.Analyzing);
        if (busy > 0) blockers.Add($"{busy} photo(s) still being analysed.");
        foreach (var p in doc.Photos.Where(p => p.Status == PhotoStatus.Failed))
            blockers.Add($"Photo {p.GoProFileName ?? p.Id.ToString()} failed analysis; retry or dismiss it.");
        if (doc.Photos.Count > 0 && busy == 0 && !doc.Photos.Any(p => p.Status is PhotoStatus.Done or PhotoStatus.NoIssuesFound))
            blockers.Add("At least one photo must be analysed successfully.");
        var pending = doc.Findings.Where(f => f.Decision == FindingDecision.Pending).ToList();
        var waiting = GroupCounts.Of(pending.Select(FindingGroups.Of));
        if (pending.Count > 0)
        {
            var where = new[] { ("Issues", waiting.Issues), ("Deadlines", waiting.Deadlines), ("Uncertain", waiting.Uncertain) }.Where(x => x.Item2 > 0).Select(x => $"{x.Item1} {x.Item2}");
            blockers.Add($"{pending.Count} finding(s) still waiting for approval or rejection: {string.Join(", ", where)}.");
        }
        if (busy == 0 && visit.SecondReviewState == SecondReviewState.Pending) blockers.Add("The AI is taking a second look at the findings.");
        else if (busy == 0 && visit.ComparisonState == ComparisonState.Pending) blockers.Add("The comparison with the previous visit is still running.");
        if (visit.ComparisonState == ComparisonState.Failed) blockers.Add("The comparison with the previous visit failed; retry it.");
        if (blockers.Count == 0 && !doc.Progress.Ready) blockers.Add("The progress estimate is not ready yet.");
        return new ReviewInfo(blockers.Count == 0, blockers, pending.Count, waiting.Uncertain, visit.ComparisonState, visit.SecondReviewState,
            pending.Count(f => f.Kind == FindingKind.Missing), GroupCounts.Of(doc.Findings.Select(FindingGroups.Of)), waiting);
    }

    private static FindingDto ToDto(Finding f) => new(f.Id, f.VisitId, f.PhotoId, f.Title, f.Description,
        new EllipseDto(f.Cx, f.Cy, f.Rx, f.Ry), f.Uncertain, f.Decision, f.DecisionComment, f.DecidedById, f.DecidedAt, f.DecidedInBulk, f.Kind, f.Group, f.UncertainReason);
}
