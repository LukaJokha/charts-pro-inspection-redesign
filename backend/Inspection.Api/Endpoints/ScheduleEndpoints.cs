using Inspection.Api.DrawingImport;
using Inspection.Api.Data;
using Inspection.Api.Reports;
using Microsoft.EntityFrameworkCore;

namespace Inspection.Api.Endpoints;

/// <param name="Key">The same package in every revision.</param>
/// <param name="Start">As typed: "2027", "2027-03" or "2027-03-15".</param>
/// <param name="StartLabel">As shown: "2027", "Mar 2027", "15 Mar 2027".</param>
/// <param name="DependsOn">Keys of the packages that come first.</param>
public sealed record WorkPackageDto(Guid Key, string Name, string Trade, string Start, string Finish, string StartLabel, string FinishLabel,
    DateOnly StartOn, DateOnly FinishOn, bool WholeBuilding, IReadOnlyList<Guid> FloorIds, IReadOnlyList<Guid> FlatIds,
    IReadOnlyList<string> ElementTypes, IReadOnlyList<string> Layers, IReadOnlyList<Guid> DependsOn, int SortOrder, IReadOnlyList<string> Warnings);

/// <param name="Stages">The project's AI photo stages whose status tells about this trade (from Ai:StageMapping); empty when photos alone cannot tell.</param>
public sealed record TradeDto(string Code, string Name, IReadOnlyList<string> Stages);
public sealed record DeliverableOption(string Value, string Label);

/// <summary>One system's pipes, ducts or cables in the published drawing: what a supervisor picks, instead of CAD layers.</summary>
/// <param name="Label">"Heating pipes", "Electrical cables".</param>
/// <param name="LengthM">All of it in the drawing, in metres.</param>
/// <param name="InFlatsM">The part inside flats; only that part is compared with the photos.</param>
/// <param name="Flats">How many flats have some of it.</param>
/// <param name="Layers">The drawing layers it comes from; picking the system picks all of them.</param>
/// <param name="LayerNames">The same layers as readable short names.</param>
public sealed record RunOption(string System, string Label, string Color, double LengthM, double InFlatsM, int Flats, IReadOnlyList<string> Layers, IReadOnlyList<string> LayerNames);

/// <param name="Packages">The draft's packages when there is a draft, otherwise the published ones.</param>
/// <param name="ElementTypes">What can be delivered: element types planned in the published drawing.</param>
/// <param name="Layers">Pipe and cable layers of the published drawing.</param>
/// <param name="Runs">The same layers by system, with lengths: what the editor shows.</param>
public sealed record ScheduleDto(bool DrawingPublished, int? PublishedRevision, DateTimeOffset? PublishedAt, string? PublishedBy, int? DraftRevision,
    IReadOnlyList<WorkPackageDto> Packages, IReadOnlyList<TradeDto> Trades, IReadOnlyList<DeliverableOption> ElementTypes, IReadOnlyList<DeliverableOption> Layers, IReadOnlyList<RunOption> Runs);

public sealed record WorkPackageRequest(string Name, string Trade, string Start, string Finish, bool WholeBuilding, IReadOnlyList<Guid>? FloorIds,
    IReadOnlyList<Guid>? FlatIds, IReadOnlyList<string>? ElementTypes, IReadOnlyList<string>? Layers, IReadOnlyList<Guid>? DependsOn, int? SortOrder);

/// <summary>The latest submitted visit of a flat, for one package.</summary>
public sealed record ScheduleSeen(Guid FloorId, Guid FlatId, DateOnly VisitDate, SeenState Seen, ScheduleResult Result, int? DaysLate);
public sealed record ScheduleOverviewPackage(Guid Key, string Name, string Trade, DateOnly StartOn, DateOnly FinishOn, string StartLabel, string FinishLabel,
    IReadOnlyList<Guid> FlatIds, IReadOnlyList<ScheduleSeen> Seen);
public sealed record ScheduleOverviewFlat(Guid Id, string Name);
public sealed record ScheduleOverviewFloor(Guid Id, string Name, IReadOnlyList<ScheduleOverviewFlat> Flats);
public sealed record ScheduleOverview(int Revision, IReadOnlyList<ScheduleOverviewFloor> Floors, IReadOnlyList<ScheduleOverviewPackage> Packages);

