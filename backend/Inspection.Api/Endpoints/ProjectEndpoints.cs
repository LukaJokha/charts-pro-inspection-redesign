using Inspection.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace Inspection.Api.Endpoints;

public sealed record ProjectSummary(Guid Id, string Name, ProjectRole MyRole, int FloorCount, int FlatCount, int StageCount);
public sealed record FlatDto(Guid Id, Guid FloorId, string Name, int SortOrder, bool HasPhotos);
public sealed record FloorDto(Guid Id, string Name, int SortOrder, IReadOnlyList<FlatDto> Flats);
public sealed record StageDto(Guid Id, string Name, int SortOrder);
public sealed record MemberDto(Guid UserId, string DisplayName, string Email, ProjectRole Role);
public sealed record ProjectDetail(
    Guid Id, string Name, string TimeZone, ProjectRole MyRole,
    IReadOnlyList<FloorDto> Floors, IReadOnlyList<StageDto> Stages, IReadOnlyList<MemberDto> Members,
    bool StagesLocked, int DraftVisitsInProgress,
    /// <summary>The published drawing. Null = floors and flats are typed in by hand.</summary>
    int? DrawingRevision,
    /// <summary>The published work schedule. Null = none yet.</summary>
    int? ScheduleRevision = null,
    /// <summary>False while a project with a drawing has no published schedule: no photos until then.</summary>
    bool PhotosAllowed = true);

public sealed record CreateProjectRequest(string Name, string? TimeZone);
public sealed record NameRequest(string Name);
public sealed record ReorderRequest(IReadOnlyList<Guid> Ids);
public sealed record AddMemberRequest(Guid UserId, ProjectRole? Role);

public static class ProjectEndpoints
{
    public static readonly string[] DefaultStages =
        ["Structure", "Walls and plaster", "Electrical", "Plumbing", "Windows", "Flooring", "Painting", "Fixtures"];

    private const string SupervisorOnly = "Only the project's supervisor can change projects, floors, flats, stages and members.";

