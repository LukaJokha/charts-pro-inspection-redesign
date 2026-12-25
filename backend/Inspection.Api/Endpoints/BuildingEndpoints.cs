using Inspection.Api.Data;
using Inspection.Api.DrawingImport;
using Inspection.Api.Reports;
using Microsoft.EntityFrameworkCore;

namespace Inspection.Api.Endpoints;

/// <param name="VisitToday">A visit of this flat is open or submitted today (a supervisor sees submitted ones only).</param>
/// <param name="Progress">Of the latest submitted report.</param>
/// <param name="OpenMissing">Planned things confirmed missing in the latest submitted report; null when nothing was compared.</param>
/// <param name="Late">Work packages late in the latest submitted report; null when it was not judged against a schedule.</param>
/// <param name="Open">What is open now, by group: the open defects, and what the latest submitted report confirmed as missing or late.</param>
public sealed record BuildingFlat(Guid Id, string Name, IReadOnlyList<double[]> Outline, double LabelX, double LabelY, double? AreaM2,
    bool VisitToday, int SubmittedReports, decimal? Progress, DateOnly? LastVisitDate, int? OpenMissing, int OpenDefects, int? Late, GroupCounts Open);
public sealed record BuildingFloor(Guid Id, string Name, int SortOrder, double? Elevation, double? Height, double WidthM, double DepthM, IReadOnlyList<BuildingFlat> Flats);

/// <summary>Floors from the lowest to the highest. DrawingRevision null = the project has no published drawing.</summary>
public sealed record BuildingDto(int? DrawingRevision, double? HeightM, IReadOnlyList<BuildingFloor> Floors, IReadOnlyList<SystemDto> Systems);

public static class BuildingEndpoints
{
    public static void MapBuildingEndpoints(this RouteGroupBuilder api)
    {
        var g = api.MapGroup("/projects/{projectId:guid}").WithTags("Building");

        g.MapGet("/building", async (Guid projectId, ProjectAccess access, AppDbContext db, TimeProvider time, CancellationToken ct) =>
        {
            var (m, err) = await access.RequireAsync(projectId, ct: ct);
            if (err is not null) return err;
            var revision = await db.Drawings.Where(d => d.ProjectId == projectId && d.Status == DrawingStatus.Published).Select(d => (int?)d.Revision).SingleOrDefaultAsync(ct);
            var floors = await db.Floors.AsNoTracking().Where(f => f.ProjectId == projectId && f.ArchivedAt == null).OrderBy(f => f.SortOrder)
                .Select(f => new { f.Id, f.Name, f.SortOrder, f.Elevation, f.Height, f.PlanWidth, f.PlanDepth }).ToListAsync(ct);
            var flats = await db.Flats.AsNoTracking().Where(f => f.ProjectId == projectId && f.ArchivedAt == null).OrderBy(f => f.SortOrder).ToListAsync(ct);
            var zone = await db.Projects.Where(p => p.Id == projectId).Select(p => p.TimeZone).SingleAsync(ct);
            var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(time.GetUtcNow(), TimeZoneInfo.FindSystemTimeZoneById(zone)).DateTime);
            var visits = (await db.Visits.AsNoTracking().Where(v => v.ProjectId == projectId)
                .Select(v => new { v.Id, v.FlatId, v.VisitDate, v.Number, v.Status, v.ProgressPercent, v.MissingCount, v.LateCount }).ToListAsync(ct)).ToLookup(v => v.FlatId);
            var openDefects = (await db.Defects.Where(d => d.ProjectId == projectId && d.Status == DefectStatus.Open)
                .Join(db.Findings, d => d.LatestFindingId, f => f.Id, (d, f) => new { d.FlatId, f.Group }).ToListAsync(ct)).ToLookup(d => d.FlatId, d => d.Group);
            // Missing and late things are found anew at every visit, so only the latest report counts; rejected ones are there, or not late.
            var latest = visits.SelectMany(v => v.Where(x => x.Status == ReportStatus.Submitted).OrderBy(x => x.VisitDate).ThenBy(x => x.Number).TakeLast(1)).ToDictionary(v => v.FlatId);
            var latestIds = latest.Values.Select(v => v.Id).ToList();
            var confirmed = (await db.Findings.Where(f => latestIds.Contains(f.VisitId) && f.Kind != FindingKind.Ai && f.Decision == FindingDecision.Approved)
                .Select(f => new { f.VisitId, f.Group }).ToListAsync(ct)).ToLookup(f => f.VisitId, f => f.Group);
            var employee = m!.Role == ProjectRole.Employee;

            var result = floors.Select(f => new BuildingFloor(f.Id, f.Name, f.SortOrder, f.Elevation, f.Height, f.PlanWidth ?? 0, f.PlanDepth ?? 0,
                flats.Where(x => x.FloorId == f.Id).Select(x =>
                {
                    var submitted = visits[x.Id].Where(v => v.Status == ReportStatus.Submitted).ToList();
                    var visible = employee ? visits[x.Id] : submitted;
                    var last = latest.GetValueOrDefault(x.Id);
                    return new BuildingFlat(x.Id, x.Name, x.OutlineJson is null ? [] : Json.Deserialize<List<double[]>>(x.OutlineJson)!, x.LabelX ?? 0, x.LabelY ?? 0, x.AreaM2,
                        visible.Any(v => v.VisitDate == today), submitted.Count, last?.ProgressPercent, last?.VisitDate, last?.MissingCount, openDefects[x.Id].Count(), last?.LateCount,
                        GroupCounts.Of([.. openDefects[x.Id], .. last is null ? [] : confirmed[last.Id]]));
                }).ToList())).ToList();
            double? height = result.Count == 0 || result.Any(f => f.Height is null) ? null
                : result.All(f => f.Elevation is not null) ? result.Max(f => f.Elevation + f.Height) - result.Min(f => f.Elevation) : result.Sum(f => f.Height);
            return TypedResults.Ok(new BuildingDto(revision, height is { } h ? Math.Round(h, 2) : null, result, Plans.Systems));
        }).Produces<BuildingDto>();

        g.MapGet("/floors/{floorId:guid}/plan", async (Guid projectId, Guid floorId, ProjectAccess access, AppDbContext db, CancellationToken ct) =>
        {
            var (_, err) = await access.RequireAsync(projectId, ct: ct);
            if (err is not null) return err;
            var floor = await db.Floors.AsNoTracking().SingleOrDefaultAsync(f => f.Id == floorId && f.ProjectId == projectId && f.ArchivedAt == null, ct);
            if (floor is null) return Problems.NotFound("Floor not found.");
            if (floor.DrawingId is null) return Problems.NotFound("This floor has no plan: the project has no published drawing.");
            var flats = await db.Flats.AsNoTracking().Where(f => f.FloorId == floorId && f.ArchivedAt == null).ToListAsync(ct);
            var ids = flats.Select(f => f.Id).ToList();
            var rooms = await db.Rooms.AsNoTracking().Where(r => ids.Contains(r.FlatId) && r.ArchivedAt == null).ToListAsync(ct);
            var elements = await db.ExpectedElements.AsNoTracking().Where(e => e.DrawingId == floor.DrawingId && e.FloorId == floorId).ToListAsync(ct);
            return TypedResults.Ok(Plans.OfPublished(floor, flats, rooms, elements));
        }).Produces<FloorPlan>();
    }
}
