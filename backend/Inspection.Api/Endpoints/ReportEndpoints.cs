using Microsoft.Extensions.Caching.Memory;
using Inspection.Api.Data;
using Inspection.Api.Reports;
using Microsoft.EntityFrameworkCore;

namespace Inspection.Api.Endpoints;

public sealed record ReportListItem(
    Guid VisitId, Guid FloorId, string FloorName, Guid FlatId, string FlatName, DateOnly VisitDate,
    PersonRef? Employee, decimal Progress, decimal? ChangePoints, DateTimeOffset SubmittedAt,
    int ApprovedFindings, int RejectedFindings, bool FirstInspection, bool DemoAi, string SnapshotSha256,
    int VisitNumber, GroupCounts Groups);

public sealed record ReportList(IReadOnlyList<ReportListItem> Reports, int DraftVisitsInProgress);

public sealed record FlatHistoryEntry(
    Guid VisitId, DateOnly VisitDate, decimal Progress, decimal? ChangePoints, DateOnly? ComparedWith,
    PersonRef? Employee, IReadOnlyList<string> StagesDoneSince, IReadOnlyList<string> StagesRemaining,
    IReadOnlyDictionary<string, int> FindingChanges, int ApprovedFindings, int RejectedFindings,
    int VisitNumber, int? ComparedWithNumber, GroupCounts Groups);

public sealed record FlatHistory(Guid FlatId, string FloorName, string FlatName, int DraftVisitsInProgress, IReadOnlyList<FlatHistoryEntry> Visits);

public sealed record AuditDto(long Id, DateTimeOffset At, Guid? UserId, string UserName, string Role, bool IsAi,
    string Action, string Entity, Guid? EntityId, string? Before, string? After, string? Reason);

public sealed record UserDto(Guid Id, string DisplayName, string Email, bool CanCreateProjects);