/// <param name="Decision">The employee's decision on the Overdue finding.</param>
/// <param name="Group">Of that finding: Deadline, or Uncertain with the reason.</param>
public sealed record LateWorkItem(Guid VisitId, DateOnly VisitDate, Guid FloorId, string Floor, Guid FlatId, string Flat, string? Room,
    Guid PackageKey, string Package, string Due, DateOnly DueOn, int DaysLate, SeenState Seen, string? Decision, FindingGroup Group, string? UncertainReason);

public static class ScheduleEndpoints
{
    private const string SupervisorOnly = "Only the project's supervisor can see and change the work schedule.";

    public static void MapScheduleEndpoints(this RouteGroupBuilder api)
    {
        var g = api.MapGroup("/projects/{projectId:guid}").WithTags("Schedule");

        g.MapGet("/schedule", async (Guid projectId, ProjectAccess access, AppDbContext db, ScheduleService schedule, CancellationToken ct) =>
        {
            var (_, err) = await access.RequireAsync(projectId, ProjectRole.Supervisor, SupervisorOnly, ct);
            return err ?? TypedResults.Ok(await LoadAsync(db, schedule, projectId, ct));
        }).Produces<ScheduleDto>();

        g.MapPost("/schedule/packages", async (Guid projectId, WorkPackageRequest req, ProjectAccess access, AppDbContext db, ScheduleService schedule, AuditLog audit, CancellationToken ct) =>
        {
            var (m, err) = await access.RequireAsync(projectId, ProjectRole.Supervisor, SupervisorOnly, ct);
            if (err is not null) return err;
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            var revision = await schedule.EditableAsync(projectId, m!.UserId, ct);
            // A draft just copied from the published schedule must be in the database: the checks below read it from there.
            await db.SaveChangesAsync(ct);
            var package = new WorkPackage { Id = Guid.CreateVersion7(), RevisionId = revision.Id, Key = Guid.CreateVersion7() };
            var problem = await ApplyAsync(db, projectId, revision, package, req, isNew: true, ct);
            if (problem is not null) return problem;
            audit.Record(projectId, m.Actor, "schedule.package_added", "work_package", package.Key, after: Describe(req));
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return TypedResults.Created($"/api/v1/projects/{projectId}/schedule", await LoadAsync(db, schedule, projectId, ct));
        }).Produces<ScheduleDto>(201);

        g.MapPut("/schedule/packages/{key:guid}", async (Guid projectId, Guid key, WorkPackageRequest req, ProjectAccess access, AppDbContext db, ScheduleService schedule, AuditLog audit, CancellationToken ct) =>
        {
            var (m, err) = await access.RequireAsync(projectId, ProjectRole.Supervisor, SupervisorOnly, ct);
            if (err is not null) return err;
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            var revision = await schedule.EditableAsync(projectId, m!.UserId, ct);
            await db.SaveChangesAsync(ct);
            var package = await db.WorkPackages.SingleOrDefaultAsync(p => p.RevisionId == revision.Id && p.Key == key, ct);
            if (package is null) return Problems.NotFound("This work package is not in the schedule.");
            var before = await DescribeAsync(db, package, ct);
            var problem = await ApplyAsync(db, projectId, revision, package, req, isNew: false, ct);
            if (problem is not null) return problem;
            audit.Record(projectId, m.Actor, "schedule.package_changed", "work_package", key, before, Describe(req));
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return TypedResults.Ok(await LoadAsync(db, schedule, projectId, ct));
        }).Produces<ScheduleDto>();

        g.MapDelete("/schedule/packages/{key:guid}", async (Guid projectId, Guid key, ProjectAccess access, AppDbContext db, ScheduleService schedule, AuditLog audit, CancellationToken ct) =>
        {
            var (m, err) = await access.RequireAsync(projectId, ProjectRole.Supervisor, SupervisorOnly, ct);
            if (err is not null) return err;
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            var revision = await schedule.EditableAsync(projectId, m!.UserId, ct);
            await db.SaveChangesAsync(ct);
            var package = await db.WorkPackages.SingleOrDefaultAsync(p => p.RevisionId == revision.Id && p.Key == key, ct);
            if (package is null) return Problems.NotFound("This work package is not in the schedule.");
            var others = await db.WorkPackageDependencies.Where(d => d.DependsOnPackageId == package.Id).ToListAsync(ct);
            db.WorkPackageDependencies.RemoveRange(others);
            audit.Record(projectId, m.Actor, "schedule.package_removed", "work_package", key, await DescribeAsync(db, package, ct));
            db.WorkPackages.Remove(package);
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return TypedResults.Ok(await LoadAsync(db, schedule, projectId, ct));
        }).Produces<ScheduleDto>();

        g.MapPost("/schedule/publish", async (Guid projectId, ProjectAccess access, AppDbContext db, ScheduleService schedule, ElementChecks checks, AuditLog audit, TimeProvider time, CancellationToken ct) =>
        {
            var (m, err) = await access.RequireAsync(projectId, ProjectRole.Supervisor, SupervisorOnly, ct);
            if (err is not null) return err;
            if (!await db.Drawings.AnyAsync(d => d.ProjectId == projectId && d.Status == DrawingStatus.Published, ct))
                return Problems.Conflict("Publish the drawing first: the schedule is made on its floors and flats.");
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            var draft = await schedule.DraftAsync(projectId, ct);
            if (draft is null) return Problems.Conflict("Nothing to publish: the schedule has no changes.");
            var count = await db.WorkPackages.CountAsync(p => p.RevisionId == draft.Id, ct);
            if (count == 0) return Problems.Conflict("Add at least one work package before publishing.");
            draft.Status = ScheduleStatus.Published;
            (draft.PublishedById, draft.PublishedAt) = (m!.UserId, time.GetUtcNow());
            audit.Record(projectId, m.Actor, "schedule.published", "schedule_revision", draft.Id, after: new { draft.Number, packages = count });
            // Open visits are judged against the new schedule; submitted reports keep the one they were judged against.
            foreach (var visit in await db.Visits.Where(v => v.ProjectId == projectId && v.Status == ReportStatus.Draft).ToListAsync(ct)) visit.ScheduleRevisionId = draft.Id;
            await db.SaveChangesAsync(ct);
            await checks.RecomputeDraftsAsync(db.Visits.Where(v => v.ProjectId == projectId), ct);
            await tx.CommitAsync(ct);
            return TypedResults.Ok(await LoadAsync(db, schedule, projectId, ct));
        }).Produces<ScheduleDto>();

        g.MapPost("/schedule/discard", async (Guid projectId, ProjectAccess access, AppDbContext db, ScheduleService schedule, AuditLog audit, CancellationToken ct) =>
        {
            var (m, err) = await access.RequireAsync(projectId, ProjectRole.Supervisor, SupervisorOnly, ct);
            if (err is not null) return err;
            var draft = await schedule.DraftAsync(projectId, ct);
            if (draft is null) return Problems.Conflict("There are no unpublished changes.");
            var ids = await db.WorkPackages.Where(p => p.RevisionId == draft.Id).Select(p => p.Id).ToListAsync(ct);
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            await db.WorkPackageDependencies.Where(d => ids.Contains(d.PackageId)).ExecuteDeleteAsync(ct);
            audit.Record(projectId, m!.Actor, "schedule.draft_discarded", "schedule_revision", draft.Id, new { draft.Number });
            db.ScheduleRevisions.Remove(draft);
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return TypedResults.Ok(await LoadAsync(db, schedule, projectId, ct));
        }).Produces<ScheduleDto>();

        // The timeline: the published packages, and for each flat in their scope the latest submitted visit's result.
        g.MapGet("/schedule/overview", async (Guid projectId, ProjectAccess access, AppDbContext db, ScheduleService schedule, CancellationToken ct) =>
        {
            var (_, err) = await access.RequireAsync(projectId, ProjectRole.Supervisor, SupervisorOnly, ct);
            if (err is not null) return err;
            var published = await schedule.PublishedAsync(projectId, ct);
            if (published is null) return Problems.NotFound("The schedule is not published yet.");
            var set = await schedule.LoadAsync(published.Id, ct);
            var floors = await db.Floors.AsNoTracking().Where(f => f.ProjectId == projectId && f.ArchivedAt == null).OrderBy(f => f.SortOrder)
                .Select(f => new { f.Id, f.Name, Flats = f.Flats.Where(x => x.ArchivedAt == null).OrderBy(x => x.SortOrder).Select(x => new { x.Id, x.Name, x.FloorId, x.LabelX, x.LabelY }).ToList() }).ToListAsync(ct);
            var flats = floors.SelectMany(f => f.Flats).Select(x => new Flat { Id = x.Id, FloorId = x.FloorId, Name = x.Name }).ToList();
            var latest = await LatestChecksAsync(db, projectId, ct);
            var last = await LastSeen.LoadAsync(db, latest.Where(r => r.Seen == SeenState.NotChecked).Select(r => r.FlatId).ToHashSet(), null, ct);
            var drawing = await db.Drawings.AsNoTracking().Where(d => d.ProjectId == projectId && d.Status == DrawingStatus.Published).Select(d => (Guid?)d.Id).SingleOrDefaultAsync(ct);
            var work = await WorkInFlats.LoadAsync(db, schedule, set, drawing, ct);
            var packages = set.Packages.Select(p =>
            {
                var mine = flats.Where(f => work.Has(p, f)).ToList();
                var seen = mine.Select(f =>
                {
                    var rows = latest.Where(r => r.FlatId == f.Id && r.PackageKey == p.Key).ToList();
                    if (rows.Count == 0) return null;
                    // A room the latest visit did not check is as it was last seen.
                    var places = rows.Select(r => (r.Result, r.Seen, Last: r.Seen == SeenState.NotChecked ? last.Of(f.Id, p.Key, r.RoomId)?.Seen : null)).ToList();
                    var worst = ScheduleRules.Worst(places.Select(x => ScheduleRules.Carried(x.Result, x.Last)));
                    return new ScheduleSeen(f.FloorId, f.Id, rows[0].VisitDate, ScheduleRules.Combine(places.Select(x => x.Last ?? x.Seen)), worst,
                        rows.Where(r => r.Result == ScheduleResult.Late).Max(r => r.DaysLate));
                }).Where(x => x is not null).Select(x => x!).ToList();
                return new ScheduleOverviewPackage(p.Key, p.Name, p.Trade, p.StartOn, p.FinishOn, ScheduleDates.Format(p.StartOn, p.StartPrecision),
                    ScheduleDates.Format(p.FinishOn, p.FinishPrecision), mine.Select(f => f.Id).ToList(), seen);
            }).ToList();
            return TypedResults.Ok(new ScheduleOverview(published.Number,
                floors.Select(f => new ScheduleOverviewFloor(f.Id, f.Name, f.Flats.Select(x => new ScheduleOverviewFlat(x.Id, x.Name)).ToList())).ToList(), packages));
        }).Produces<ScheduleOverview>();

        // All late work in the project: the latest submitted visit of each flat, most days late first.
        g.MapGet("/late-work", async (Guid projectId, Guid? packageKey, Guid? floorId, Guid? flatId, ProjectAccess access, AppDbContext db, CancellationToken ct) =>
        {
            var (_, err) = await access.RequireAsync(projectId, ProjectRole.Supervisor, SupervisorOnly, ct);
            if (err is not null) return err;
            var items = (await LatestChecksAsync(db, projectId, ct))
                .Where(r => r.Result == ScheduleResult.Late && r.Decision != FindingDecision.Rejected)
                .Where(r => (packageKey is null || r.PackageKey == packageKey) && (floorId is null || r.FloorId == floorId) && (flatId is null || r.FlatId == flatId))
                .Select(r => new LateWorkItem(r.VisitId, r.VisitDate, r.FloorId, r.Floor, r.FlatId, r.Flat, r.Room, r.PackageKey, r.Package, r.Due, r.DueOn, r.DaysLate ?? 0, r.Seen, r.Decision?.ToString(),
                    r.Group ?? FindingGroup.Deadline, r.UncertainReason))
                .OrderByDescending(i => i.DaysLate).ThenBy(i => i.Floor).ThenBy(i => i.Flat, NaturalOrder.Instance).ToList();
            return TypedResults.Ok(items);
        }).Produces<List<LateWorkItem>>();
    }