    public static void MapProjectEndpoints(this RouteGroupBuilder api)
    {
        var g = api.MapGroup("/projects").WithTags("Projects");

        g.MapGet("/", async (ProjectAccess access, AppDbContext db, CancellationToken ct) =>
        {
            var userId = access.UserId;
            var list = await db.ProjectMembers.AsNoTracking()
                .Where(m => m.UserId == userId)
                .Join(db.Projects, m => m.ProjectId, p => p.Id, (m, p) => new { p, m.Role })
                .OrderBy(x => x.p.Name)
                .Select(x => new ProjectSummary(x.p.Id, x.p.Name, x.Role,
                    db.Floors.Count(f => f.ProjectId == x.p.Id && f.ArchivedAt == null),
                    db.Flats.Count(f => f.ProjectId == x.p.Id && f.ArchivedAt == null),
                    db.Stages.Count(s => s.ProjectId == x.p.Id)))
                .ToListAsync(ct);
            return TypedResults.Ok(list);
        });

        g.MapPost("/", async (CreateProjectRequest req, ProjectAccess access, AppDbContext db, AuditLog audit, TimeProvider time, CancellationToken ct) =>
        {
            var user = await db.Users.SingleAsync(u => u.Id == access.UserId, ct);
            if (!user.CanCreateProjects) return Problems.Forbidden("Only a supervisor can create projects.");
            if (!TryName(req.Name, 200, out var name, out var error)) return error!;
            var tz = string.IsNullOrWhiteSpace(req.TimeZone) ? "Asia/Tbilisi" : req.TimeZone.Trim();
            if (!TimeZoneInfo.TryFindSystemTimeZoneById(tz, out _)) return Problems.BadRequest($"Unknown time zone '{tz}'.");

            var now = time.GetUtcNow();
            var project = new Project { Id = Guid.CreateVersion7(), Name = name, TimeZone = tz, CreatedAt = now, CreatedById = user.Id };
            db.Projects.Add(project);
            db.ProjectMembers.Add(new ProjectMember { ProjectId = project.Id, UserId = user.Id, Role = ProjectRole.Supervisor, AddedAt = now, AddedById = user.Id });
            var stages = DefaultStages.Select((s, i) => new Stage { Id = Guid.CreateVersion7(), ProjectId = project.Id, Name = s, SortOrder = i + 1 }).ToList();
            db.Stages.AddRange(stages);
            var actor = new Actor(user.Id, user.DisplayName, ProjectRole.Supervisor.ToString(), false);
            audit.Record(project.Id, actor, "project.created", "project", project.Id, after: new { project.Name, project.TimeZone, stages = DefaultStages });
            await db.SaveChangesAsync(ct);
            return TypedResults.Created($"/api/v1/projects/{project.Id}", new ProjectSummary(project.Id, project.Name, ProjectRole.Supervisor, 0, 0, stages.Count));
        }).Produces<ProjectSummary>(201);

        g.MapGet("/{projectId:guid}", async (Guid projectId, ProjectAccess access, AppDbContext db, CancellationToken ct) =>
        {
            var (m, err) = await access.RequireAsync(projectId, ct: ct);
            if (err is not null) return err;
            return TypedResults.Ok(await LoadDetailAsync(db, projectId, m!.Role, ct));
        }).Produces<ProjectDetail>();

        g.MapPatch("/{projectId:guid}", async (Guid projectId, NameRequest req, ProjectAccess access, AppDbContext db, AuditLog audit, CancellationToken ct) =>
        {
            var (m, err) = await access.RequireAsync(projectId, ProjectRole.Supervisor, SupervisorOnly, ct);
            if (err is not null) return err;
            if (!TryName(req.Name, 200, out var name, out var error)) return error!;
            var p = await db.Projects.SingleAsync(x => x.Id == projectId, ct);
            audit.Record(projectId, m!.Actor, "project.renamed", "project", projectId, new { p.Name }, new { Name = name });
            p.Name = name;
            await db.SaveChangesAsync(ct);
            return TypedResults.Ok(await LoadDetailAsync(db, projectId, m.Role, ct));
        }).Produces<ProjectDetail>();

        // ----- floors -----

        g.MapPost("/{projectId:guid}/floors", async (Guid projectId, NameRequest req, ProjectAccess access, AppDbContext db, AuditLog audit, TimeProvider time, CancellationToken ct) =>
        {
            var (m, err) = await access.RequireAsync(projectId, ProjectRole.Supervisor, SupervisorOnly, ct);
            if (err is not null) return err;
            if (await HasDrawingAsync(db, projectId, ct)) return FromDrawingProblem;
            if (!TryName(req.Name, 100, out var name, out var error)) return error!;
            if (await db.Floors.AnyAsync(f => f.ProjectId == projectId && f.Name == name, ct))
                return Problems.Conflict($"A floor named \"{name}\" already exists in this project.");
            var order = (await db.Floors.Where(f => f.ProjectId == projectId).MaxAsync(f => (int?)f.SortOrder, ct) ?? 0) + 1;
            var floor = new Floor { Id = Guid.CreateVersion7(), ProjectId = projectId, Name = name, SortOrder = order, CreatedAt = time.GetUtcNow() };
            db.Floors.Add(floor);
            audit.Record(projectId, m!.Actor, "floor.created", "floor", floor.Id, after: new { floor.Name });
            await db.SaveChangesAsync(ct);
            return TypedResults.Created($"/api/v1/projects/{projectId}/floors/{floor.Id}", new FloorDto(floor.Id, floor.Name, floor.SortOrder, []));
        }).Produces<FloorDto>(201);

        g.MapPatch("/{projectId:guid}/floors/{floorId:guid}", async (Guid projectId, Guid floorId, NameRequest req, ProjectAccess access, AppDbContext db, AuditLog audit, CancellationToken ct) =>
        {
            var (m, err) = await access.RequireAsync(projectId, ProjectRole.Supervisor, SupervisorOnly, ct);
            if (err is not null) return err;
            if (await HasDrawingAsync(db, projectId, ct)) return FromDrawingProblem;
            var floor = await db.Floors.SingleOrDefaultAsync(f => f.Id == floorId && f.ProjectId == projectId, ct);
            if (floor is null) return Problems.NotFound("Floor not found.");
            if (!TryName(req.Name, 100, out var name, out var error)) return error!;
            if (await db.Floors.AnyAsync(f => f.ProjectId == projectId && f.Name == name && f.Id != floorId, ct))
                return Problems.Conflict($"A floor named \"{name}\" already exists in this project.");
            audit.Record(projectId, m!.Actor, "floor.renamed", "floor", floorId, new { floor.Name }, new { Name = name });
            floor.Name = name;
            await db.SaveChangesAsync(ct);
            return TypedResults.Ok(new FloorDto(floor.Id, floor.Name, floor.SortOrder, []));
        }).Produces<FloorDto>();

        g.MapDelete("/{projectId:guid}/floors/{floorId:guid}", async (Guid projectId, Guid floorId, ProjectAccess access, AppDbContext db, AuditLog audit, CancellationToken ct) =>
        {
            var (m, err) = await access.RequireAsync(projectId, ProjectRole.Supervisor, SupervisorOnly, ct);
            if (err is not null) return err;
            if (await HasDrawingAsync(db, projectId, ct)) return FromDrawingProblem;
            var floor = await db.Floors.Include(f => f.Flats).SingleOrDefaultAsync(f => f.Id == floorId && f.ProjectId == projectId, ct);
            if (floor is null) return Problems.NotFound("Floor not found.");
            var flatIds = floor.Flats.Select(f => f.Id).ToList();
            if (await db.Visits.AnyAsync(v => flatIds.Contains(v.FlatId), ct))
                return Problems.Conflict($"\"{floor.Name}\" has flats with photos, so it cannot be deleted. You can rename it.");
            audit.Record(projectId, m!.Actor, "floor.deleted", "floor", floorId, new { floor.Name, flats = floor.Flats.Select(f => f.Name) });
            db.Flats.RemoveRange(floor.Flats);
            db.Floors.Remove(floor);
            await db.SaveChangesAsync(ct);
            return TypedResults.NoContent();
        });

        // ----- flats -----

        g.MapPost("/{projectId:guid}/floors/{floorId:guid}/flats", async (Guid projectId, Guid floorId, NameRequest req, ProjectAccess access, AppDbContext db, AuditLog audit, TimeProvider time, CancellationToken ct) =>
        {
            var (m, err) = await access.RequireAsync(projectId, ProjectRole.Supervisor, SupervisorOnly, ct);
            if (err is not null) return err;
            if (await HasDrawingAsync(db, projectId, ct)) return FromDrawingProblem;
            var floor = await db.Floors.SingleOrDefaultAsync(f => f.Id == floorId && f.ProjectId == projectId, ct);
            if (floor is null) return Problems.NotFound("Floor not found.");
            if (!TryName(req.Name, 100, out var name, out var error)) return error!;
            if (await db.Flats.AnyAsync(f => f.FloorId == floorId && f.Name == name, ct))
                return Problems.Conflict($"A flat named \"{name}\" already exists on {floor.Name}.");
            var order = (await db.Flats.Where(f => f.FloorId == floorId).MaxAsync(f => (int?)f.SortOrder, ct) ?? 0) + 1;
            var flat = new Flat { Id = Guid.CreateVersion7(), ProjectId = projectId, FloorId = floorId, Name = name, SortOrder = order, CreatedAt = time.GetUtcNow() };
            db.Flats.Add(flat);
            audit.Record(projectId, m!.Actor, "flat.created", "flat", flat.Id, after: new { flat.Name, floor = floor.Name });
            await db.SaveChangesAsync(ct);
            return TypedResults.Created($"/api/v1/projects/{projectId}/flats/{flat.Id}", new FlatDto(flat.Id, floorId, flat.Name, flat.SortOrder, false));
        }).Produces<FlatDto>(201);

        g.MapPatch("/{projectId:guid}/flats/{flatId:guid}", async (Guid projectId, Guid flatId, NameRequest req, ProjectAccess access, AppDbContext db, AuditLog audit, CancellationToken ct) =>
        {
            var (m, err) = await access.RequireAsync(projectId, ProjectRole.Supervisor, SupervisorOnly, ct);
            if (err is not null) return err;
            if (await HasDrawingAsync(db, projectId, ct)) return FromDrawingProblem;
            var flat = await db.Flats.SingleOrDefaultAsync(f => f.Id == flatId && f.ProjectId == projectId, ct);
            if (flat is null) return Problems.NotFound("Flat not found.");
            if (!TryName(req.Name, 100, out var name, out var error)) return error!;
            if (await db.Flats.AnyAsync(f => f.FloorId == flat.FloorId && f.Name == name && f.Id != flatId, ct))
                return Problems.Conflict($"A flat named \"{name}\" already exists on this floor.");
            audit.Record(projectId, m!.Actor, "flat.renamed", "flat", flatId, new { flat.Name }, new { Name = name });
            flat.Name = name;
            await db.SaveChangesAsync(ct);
            var hasPhotos = await db.Visits.AnyAsync(v => v.FlatId == flatId, ct);
            return TypedResults.Ok(new FlatDto(flat.Id, flat.FloorId, flat.Name, flat.SortOrder, hasPhotos));
        }).Produces<FlatDto>();

        g.MapDelete("/{projectId:guid}/flats/{flatId:guid}", async (Guid projectId, Guid flatId, ProjectAccess access, AppDbContext db, AuditLog audit, CancellationToken ct) =>
        {
            var (m, err) = await access.RequireAsync(projectId, ProjectRole.Supervisor, SupervisorOnly, ct);
            if (err is not null) return err;
            if (await HasDrawingAsync(db, projectId, ct)) return FromDrawingProblem;
            var flat = await db.Flats.SingleOrDefaultAsync(f => f.Id == flatId && f.ProjectId == projectId, ct);
            if (flat is null) return Problems.NotFound("Flat not found.");
            if (await db.Visits.AnyAsync(v => v.FlatId == flatId, ct))
                return Problems.Conflict($"Flat \"{flat.Name}\" already has photos, so it cannot be deleted. You can rename it.");
            audit.Record(projectId, m!.Actor, "flat.deleted", "flat", flatId, new { flat.Name });
            db.Flats.Remove(flat);
            await db.SaveChangesAsync(ct);
            return TypedResults.NoContent();
        });

        // ----- stages (rename, reorder, extend — until the first report is submitted) -----

        g.MapPost("/{projectId:guid}/stages", async (Guid projectId, NameRequest req, ProjectAccess access, AppDbContext db, AuditLog audit, CancellationToken ct) =>
        {
            var (m, err) = await access.RequireAsync(projectId, ProjectRole.Supervisor, SupervisorOnly, ct);
            if (err is not null) return err;
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            await db.Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM projects WHERE id = {projectId} FOR UPDATE", ct);
            if (await StagesLockedAsync(db, projectId, ct)) return StagesLockedProblem;
            if (!TryName(req.Name, 100, out var name, out var error)) return error!;
            if (await StageNameExistsAsync(db, projectId, name, null, ct))
                return Problems.Conflict($"A stage named \"{name}\" already exists.");
            var order = (await db.Stages.Where(s => s.ProjectId == projectId).MaxAsync(s => (int?)s.SortOrder, ct) ?? 0) + 1;
            var stage = new Stage { Id = Guid.CreateVersion7(), ProjectId = projectId, Name = name, SortOrder = order };
            db.Stages.Add(stage);
            audit.Record(projectId, m!.Actor, "stage.created", "stage", stage.Id, after: new { stage.Name, stage.SortOrder });
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return TypedResults.Created($"/api/v1/projects/{projectId}/stages/{stage.Id}", new StageDto(stage.Id, stage.Name, stage.SortOrder));
        }).Produces<StageDto>(201);

        g.MapPatch("/{projectId:guid}/stages/{stageId:guid}", async (Guid projectId, Guid stageId, NameRequest req, ProjectAccess access, AppDbContext db, AuditLog audit, CancellationToken ct) =>
        {
            var (m, err) = await access.RequireAsync(projectId, ProjectRole.Supervisor, SupervisorOnly, ct);
            if (err is not null) return err;
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            await db.Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM projects WHERE id = {projectId} FOR UPDATE", ct);
            if (await StagesLockedAsync(db, projectId, ct)) return StagesLockedProblem;
            var stage = await db.Stages.SingleOrDefaultAsync(s => s.Id == stageId && s.ProjectId == projectId, ct);
            if (stage is null) return Problems.NotFound("Stage not found.");
            if (!TryName(req.Name, 100, out var name, out var error)) return error!;
            if (await StageNameExistsAsync(db, projectId, name, stageId, ct))
                return Problems.Conflict($"A stage named \"{name}\" already exists.");
            audit.Record(projectId, m!.Actor, "stage.renamed", "stage", stageId, new { stage.Name }, new { Name = name });
            stage.Name = name;
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return TypedResults.Ok(new StageDto(stage.Id, stage.Name, stage.SortOrder));
        }).Produces<StageDto>();

        g.MapPut("/{projectId:guid}/stages/order", async (Guid projectId, ReorderRequest req, ProjectAccess access, AppDbContext db, AuditLog audit, CancellationToken ct) =>
        {
            var (m, err) = await access.RequireAsync(projectId, ProjectRole.Supervisor, SupervisorOnly, ct);
            if (err is not null) return err;
            if (await StagesLockedAsync(db, projectId, ct)) return StagesLockedProblem;
            var stages = await db.Stages.Where(s => s.ProjectId == projectId).ToListAsync(ct);
            if (req.Ids is null || req.Ids.Count != stages.Count || !stages.Select(s => s.Id).ToHashSet().SetEquals(req.Ids))
                return Problems.BadRequest("Send every stage id of the project exactly once, in the new order.");
            var before = stages.OrderBy(s => s.SortOrder).Select(s => s.Name).ToList();
            for (var i = 0; i < req.Ids.Count; i++) stages.Single(s => s.Id == req.Ids[i]).SortOrder = i + 1;
            audit.Record(projectId, m!.Actor, "stages.reordered", "project", projectId, before, stages.OrderBy(s => s.SortOrder).Select(s => s.Name));
            await db.SaveChangesAsync(ct);
            return TypedResults.Ok(stages.OrderBy(s => s.SortOrder).Select(s => new StageDto(s.Id, s.Name, s.SortOrder)).ToList());
        }).Produces<List<StageDto>>();

        // ----- members -----

        g.MapGet("/{projectId:guid}/members", async (Guid projectId, ProjectAccess access, AppDbContext db, CancellationToken ct) =>
        {
            var (_, err) = await access.RequireAsync(projectId, ct: ct);
            if (err is not null) return err;
            return TypedResults.Ok(await LoadMembersAsync(db, projectId, ct));
        }).Produces<List<MemberDto>>();

        g.MapPost("/{projectId:guid}/members", async (Guid projectId, AddMemberRequest req, ProjectAccess access, AppDbContext db, AuditLog audit, TimeProvider time, CancellationToken ct) =>
        {
            var (m, err) = await access.RequireAsync(projectId, ProjectRole.Supervisor, SupervisorOnly, ct);
            if (err is not null) return err;
            if (req.Role is { } asked && !Enum.IsDefined(asked)) return Problems.BadRequest("The role must be Employee or Supervisor.");
            var user = await db.Users.SingleOrDefaultAsync(u => u.Id == req.UserId, ct);
            if (user is null) return Problems.NotFound("User not found.");
            if (await db.ProjectMembers.AnyAsync(x => x.ProjectId == projectId && x.UserId == req.UserId, ct))
                return Problems.Conflict($"{user.DisplayName} is already a member of this project.");
            var role = req.Role ?? ProjectRole.Employee;
            db.ProjectMembers.Add(new ProjectMember { ProjectId = projectId, UserId = user.Id, Role = role, AddedAt = time.GetUtcNow(), AddedById = m!.UserId });
            audit.Record(projectId, m.Actor, "member.assigned", "user", user.Id, after: new { user.DisplayName, role });
            await db.SaveChangesAsync(ct);
            return TypedResults.Created($"/api/v1/projects/{projectId}/members", new MemberDto(user.Id, user.DisplayName, user.Email ?? "", role));
        }).Produces<MemberDto>(201);
    }