public static class ReportEndpoints
{
    // Submitted snapshots are immutable. Keep only their small list entries in memory.
    private static readonly Microsoft.Extensions.Caching.Memory.MemoryCache Summaries = new(new Microsoft.Extensions.Caching.Memory.MemoryCacheOptions { SizeLimit = 4096 });
    public static void MapReportEndpoints(this RouteGroupBuilder api)
    {
        var g = api.MapGroup("/projects/{projectId:guid}").WithTags("Reports");

        g.MapGet("/reports", async (Guid projectId, Guid? floorId, Guid? flatId, DateOnly? from, DateOnly? to,
            ProjectAccess access, AppDbContext db, CancellationToken ct) =>
        {
            var (_, err) = await access.RequireAsync(projectId, ct: ct);
            if (err is not null) return err;
            if (from > to) return Problems.BadRequest("The start date must be on or before the end date.");
            var q = db.Visits.AsNoTracking().Where(v => v.ProjectId == projectId && v.Status == ReportStatus.Submitted);
            if (floorId is { } fl) q = q.Where(v => v.Flat!.FloorId == fl);
            if (flatId is { } f) q = q.Where(v => v.FlatId == f);
            if (from is { } a) q = q.Where(v => v.VisitDate >= a);
            if (to is { } b) q = q.Where(v => v.VisitDate <= b);
            var rows = await q.OrderByDescending(v => v.VisitDate).ThenByDescending(v => v.Number)
                .Select(v => new { v.Id, v.FlatId, v.Flat!.FloorId, v.VisitDate, v.Number, v.SubmittedAt, v.ProgressPercent, v.SnapshotSha256 })
                .ToListAsync(ct);
            var entries = new Dictionary<Guid, ReportListItem>(rows.Count);
            foreach (var row in rows)
                if (Summaries.TryGetValue((row.Id, row.SnapshotSha256), out ReportListItem? cached) && cached != null)
                    entries[row.Id] = cached;
            var missing = rows.Where(r => !entries.ContainsKey(r.Id)).Select(r => r.Id).ToArray();
            var snapshots = missing.Length == 0 ? new Dictionary<Guid, string?>() :
                await q.Where(v => missing.Contains(v.Id)).Select(v => new { v.Id, v.SnapshotJson })
                    .ToDictionaryAsync(v => v.Id, v => v.SnapshotJson, ct);
            var items = rows.Select(r =>
            {
                if (entries.TryGetValue(r.Id, out var cached)) return cached;
                var doc = ReportBuilder.ParseSnapshot(snapshots[r.Id])!;
                var item = new ReportListItem(r.Id, r.FloorId, doc.Floor.Name, r.FlatId, doc.Flat.Name, r.VisitDate, doc.SubmittedBy,
                    r.ProgressPercent ?? 0, doc.Comparison.ChangePoints, r.SubmittedAt!.Value,
                    doc.Findings.Count(x => x.Decision == FindingDecision.Approved),
                    doc.Findings.Count(x => x.Decision == FindingDecision.Rejected),
                    doc.Comparison.Kind == "FirstInspection", doc.Ai.Demo, r.SnapshotSha256!, r.Number, GroupCounts.Of(doc.Findings.Select(FindingGroups.Of)));
                return Summaries.Set((r.Id, r.SnapshotSha256), item,
                    new MemoryCacheEntryOptions().SetSize(1).SetSlidingExpiration(TimeSpan.FromMinutes(10)));
            }).ToList();
            var drafts = await db.Visits.CountAsync(v => v.ProjectId == projectId && v.Status == ReportStatus.Draft, ct);
            return TypedResults.Ok(new ReportList(items, drafts));
        }).Produces<ReportList>();

        // The stored snapshot text, byte for byte.
        g.MapGet("/reports/{visitId:guid}", async (Guid projectId, Guid visitId, ProjectAccess access, AppDbContext db, CancellationToken ct) =>
        {
            var (_, err) = await access.RequireAsync(projectId, ct: ct);
            if (err is not null) return err;
            var json = await db.Visits.AsNoTracking()
                .Where(v => v.Id == visitId && v.ProjectId == projectId && v.Status == ReportStatus.Submitted)
                .Select(v => v.SnapshotJson).SingleOrDefaultAsync(ct);
            return json is null ? Problems.NotFound("Report not found or not submitted yet.") : Results.Text(json, "application/json");
        }).Produces<ReportDocument>();

        g.MapGet("/flats/{flatId:guid}/history", async (Guid projectId, Guid flatId, ProjectAccess access, AppDbContext db, CancellationToken ct) =>
        {
            var (_, err) = await access.RequireAsync(projectId, ct: ct);
            if (err is not null) return err;
            var flat = await db.Flats.AsNoTracking().Include(f => f.Floor).SingleOrDefaultAsync(f => f.Id == flatId && f.ProjectId == projectId, ct);
            if (flat is null) return Problems.NotFound("Flat not found.");
            var rows = await db.Visits.AsNoTracking()
                .Where(v => v.FlatId == flatId && v.Status == ReportStatus.Submitted)
                .OrderBy(v => v.VisitDate).ThenBy(v => v.Number)
                .Select(v => new { v.Id, v.VisitDate, v.Number, v.ProgressPercent, v.SnapshotJson })
                .ToListAsync(ct);
            var entries = rows.Select(r =>
            {
                var doc = ReportBuilder.ParseSnapshot(r.SnapshotJson)!;
                var changes = doc.Comparison.Findings.GroupBy(i => i.Change.ToString()).ToDictionary(x => x.Key, x => x.Count());
                return new FlatHistoryEntry(r.Id, r.VisitDate, r.ProgressPercent ?? 0, doc.Comparison.ChangePoints,
                    doc.Comparison.BaseVisitDate, doc.SubmittedBy, doc.Comparison.StagesDoneSince, doc.Comparison.StagesRemaining,
                    changes,
                    doc.Findings.Count(x => x.Decision == FindingDecision.Approved),
                    doc.Findings.Count(x => x.Decision == FindingDecision.Rejected),
                    r.Number, doc.Comparison.BaseVisitNumber, GroupCounts.Of(doc.Findings.Select(FindingGroups.Of)));
            }).ToList();
            var drafts = await db.Visits.CountAsync(v => v.FlatId == flatId && v.Status == ReportStatus.Draft, ct);
            return TypedResults.Ok(new FlatHistory(flat.Id, flat.Floor!.Name, flat.Name, drafts, entries));
        }).Produces<FlatHistory>();

        g.MapGet("/audit", async (Guid projectId, long? afterId, int? take, ProjectAccess access, AppDbContext db, CancellationToken ct) =>
        {
            var (_, err) = await access.RequireAsync(projectId, ct: ct);
            if (err is not null) return err;
            var list = await db.AuditEvents.AsNoTracking()
                .Where(a => a.ProjectId == projectId && a.Id > (afterId ?? 0))
                .OrderBy(a => a.Id)
                .Take(Math.Clamp(take ?? 500, 1, 2000))
                .Select(a => new AuditDto(a.Id, a.At, a.UserId, a.UserName, a.Role, a.IsAi, a.Action, a.Entity, a.EntityId, a.BeforeJson, a.AfterJson, a.Reason))
                .ToListAsync(ct);
            return TypedResults.Ok(list);
        }).Produces<List<AuditDto>>();
    }
}