    private sealed record LatestCheck(Guid VisitId, DateOnly VisitDate, Guid FloorId, string Floor, Guid FlatId, string Flat, Guid? RoomId, string? Room, Guid PackageKey,
        string Package, string Due, DateOnly DueOn, SeenState Seen, ScheduleResult Result, int? DaysLate, FindingDecision? Decision, FindingGroup? Group, string? UncertainReason);

    /// <summary>The package checks of each flat's latest submitted visit.</summary>
    private static async Task<List<LatestCheck>> LatestChecksAsync(AppDbContext db, Guid projectId, CancellationToken ct)
    {
        var visits = (await db.Visits.AsNoTracking().Where(v => v.ProjectId == projectId && v.Status == ReportStatus.Submitted && v.ScheduleRevisionId != null)
                .Select(v => new { v.Id, v.FlatId, v.VisitDate, v.Number }).ToListAsync(ct))
            .GroupBy(v => v.FlatId).Select(g => g.OrderByDescending(v => v.VisitDate).ThenByDescending(v => v.Number).First()).ToList();
        var ids = visits.Select(v => v.Id).ToList();
        var date = visits.ToDictionary(v => v.Id, v => v.VisitDate);
        var rows = await (from c in db.PackageChecks.AsNoTracking()
                          where ids.Contains(c.VisitId)
                          join p in db.WorkPackages on c.PackageId equals p.Id
                          join f in db.Flats on c.FlatId equals f.Id
                          join fl in db.Floors on f.FloorId equals fl.Id
                          join r in db.Rooms on c.RoomId equals r.Id into rr
                          from r in rr.DefaultIfEmpty()
                          join fi in db.Findings on c.FindingId equals fi.Id into ff
                          from fi in ff.DefaultIfEmpty()
                          select new { c, p, Flat = f.Name, Floor = fl.Name, fl.Id, Room = r == null ? null : r.Name, Finding = fi })
            .ToListAsync(ct);
        return rows.Select(x =>
        {
            var done = x.c.Expected == ExpectedState.Done;
            var dueOn = done ? x.p.FinishOn : x.p.StartOn;
            return new LatestCheck(x.c.VisitId, date[x.c.VisitId], x.Id, x.Floor, x.c.FlatId, x.Flat, x.c.RoomId, x.Room, x.p.Key, x.p.Name,
                ScheduleDates.Format(dueOn, done ? x.p.FinishPrecision : x.p.StartPrecision), dueOn, x.c.Seen, x.c.Result, x.c.DaysLate, x.Finding?.Decision, x.Finding?.Group, x.Finding?.UncertainReason);
        }).ToList();
    }