    private static readonly IResult FromDrawingProblem =
        Problems.Conflict("Floors and flats come from the published drawing. Change them by uploading a new revision.");

    private static Task<bool> HasDrawingAsync(AppDbContext db, Guid projectId, CancellationToken ct) =>
        db.Drawings.AnyAsync(d => d.ProjectId == projectId && d.Status == DrawingStatus.Published, ct);

    private static readonly IResult StagesLockedProblem =
        Problems.Conflict("The stage list is fixed once the first report of the project has been submitted.");

    // Match the analyser's ordinal comparison even for non-ASCII stage names.
    private static async Task<bool> StageNameExistsAsync(AppDbContext db, Guid projectId, string name, Guid? except, CancellationToken ct)
    {
        var names = await db.Stages.Where(s => s.ProjectId == projectId && s.Id != except).Select(s => s.Name).ToListAsync(ct);
        return names.Contains(name, StringComparer.OrdinalIgnoreCase);
    }

    private static Task<bool> StagesLockedAsync(AppDbContext db, Guid projectId, CancellationToken ct) =>
        db.Visits.AnyAsync(v => v.ProjectId == projectId && v.Status == ReportStatus.Submitted, ct);

    private static Task<List<MemberDto>> LoadMembersAsync(AppDbContext db, Guid projectId, CancellationToken ct) =>
        db.ProjectMembers.AsNoTracking().Where(m => m.ProjectId == projectId)
            .OrderBy(m => m.Role).ThenBy(m => m.User!.DisplayName)
            .Select(m => new MemberDto(m.UserId, m.User!.DisplayName, m.User.Email ?? "", m.Role))
            .ToListAsync(ct);

