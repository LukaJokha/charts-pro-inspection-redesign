using Inspection.Api.Data;
using Inspection.Api.Reports;
using Microsoft.EntityFrameworkCore;

namespace Inspection.Api.Endpoints;

/// <param name="Key">"heating|Pipe" for pipes and cables, "|Radiator" for devices.</param>
/// <param name="Quantity">Planned in all flats together.</param>
/// <param name="Due">Compared with the photos now; only these can be Missing.</param>
public sealed record CheckKind(string Key, string Label, string System, string Type, string Unit, double Quantity, int Flats, bool Due);
public sealed record ChecksDueRequest(IReadOnlyList<string> Keys);
/// <param name="Missing">True: really missing. False: it is there, the AI missed it.</param>
public sealed record CheckDecisionRequest(bool Missing, string? Comment);

public static class CheckEndpoints
{
    public static void MapCheckEndpoints(this RouteGroupBuilder api)
    {
        var g = api.MapGroup("/projects/{projectId:guid}").WithTags("Checks");

        // What can be compared with the published drawing, and what the supervisor has switched on.
        g.MapGet("/checks", async (Guid projectId, ProjectAccess access, AppDbContext db, CancellationToken ct) =>
        {
            var (_, err) = await access.RequireAsync(projectId, ct: ct);
            return err ?? TypedResults.Ok(await KindsAsync(db, projectId, ct));
        }).Produces<List<CheckKind>>();

        g.MapPut("/checks", async (Guid projectId, ChecksDueRequest req, ProjectAccess access, AppDbContext db, ElementChecks checks, AuditLog audit, CancellationToken ct) =>
        {
            var (m, err) = await access.RequireAsync(projectId, ProjectRole.Supervisor, "Only the project's supervisor chooses what is checked.", ct);
            if (err is not null) return err;
            var kinds = await KindsAsync(db, projectId, ct);
            var keys = (req.Keys ?? []).Distinct().Order(StringComparer.Ordinal).ToList();
            if (keys.FirstOrDefault(k => kinds.All(x => x.Key != k)) is { } unknown) return Problems.BadRequest($"\"{unknown}\" is not planned in the published drawing.");
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            var project = await db.Projects.SingleAsync(p => p.Id == projectId, ct);
            audit.Record(projectId, m!.Actor, "checks.changed", "project", projectId, kinds.Where(k => k.Due).Select(k => k.Label), kinds.Where(k => keys.Contains(k.Key)).Select(k => k.Label));
            project.ChecksDueJson = Json.Serialize(keys);
            await db.SaveChangesAsync(ct);
            await checks.RecomputeDraftsAsync(db.Visits.Where(v => v.ProjectId == projectId), ct);
            await tx.CommitAsync(ct);
            return TypedResults.Ok(await KindsAsync(db, projectId, ct));
        }).Produces<List<CheckKind>>();

        // The same decision as approving or rejecting the item's finding. Tablets with an older app still use this address.
        g.MapPost("/visits/{visitId:guid}/checks/{checkId:guid}/decide", async (Guid projectId, Guid visitId, Guid checkId, CheckDecisionRequest req,
            ProjectAccess access, AppDbContext db, ScheduleService schedule, AuditLog audit, TimeProvider time, CancellationToken ct) =>
        {
            var (m, err) = await access.RequireAsync(projectId, ct: ct);
            if (err is not null) return err;
            var comment = string.IsNullOrWhiteSpace(req.Comment) ? null : req.Comment.Trim();
            if (comment is { Length: > 500 }) return Problems.BadRequest("A comment can be at most 500 characters.");
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            await db.LockVisitAsync(visitId, ct);
            var visit = await db.Visits.SingleOrDefaultAsync(v => v.Id == visitId && v.ProjectId == projectId, ct);
            var check = await db.ElementChecks.SingleOrDefaultAsync(c => c.Id == checkId && c.VisitId == visitId && c.ProjectId == projectId, ct);
            if (visit is null || check is null) return Problems.NotFound("This item is not in the comparison any more. Reload the page.");
            if (visit.Status != ReportStatus.Draft) return Problems.Conflict("This report is already submitted and cannot be changed. Corrections go into the next visit.");
            if (m!.Role != ProjectRole.Employee) return Problems.Forbidden("Only the employee can decide about missing items.");
            if (check.Status != CheckStatus.Missing) return Problems.Conflict("Only an item that was not seen needs a decision.");
            var before = new { check.Decision, check.Comment };
            check.Decision = req.Missing ? FindingDecision.Approved : FindingDecision.Rejected;
            (check.DecidedById, check.DecidedAt, check.Comment, check.Source) = (m.UserId, time.GetUtcNow(), comment, CheckSource.Employee);
            if (await db.Findings.SingleOrDefaultAsync(f => f.Id == check.FindingId, ct) is { } finding)
                (finding.Decision, finding.DecidedById, finding.DecidedAt, finding.DecisionComment, finding.DecidedInBulk) = (check.Decision, m.UserId, check.DecidedAt, req.Missing ? null : comment, false);
            audit.Record(projectId, m.Actor, req.Missing ? "check.missing_confirmed" : "check.present_confirmed", "check", check.Id, before,
                new { item = CheckKeys.Label(check.System, check.Type, check.Unit), check.Planned, check.Seen, check.Decision }, comment);
            await db.SaveChangesAsync(ct);
            // "It is there" can make a late package done.
            await schedule.RecomputeAsync(visit, ct);
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return TypedResults.NoContent();
        }).Produces(204);
    }

    private static async Task<List<CheckKind>> KindsAsync(AppDbContext db, Guid projectId, CancellationToken ct)
    {
        var project = await db.Projects.AsNoTracking().SingleAsync(p => p.Id == projectId, ct);
        var due = ElementChecks.Due(project);
        var planned = await db.ExpectedElements.AsNoTracking()
            .Where(e => e.FlatId != null && db.Drawings.Any(d => d.Id == e.DrawingId && d.ProjectId == projectId && d.Status == DrawingStatus.Published))
            .Select(e => new { e.System, e.Type, e.Unit, e.Quantity, e.FlatId }).ToListAsync(ct);
        return planned.Where(e => CheckKeys.IsCompared(e.Type)).GroupBy(e => CheckKeys.Of(e.System, e.Type, e.Unit)).Select(g =>
        {
            var f = g.First();
            return new CheckKind(g.Key, CheckKeys.Label(f.System, f.Type, f.Unit), f.System, f.Type, f.Unit, Math.Round(g.Sum(e => e.Quantity), 1), g.Select(e => e.FlatId).Distinct().Count(), due.Contains(g.Key));
        }).OrderBy(k => k.Unit).ThenBy(k => k.Label).ToList();
    }
}