    /// <summary>Checks the request and writes it into the package (new or existing), its scope, deliverables and dependencies.</summary>
    private static async Task<IResult?> ApplyAsync(AppDbContext db, Guid projectId, ScheduleRevision revision, WorkPackage package, WorkPackageRequest req, bool isNew, CancellationToken ct)
    {
        var drawing = await db.Drawings.AsNoTracking().Where(d => d.ProjectId == projectId && d.Status == DrawingStatus.Published).Select(d => (Guid?)d.Id).SingleOrDefaultAsync(ct);
        if (drawing is null) return Problems.Conflict("Publish the drawing first: the schedule is made on its floors and flats.");
        var name = (req.Name ?? "").Trim();
        if (name.Length is 0 or > 100) return Problems.BadRequest("Give the work package a name of at most 100 characters.");
        if (!Trades.IsKnown(req.Trade ?? "")) return Problems.BadRequest($"Choose a trade: {string.Join(", ", Trades.All.Select(t => t.Code))}.");
        var start = ScheduleDates.Parse(req.Start, finish: false);
        var finish = ScheduleDates.Parse(req.Finish, finish: true);
        if (start is null) return Problems.BadRequest("Planned start: type a year (2027), a month (2027-03) or a day (2027-03-15).");
        if (finish is null) return Problems.BadRequest("Planned finish: type a year (2027), a month (2027-03) or a day (2027-03-31).");
        if (finish.Value.Date < start.Value.Date) return Problems.BadRequest("The planned finish is before the planned start.");
        if (await db.WorkPackages.AnyAsync(p => p.RevisionId == revision.Id && p.Name == name && p.Id != package.Id, ct))
            return Problems.Conflict($"A work package named \"{name}\" is already in the schedule.");

        var floorIds = (req.FloorIds ?? []).Distinct().ToList();
        var flatIds = (req.FlatIds ?? []).Distinct().ToList();
        if (!req.WholeBuilding && floorIds.Count == 0 && flatIds.Count == 0) return Problems.BadRequest("Choose where the work is done: the whole building, floors or flats.");
        var floors = await db.Floors.AsNoTracking().Where(f => f.ProjectId == projectId && f.ArchivedAt == null).Select(f => f.Id).ToListAsync(ct);
        var flats = await db.Flats.AsNoTracking().Where(f => f.ProjectId == projectId && f.ArchivedAt == null).Select(f => f.Id).ToListAsync(ct);
        if (floorIds.Any(f => !floors.Contains(f)) || flatIds.Any(f => !flats.Contains(f))) return Problems.BadRequest("A chosen floor or flat is not in the published drawing.");

        var types = (req.ElementTypes ?? []).Distinct().ToList();
        var layers = (req.Layers ?? []).Distinct().ToList();
        var (typeOptions, layerOptions, _) = await OptionsAsync(db, drawing.Value, ct);
        if (types.FirstOrDefault(t => typeOptions.All(o => o.Value != t)) is { } badType) return Problems.BadRequest($"\"{badType}\" is not planned in the published drawing.");
        if (layers.FirstOrDefault(l => layerOptions.All(o => o.Value != l)) is { } badLayer) return Problems.BadRequest($"\"{badLayer}\" is not a pipe or cable layer of the published drawing.");

        var depKeys = (req.DependsOn ?? []).Distinct().ToList();
        var others = await db.WorkPackages.Where(p => p.RevisionId == revision.Id && p.Id != package.Id).ToListAsync(ct);
        if (depKeys.Contains(package.Key)) return Problems.BadRequest("A work package cannot come after itself.");
        if (depKeys.Any(k => others.All(o => o.Key != k))) return Problems.BadRequest("A chosen previous package is not in the schedule.");
        var depIds = others.Where(o => depKeys.Contains(o.Key)).Select(o => o.Id).ToList();
        var otherIds = others.Select(o => o.Id).ToList();
        var edges = (await db.WorkPackageDependencies.Where(d => otherIds.Contains(d.PackageId)).ToListAsync(ct))
            .Where(d => d.PackageId != package.Id).ToLookup(d => d.PackageId, d => d.DependsOnPackageId);
        // A cycle: one of the packages it comes after already comes after it.
        bool Reaches(Guid from, HashSet<Guid> seen) => from == package.Id || (seen.Add(from) && edges[from].Any(n => Reaches(n, seen)));
        if (depIds.Any(d => Reaches(d, []))) return Problems.BadRequest("These dependencies go round in a circle.");

        (package.Name, package.Trade, package.StartOn, package.StartPrecision, package.FinishOn, package.FinishPrecision) =
            (name, req.Trade!, start.Value.Date, start.Value.Precision, finish.Value.Date, finish.Value.Precision);
        package.SortOrder = req.SortOrder ?? (isNew ? (others.Count == 0 ? 1 : others.Max(o => o.SortOrder) + 1) : package.SortOrder);
        if (isNew) db.WorkPackages.Add(package);
        else
        {
            db.WorkPackageScopes.RemoveRange(await db.WorkPackageScopes.Where(s => s.PackageId == package.Id).ToListAsync(ct));
            db.WorkPackageDeliverables.RemoveRange(await db.WorkPackageDeliverables.Where(d => d.PackageId == package.Id).ToListAsync(ct));
            db.WorkPackageDependencies.RemoveRange(await db.WorkPackageDependencies.Where(d => d.PackageId == package.Id).ToListAsync(ct));
        }
        if (req.WholeBuilding) db.WorkPackageScopes.Add(new WorkPackageScope { Id = Guid.CreateVersion7(), PackageId = package.Id });
        else
        {
            foreach (var f in floorIds) db.WorkPackageScopes.Add(new WorkPackageScope { Id = Guid.CreateVersion7(), PackageId = package.Id, FloorId = f });
            foreach (var f in flatIds) db.WorkPackageScopes.Add(new WorkPackageScope { Id = Guid.CreateVersion7(), PackageId = package.Id, FlatId = f });
        }
        foreach (var t in types) db.WorkPackageDeliverables.Add(new WorkPackageDeliverable { Id = Guid.CreateVersion7(), PackageId = package.Id, ElementType = t });
        foreach (var l in layers) db.WorkPackageDeliverables.Add(new WorkPackageDeliverable { Id = Guid.CreateVersion7(), PackageId = package.Id, LayerName = l });
        foreach (var d in depIds) db.WorkPackageDependencies.Add(new WorkPackageDependency { PackageId = package.Id, DependsOnPackageId = d });
        return null;
    }