    internal static async Task<ProjectDetail> LoadDetailAsync(AppDbContext db, Guid projectId, ProjectRole role, CancellationToken ct)
    {
        var p = await db.Projects.AsNoTracking().SingleAsync(x => x.Id == projectId, ct);
        var floors = await db.Floors.AsNoTracking().Where(f => f.ProjectId == projectId && f.ArchivedAt == null).Include(f => f.Flats.Where(x => x.ArchivedAt == null))
            .OrderBy(f => f.SortOrder).ToListAsync(ct);
        var flatsWithPhotos = (await db.Visits.AsNoTracking().Where(v => v.ProjectId == projectId).Select(v => v.FlatId).Distinct().ToListAsync(ct)).ToHashSet();
        var stages = await db.Stages.AsNoTracking().Where(s => s.ProjectId == projectId).OrderBy(s => s.SortOrder)
            .Select(s => new StageDto(s.Id, s.Name, s.SortOrder)).ToListAsync(ct);
        var drafts = await db.Visits.CountAsync(v => v.ProjectId == projectId && v.Status == ReportStatus.Draft, ct);
        return new ProjectDetail(p.Id, p.Name, p.TimeZone, role,
            floors.Select(f => new FloorDto(f.Id, f.Name, f.SortOrder,
                f.Flats.OrderBy(x => x.SortOrder).Select(x => new FlatDto(x.Id, f.Id, x.Name, x.SortOrder, flatsWithPhotos.Contains(x.Id))).ToList())).ToList(),
            stages,
            await LoadMembersAsync(db, projectId, ct),
            await StagesLockedAsync(db, projectId, ct),
            drafts,
            await db.Drawings.Where(d => d.ProjectId == projectId && d.Status == DrawingStatus.Published).Select(d => (int?)d.Revision).SingleOrDefaultAsync(ct),
            await db.ScheduleRevisions.Where(r => r.ProjectId == projectId && r.Status == ScheduleStatus.Published).MaxAsync(r => (int?)r.Number, ct),
            !(await db.Drawings.AnyAsync(d => d.ProjectId == projectId && d.Status == DrawingStatus.Published, ct)
              && !await db.ScheduleRevisions.AnyAsync(r => r.ProjectId == projectId && r.Status == ScheduleStatus.Published, ct)));
    }

    internal static bool TryName(string? raw, int max, out string name, out IResult? error)
    {
        name = (raw ?? "").Trim();
        error = null;
        if (name.Length == 0) error = Problems.BadRequest("A name is required.");
        else if (name.Length > max) error = Problems.BadRequest($"Names can be at most {max} characters.");
        return error is null;
    }
}
