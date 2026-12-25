using Inspection.Api.Ai;
using Inspection.Api.Data;
using Inspection.Api.Reports;
using Microsoft.EntityFrameworkCore;

namespace Inspection.Api.Endpoints;

/// <param name="PhotoId">The newest photo that shows it.</param>
/// <param name="Group">Issue or Uncertain, as the newest finding of it was.</param>
public sealed record DefectDto(Guid Id, DefectStatus Status, string Title, string Description, Urgency? Urgency, string? Question,
    DateOnly OpenedOn, DateOnly LastSeenOn, Guid PhotoId, int PreviewWidth, int PreviewHeight, EllipseDto Ellipse,
    string? ClosedBy, DateTimeOffset? ClosedAt, string? ClosedComment, FindingGroup Group, string? UncertainReason);
/// <param name="VisitId">The draft visit in which it was found to be fixed, if any.</param>
public sealed record CloseDefectRequest(string? Comment, Guid? VisitId);

public static class DefectEndpoints
{
    public static void MapDefectEndpoints(this RouteGroupBuilder api)
    {
        var g = api.MapGroup("/projects/{projectId:guid}").WithTags("Defects");

        // Open ones first, the most urgent on top.
        g.MapGet("/flats/{flatId:guid}/defects", async (Guid projectId, Guid flatId, ProjectAccess access, AppDbContext db, CancellationToken ct) =>
        {
            var (_, err) = await access.RequireAsync(projectId, ct: ct);
            if (err is not null) return err;
            var rows = await db.Defects.AsNoTracking().Where(d => d.FlatId == flatId && d.ProjectId == projectId)
                .Join(db.Findings, d => d.LatestFindingId, f => f.Id, (d, f) => new { d, f })
                .Join(db.Photos, x => x.f.PhotoId, p => p.Id, (x, p) => new { x.d, x.f, p.PreviewWidth, p.PreviewHeight, ClosedBy = db.Users.Where(u => u.Id == x.d.ClosedById).Select(u => u.DisplayName).FirstOrDefault() })
                .ToListAsync(ct);
            return TypedResults.Ok(rows.OrderBy(r => r.d.Status).ThenBy(r => r.f.Urgency ?? Urgency.Soon).ThenBy(r => r.d.OpenedOn).ThenBy(r => r.d.Id)
                .Select(r => new DefectDto(r.d.Id, r.d.Status, r.f.Title, r.f.Description, r.f.Urgency, r.f.Question, r.d.OpenedOn, r.d.LastSeenOn, r.f.PhotoId,
                    r.PreviewWidth, r.PreviewHeight, new(r.f.Cx, r.f.Cy, r.f.Rx, r.f.Ry), r.ClosedBy, r.d.ClosedAt, r.d.ClosedComment, r.f.Group, r.f.UncertainReason)).ToList());
        }).Produces<List<DefectDto>>();

        // Anyone in the project may close or reopen one; who did it is recorded.
        g.MapPost("/defects/{defectId:guid}/close", (Guid projectId, Guid defectId, CloseDefectRequest? req, ProjectAccess access, AppDbContext db, AuditLog audit, TimeProvider time, CancellationToken ct) =>
            ChangeAsync(projectId, defectId, DefectStatus.Closed, req, access, db, audit, time, ct)).Produces(204);
        g.MapPost("/defects/{defectId:guid}/reopen", (Guid projectId, Guid defectId, ProjectAccess access, AppDbContext db, AuditLog audit, TimeProvider time, CancellationToken ct) =>
            ChangeAsync(projectId, defectId, DefectStatus.Open, null, access, db, audit, time, ct)).Produces(204);
    }

    private static async Task<IResult> ChangeAsync(Guid projectId, Guid defectId, DefectStatus to, CloseDefectRequest? req,
        ProjectAccess access, AppDbContext db, AuditLog audit, TimeProvider time, CancellationToken ct)
    {
        var (m, err) = await access.RequireAsync(projectId, ct: ct);
        if (err is not null) return err;
        var comment = string.IsNullOrWhiteSpace(req?.Comment) ? null : req.Comment.Trim();
        if (comment is { Length: > 500 }) return Problems.BadRequest("A comment can be at most 500 characters.");
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM defects WHERE id = {defectId} FOR UPDATE", ct);
        var defect = await db.Defects.SingleOrDefaultAsync(d => d.Id == defectId && d.ProjectId == projectId, ct);
        if (defect is null) return Problems.NotFound("Defect not found.");
        if (defect.Status == to) return TypedResults.NoContent();   // a second tap changes nothing
        if (req?.VisitId is { } visitId && !await db.Visits.AnyAsync(v => v.Id == visitId && v.FlatId == defect.FlatId && v.Status == ReportStatus.Draft, ct))
            return Problems.Conflict("This report is already submitted. Close the defect on the flat's page.");
        var title = await db.Findings.Where(f => f.Id == defect.LatestFindingId).Select(f => f.Title).SingleAsync(ct);
        defect.Status = to;
        var closing = to == DefectStatus.Closed;
        defect.ClosedById = closing ? m!.UserId : null;
        defect.ClosedAt = closing ? time.GetUtcNow() : null;
        defect.ClosedInVisitId = closing ? req?.VisitId : null;
        defect.ClosedComment = closing ? comment : null;
        audit.Record(projectId, m!.Actor, closing ? "defect.closed" : "defect.reopened", "defect", defectId, after: new { title, visit = req?.VisitId }, reason: comment);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return TypedResults.NoContent();
    }
}