    private static object Describe(WorkPackageRequest r) => new { r.Name, r.Trade, r.Start, r.Finish, r.WholeBuilding, r.FloorIds, r.FlatIds, r.ElementTypes, r.Layers, r.DependsOn };

    private static async Task<object> DescribeAsync(AppDbContext db, WorkPackage p, CancellationToken ct) => new
    {
        p.Name, p.Trade, Start = ScheduleDates.Input(p.StartOn, p.StartPrecision), Finish = ScheduleDates.Input(p.FinishOn, p.FinishPrecision),
        Scope = await db.WorkPackageScopes.Where(s => s.PackageId == p.Id).Select(s => new { s.FloorId, s.FlatId }).ToListAsync(ct),
    };

    private static async Task<(List<DeliverableOption> Types, List<DeliverableOption> Layers, List<RunOption> Runs)> OptionsAsync(AppDbContext db, Guid drawingId, CancellationToken ct)
    {
        var types = (await db.ExpectedElements.AsNoTracking().Where(e => e.DrawingId == drawingId).Select(e => e.Type).Distinct().ToListAsync(ct))
            .Where(CheckKeys.IsCompared).Order().Select(t => new DeliverableOption(t, Inspection.Drawings.ElementTypes.Label(t))).ToList();
        var layers = (await db.DrawingLayers.AsNoTracking().Where(l => l.DrawingId == drawingId && (l.Category == "Pipes" || l.Category == "Cables") && l.System != null).ToListAsync(ct))
            .OrderBy(l => l.LayerName).Select(l => new DeliverableOption(l.LayerName, $"{l.LayerName} ({Inspection.Drawings.BuildingSystems.Find(l.System)?.Name ?? l.System})")).ToList();
        return (types, layers, await RunsAsync(db, drawingId, ct));
    }

    /// <summary>
    /// Pipes, ducts and cables by system. A package that picks a layer checks its whole system (see ScheduleRules.KeysOf), so
    /// the editor offers systems, with how much the drawing has and how much of it is inside flats (the only part photos are compared with).
    /// </summary>
    private static async Task<List<RunOption>> RunsAsync(AppDbContext db, Guid drawingId, CancellationToken ct)
    {
        var layers = await db.DrawingLayers.AsNoTracking().Where(l => l.DrawingId == drawingId && (l.Category == "Pipes" || l.Category == "Cables") && l.System != null).ToListAsync(ct);
        var runs = await db.ExpectedElements.AsNoTracking().Where(e => e.DrawingId == drawingId && e.Unit == "m")
            .Select(e => new { e.System, e.FlatId, e.Quantity }).ToListAsync(ct);
        return layers.GroupBy(l => l.System!).Select(g =>
        {
            var s = Inspection.Drawings.BuildingSystems.Find(g.Key);
            var mine = runs.Where(r => r.System == g.Key).ToList();
            var label = s is null ? g.Key : $"{s.Name} {s.RunName}s";
            return new RunOption(g.Key, label, s?.Color ?? "#6b7280", Math.Round(mine.Sum(r => r.Quantity), 1), Math.Round(mine.Where(r => r.FlatId != null).Sum(r => r.Quantity), 1),
                mine.Where(r => r.FlatId != null).Select(r => r.FlatId).Distinct().Count(), g.Select(l => l.LayerName).Order().ToList(),
                g.Select(l => Inspection.Drawings.LayerGuess.Tail(l.LayerName)).Where(t => t.Length > 0).Distinct().Order().ToList());
        }).Where(r => r.LengthM > 0).OrderByDescending(r => r.InFlatsM).ToList();
    }

    private static async Task<ScheduleDto> LoadAsync(AppDbContext db, ScheduleService schedule, Guid projectId, CancellationToken ct)
    {
        var drawing = await db.Drawings.AsNoTracking().Where(d => d.ProjectId == projectId && d.Status == DrawingStatus.Published).Select(d => (Guid?)d.Id).SingleOrDefaultAsync(ct);
        var published = await schedule.PublishedAsync(projectId, ct);
        var draft = await schedule.DraftAsync(projectId, ct);
        var shown = draft ?? published;
        var stagesOf = await schedule.StagesByTradeAsync(projectId, ct);
        var packages = new List<WorkPackageDto>();
        if (shown is not null)
        {
            var set = await schedule.LoadAsync(shown.Id, ct);
            var keyOf = set.Packages.ToDictionary(p => p.Id, p => p.Key);
            var byId = set.Packages.ToDictionary(p => p.Id);
            foreach (var p in set.Packages)
            {
                var scopes = set.Scopes[p.Id].ToList();
                var deps = set.DependsOn[p.Id].Where(byId.ContainsKey).ToList();
                // Plain checks; they do not block publishing.
                var warnings = deps.Where(d => byId[d].FinishOn > p.StartOn)
                    .Select(d => $"Starts before \"{byId[d].Name}\" is planned to finish ({ScheduleDates.Format(byId[d].FinishOn, byId[d].FinishPrecision)}).").ToList();
                if (set.Deliverables[p.Id].Any() is false && stagesOf.GetValueOrDefault(p.Trade, []).Count == 0)
                    warnings.Add("Nothing in the drawing and no stage tells about this trade, so it will always be \"not checked\".");
                packages.Add(new WorkPackageDto(p.Key, p.Name, p.Trade, ScheduleDates.Input(p.StartOn, p.StartPrecision), ScheduleDates.Input(p.FinishOn, p.FinishPrecision),
                    ScheduleDates.Format(p.StartOn, p.StartPrecision), ScheduleDates.Format(p.FinishOn, p.FinishPrecision), p.StartOn, p.FinishOn,
                    scopes.Any(s => s.FloorId is null && s.FlatId is null), scopes.Where(s => s.FloorId != null).Select(s => s.FloorId!.Value).ToList(),
                    scopes.Where(s => s.FlatId != null).Select(s => s.FlatId!.Value).ToList(),
                    set.Deliverables[p.Id].Where(d => d.ElementType != null).Select(d => d.ElementType!).ToList(),
                    set.Deliverables[p.Id].Where(d => d.LayerName != null).Select(d => d.LayerName!).ToList(),
                    deps.Select(d => keyOf[d]).ToList(), p.SortOrder, warnings));
            }
        }
        var (types, layers, runs) = drawing is null ? (new List<DeliverableOption>(), new List<DeliverableOption>(), new List<RunOption>()) : await OptionsAsync(db, drawing.Value, ct);
        var by = published?.PublishedById is { } u ? await db.Users.Where(x => x.Id == u).Select(x => x.DisplayName).SingleOrDefaultAsync(ct) : null;
        return new ScheduleDto(drawing is not null, published?.Number, published?.PublishedAt, by, draft?.Number, packages,
            Trades.All.Select(t => new TradeDto(t.Code, t.Name, stagesOf.GetValueOrDefault(t.Code, []))).ToList(), types, layers, runs);
    }
}
