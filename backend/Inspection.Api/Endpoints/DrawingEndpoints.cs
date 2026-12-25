using Inspection.Api.Data;
using Inspection.Api.DrawingImport;
using Inspection.Api.Photos;
using Inspection.Api.Reports;
using Inspection.Drawings;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Inspection.Api.Endpoints;

public sealed record DrawingDto(Guid Id, int Revision, string FileName, long SizeBytes, string Sha256, DrawingStatus Status, string? StatusReason,
    string UploadedBy, DateTimeOffset UploadedAt, string? PublishedBy, DateTimeOffset? PublishedAt);

public sealed record ReviewFloor(string Key, string Name, double? Elevation, double? Height, bool Skip, int FlatCount, int RoomCount);
public sealed record ReviewLayer(string Name, string Category, string? System, string Lines, LayerInfo Info);
public sealed record ReviewBlock(string Name, string? Type, bool Ignored, int Count, IReadOnlyList<string> Systems);

/// <summary>Counts of planned work in one place, for a quick check.</summary>
public sealed record ReviewCount(string Where, string System, string Type, string Unit, double Quantity);
/// <summary>An existing flat or room that the supervisor can say "this is the same one as".</summary>
public sealed record ExistingPlace(Guid Id, string Where, string Name, bool Archived);
/// <param name="Place">Draft flat or room id.</param>
/// <param name="Existing">The existing flat or room it continues; null = new.</param>
public sealed record PlaceMatch(string Place, Guid? Existing, string? ExistingName);

public sealed record DrawingReviewDto(
    DrawingDto Drawing, int Version, double UnitToMetres, double? BuildingHeight,
    IReadOnlyList<ReviewFloor> Floors, IReadOnlyList<ReviewLayer> Layers, IReadOnlyList<ReviewBlock> Blocks,
    IReadOnlyList<string> Blockers, IReadOnlyList<string> Flags, IReadOnlyList<DrawingChange> Changes,
    IReadOnlyList<ReviewCount> Counts, IReadOnlyList<PlaceMatch> Matches, IReadOnlyList<ExistingPlace> Existing,
    IReadOnlyList<string> Categories, IReadOnlyList<SystemDto> Systems, IReadOnlyList<string> ElementTypes, IReadOnlyList<string> LineKinds);

public sealed record FloorInput(string Key, string Name, double? Elevation, double? Height, bool Skip);
public sealed record FloorsRequest(int Version, IReadOnlyList<FloorInput> Floors);
public sealed record LayerInput(string Name, string Category, string? System, string Lines);
public sealed record BlockInput(string Name, string? Type, bool Ignored);
public sealed record MappingRequest(int Version, double UnitToMetres, IReadOnlyList<LayerInput> Layers, IReadOnlyList<BlockInput> Blocks);

public enum PlaceEditKind { Rename, Merge, Split, Delete, Link }

/// <summary>One correction to the flats or rooms of a floor.</summary>
/// <param name="Places">Rename, Split, Delete, Link: one id. Merge: two or more; the first keeps its name.</param>
/// <param name="Line">Split: [x1, y1, x2, y2] in 0–1 coordinates.</param>
/// <param name="Existing">Link: the existing flat or room this one continues; null = it is a new one.</param>
public sealed record PlaceEditRequest(int Version, PlaceEditKind Kind, string Floor, IReadOnlyList<Guid> Places, string? Name, double[]? Line, Guid? Existing);
public sealed record PublishRequest(int Version);

/// <summary>Multipart form (documentation only).</summary>
public sealed class UploadDrawingForm
{
    public IFormFile File { get; set; } = null!;
}

public static class DrawingEndpoints
{
    private const string SupervisorOnly = "Only the project's supervisor can upload and change drawings.";

    public static void MapDrawingEndpoints(this RouteGroupBuilder api)
    {
        var g = api.MapGroup("/projects/{projectId:guid}/drawings").WithTags("Drawings");

        g.MapPost("/", UploadAsync)
            .Accepts<UploadDrawingForm>("multipart/form-data")
            .Produces<DrawingDto>(201)
            .WithMetadata(new RequestSizeLimitAttribute(260L * 1024 * 1024), new RequestFormLimitsAttribute { MultipartBodyLengthLimit = 260L * 1024 * 1024 })
            .DisableAntiforgery();

        g.MapGet("/", async (Guid projectId, ProjectAccess access, AppDbContext db, CancellationToken ct) =>
        {
            var (_, err) = await access.RequireAsync(projectId, ProjectRole.Supervisor, SupervisorOnly, ct);
            if (err is not null) return err;
            return TypedResults.Ok(await Dtos(db, db.Drawings.Where(d => d.ProjectId == projectId).OrderByDescending(d => d.Revision)).ToListAsync(ct));
        }).Produces<List<DrawingDto>>();

        g.MapGet("/{drawingId:guid}", async (Guid projectId, Guid drawingId, ProjectAccess access, AppDbContext db, CancellationToken ct) =>
        {
            var (_, err) = await access.RequireAsync(projectId, ProjectRole.Supervisor, SupervisorOnly, ct);
            if (err is not null) return err;
            var dto = await Dtos(db, db.Drawings.Where(d => d.Id == drawingId && d.ProjectId == projectId)).SingleOrDefaultAsync(ct);
            return dto is null ? Problems.NotFound("Drawing not found.") : TypedResults.Ok(dto);
        }).Produces<DrawingDto>();

        g.MapGet("/{drawingId:guid}/file", async (Guid projectId, Guid drawingId, ProjectAccess access, AppDbContext db, IPhotoStorage storage, CancellationToken ct) =>
        {
            var (_, err) = await access.RequireAsync(projectId, ProjectRole.Supervisor, SupervisorOnly, ct);
            if (err is not null) return err;
            var name = await db.Drawings.Where(d => d.Id == drawingId && d.ProjectId == projectId).Select(d => d.FileName).SingleOrDefaultAsync(ct);
            if (name is null || await storage.ReadDrawingAsync(drawingId, ct) is not { } bytes) return Problems.NotFound("Drawing not found.");
            return TypedResults.File(bytes, "application/octet-stream", name);
        }).Produces(200, contentType: "application/octet-stream");

        g.MapGet("/{drawingId:guid}/review", async (Guid projectId, Guid drawingId, ProjectAccess access, AppDbContext db, CancellationToken ct) =>
        {
            var (_, err) = await access.RequireAsync(projectId, ProjectRole.Supervisor, SupervisorOnly, ct);
            if (err is not null) return err;
            var drawing = await db.Drawings.AsNoTracking().SingleOrDefaultAsync(d => d.Id == drawingId && d.ProjectId == projectId, ct);
            if (drawing is null) return Problems.NotFound("Drawing not found.");
            return drawing.DraftJson is null ? Problems.Conflict("This drawing has not been read yet.") : TypedResults.Ok(await ReviewAsync(db, drawing, ct));
        }).Produces<DrawingReviewDto>();

        // The plan of one floor as read, with the corrections made so far.
        g.MapGet("/{drawingId:guid}/floors/{key}/plan", async (Guid projectId, Guid drawingId, string key, ProjectAccess access, AppDbContext db, CancellationToken ct) =>
        {
            var (_, err) = await access.RequireAsync(projectId, ProjectRole.Supervisor, SupervisorOnly, ct);
            if (err is not null) return err;
            var json = await db.Drawings.Where(d => d.Id == drawingId && d.ProjectId == projectId).Select(d => d.DraftJson).SingleOrDefaultAsync(ct);
            var floor = json is null ? null : Json.Deserialize<Draft>(json)!.Floors.FirstOrDefault(f => f.Key == key);
            return floor is null ? Problems.NotFound("Floor not found in this drawing.") : TypedResults.Ok(Plans.OfDraft(floor));
        }).Produces<FloorPlan>();

        // Layers, blocks and unit: the file is read again, because other things may be on the plan now.
        g.MapPut("/{drawingId:guid}/mapping", (Guid projectId, Guid drawingId, MappingRequest req, ProjectAccess access, AppDbContext db, AuditLog audit, DrawingSignal signal, CancellationToken ct) =>
            EditAsync(projectId, drawingId, req.Version, access, db, ct, async (m, drawing, draft) =>
            {
                if (req.Layers is null || req.Blocks is null) return Problems.BadRequest("Layers and blocks are required.");
                var floors = Json.Deserialize<List<FloorRegion>>(drawing.FloorsJson!)!;
                var mapping = new DrawingMapping(req.UnitToMetres, floors, req.Layers.Select(l => new LayerMapping(l.Name, l.Category, l.System, l.Lines)).ToList(),
                    req.Blocks.Select(b => new BlockMapping(b.Name, b.Type, b.Ignored)).ToList());
                if (mapping.Problems().ToList() is { Count: > 0 } problems) return Problems.BadRequest(string.Join(" ", problems.Take(5)));

                var layers = await db.DrawingLayers.Where(l => l.DrawingId == drawingId).ToDictionaryAsync(l => l.LayerName, ct);
                foreach (var l in req.Layers)
                    if (layers.TryGetValue(l.Name, out var row)) (row.Category, row.System, row.Lines) = (l.Category, LayerCategory.HasElements(l.Category) ? l.System : null, l.Lines);
                    else return Problems.BadRequest($"There is no layer '{l.Name}' in this drawing.");
                var blocks = await db.DrawingBlocks.Where(b => b.DrawingId == drawingId).ToDictionaryAsync(b => b.BlockName, ct);
                foreach (var b in req.Blocks)
                    if (blocks.TryGetValue(b.Name, out var row)) (row.ElementType, row.Ignored) = (b.Ignored ? null : b.Type, b.Ignored);
                    else return Problems.BadRequest($"There is no block '{b.Name}' in this drawing.");
                drawing.UnitToMetres = req.UnitToMetres;
                ReadAgain(drawing);
                audit.Record(projectId, m.Actor, "drawing.mapping_changed", "drawing", drawingId, after: new { drawing.Revision });
                return null;
            }, signal)).Produces<DrawingDto>();

        // Names, order, heights: applied at once. Leaving a floor out, or taking it back in, reads the file again.
        g.MapPut("/{drawingId:guid}/floors", (Guid projectId, Guid drawingId, FloorsRequest req, ProjectAccess access, AppDbContext db, AuditLog audit, DrawingSignal signal, CancellationToken ct) =>
            EditAsync(projectId, drawingId, req.Version, access, db, ct, (m, drawing, draft) =>
            {
                var regions = Json.Deserialize<List<FloorRegion>>(drawing.FloorsJson!)!;
                IResult? Bad(string text) => Problems.BadRequest(text);
                if (req.Floors is null || req.Floors.Count != regions.Count || !regions.Select(r => r.Key).ToHashSet().SetEquals(req.Floors.Select(f => f.Key)))
                    return Task.FromResult(Bad("Send every floor of the drawing exactly once, in the order from the lowest to the highest."));
                foreach (var f in req.Floors)
                {
                    if (f.Skip) continue;
                    if (string.IsNullOrWhiteSpace(f.Name) || f.Name.Trim().Length > 100) return Task.FromResult(Bad("Every floor needs a name of at most 100 characters."));
                    if (f.Height is { } h && h is not (> 0.5 and < 50)) return Task.FromResult(Bad($"{f.Name}: the floor height must be between 0.5 and 50 m."));
                    if (f.Elevation is { } e && e is not (> -200 and < 1000)) return Task.FromResult(Bad($"{f.Name}: the elevation is not possible."));
                }
                if (req.Floors.All(f => f.Skip)) return Task.FromResult(Bad("At least one floor is needed."));
                var updated = req.Floors.Select(f => regions.Single(r => r.Key == f.Key) with { Name = (f.Name ?? "").Trim(), Elevation = f.Elevation, Height = f.Height, Skip = f.Skip }).ToList();
                drawing.FloorsJson = Json.Serialize(updated);
                if (updated.Any(u => regions.Single(r => r.Key == u.Key).Skip != u.Skip)) ReadAgain(drawing);
                else
                    drawing.DraftJson = Json.Serialize(draft with
                    {
                        Floors = updated.Where(u => !u.Skip).Select(u => draft.Floors.Single(d => d.Key == u.Key) with { Name = u.Name, Elevation = u.Elevation, Height = u.Height }).ToList(),
                    });
                audit.Record(projectId, m.Actor, "drawing.floors_changed", "drawing", drawingId, after: new { drawing.Revision, floors = req.Floors });
                return Task.FromResult<IResult?>(null);
            }, signal)).Produces<DrawingDto>();

        MapPlaces(g, "flats", f => f.Flats, (f, p) => f with { Flats = p });
        MapPlaces(g, "rooms", f => f.Rooms, (f, p) => f with { Rooms = p });

        g.MapPost("/{drawingId:guid}/publish", async (Guid projectId, Guid drawingId, PublishRequest req, ProjectAccess access, AppDbContext db, ElementChecks checks, AuditLog audit, TimeProvider time, CancellationToken ct) =>
        {
            var (m, err) = await access.RequireAsync(projectId, ProjectRole.Supervisor, SupervisorOnly, ct);
            if (err is not null) return err;
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            await db.Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM projects WHERE id = {projectId} FOR UPDATE", ct);
            var drawing = await db.Drawings.SingleOrDefaultAsync(d => d.Id == drawingId && d.ProjectId == projectId, ct);
            if (drawing is null) return Problems.NotFound("Drawing not found.");
            if (drawing.Status != DrawingStatus.ReadyForReview) return Problems.Conflict("Only a drawing that is ready for review can be published.");
            if (drawing.DraftVersion != req.Version) return Problems.Conflict("The drawing changed since you opened it. Check it again.");
            var current = await db.Drawings.SingleOrDefaultAsync(d => d.ProjectId == projectId && d.Status == DrawingStatus.Published, ct);
            if (current?.Revision > drawing.Revision) return Problems.Conflict($"Revision {current.Revision} is already published, and it is newer than this one.");

            var draft = Json.Deserialize<Draft>(drawing.DraftJson!)!;
            if (DraftReview.Blockers(draft) is { Count: > 0 } blockers) return Problems.Conflict("Cannot publish yet: " + string.Join(" ", blockers.Take(5)));
            var now = await CurrentBuilding.LoadAsync(db, projectId, ct);
            var match = BuildingMatcher.Match(draft, now);
            var changes = DraftReview.Changes(match, now);
            var at = time.GetUtcNow();
            if (current is not null) current.Status = DrawingStatus.Superseded;
            drawing.Status = DrawingStatus.Published;
            drawing.PublishedAt = at;
            drawing.PublishedById = m!.UserId;
            await DrawingPublisher.ApplyAsync(db, drawing, draft, match, now, at, ct);
            audit.Record(projectId, m.Actor, "drawing.published", "drawing", drawingId, current is null ? null : new { current.Revision },
                new { drawing.Revision, drawing.FileName, changes = changes.Where(c => c.What != "Element") });
            // Open visits go on with the new revision; submitted reports keep the one they were made with.
            foreach (var visit in await db.Visits.Where(v => v.ProjectId == projectId && v.Status == ReportStatus.Draft).ToListAsync(ct)) visit.DrawingId = drawingId;
            await db.SaveChangesAsync(ct);
            await checks.RecomputeDraftsAsync(db.Visits.Where(v => v.ProjectId == projectId), ct);
            await tx.CommitAsync(ct);
            return TypedResults.Ok(await Dtos(db, db.Drawings.Where(d => d.Id == drawingId)).SingleAsync(ct));
        }).Produces<DrawingDto>();
    }

    private static void MapPlaces(RouteGroupBuilder g, string what, Func<DraftFloor, IReadOnlyList<DraftPlace>> get, Func<DraftFloor, IReadOnlyList<DraftPlace>, DraftFloor> set)
    {
        var one = what[..^1];
        g.MapPost($"/{{drawingId:guid}}/{what}", (Guid projectId, Guid drawingId, PlaceEditRequest req, ProjectAccess access, AppDbContext db, AuditLog audit, CancellationToken ct) =>
            EditAsync(projectId, drawingId, req.Version, access, db, ct, async (m, drawing, draft) =>
            {
                var floor = draft.Floors.FirstOrDefault(f => f.Key == req.Floor);
                if (floor is null) return Problems.NotFound("Floor not found in this drawing.");
                var places = get(floor).ToList();
                var chosen = (req.Places ?? []).Distinct().Select(id => places.FirstOrDefault(p => p.Id == id)).ToList();
                if (chosen.Count == 0 || chosen.Contains(null)) return Problems.NotFound($"Choose a {one} of this floor.");
                var first = chosen[0]!;
                var at = places.IndexOf(first);
                switch (req.Kind)
                {
                    case PlaceEditKind.Rename:
                        if (!ProjectEndpoints.TryName(req.Name, 100, out var name, out var error)) return error;
                        places[at] = first with { Name = name };
                        break;
                    case PlaceEditKind.Merge:
                        if (chosen.Count < 2) return Problems.BadRequest($"Choose two or more {what} to merge.");
                        places[at] = PlaceEditing.Merge(chosen!);
                        places.RemoveAll(p => p.Id != first.Id && chosen.Any(c => c!.Id == p.Id));
                        break;
                    case PlaceEditKind.Split:
                        if (req.Line is not { Length: 4 } l || l.Any(v => !double.IsFinite(v))) return Problems.BadRequest("Draw the line to cut along.");
                        if (PlaceEditing.Split(first, new(l[0] * floor.Width, l[1] * floor.Depth), new(l[2] * floor.Width, l[3] * floor.Depth)) is not { } parts)
                            return Problems.BadRequest($"That line does not divide the {one}.");
                        places[at] = parts.Kept;
                        places.Insert(at + 1, parts.New);
                        break;
                    case PlaceEditKind.Delete:
                        places.Remove(first);
                        break;
                    case PlaceEditKind.Link:
                        if (req.Existing is { } existing && !(one == "flat" ? await db.Flats.AnyAsync(f => f.Id == existing && f.ProjectId == projectId, ct)
                            : await db.Rooms.AnyAsync(r => r.Id == existing && r.ProjectId == projectId, ct))) return Problems.NotFound($"That {one} does not exist in this project.");
                        places[at] = first with { Link = req.Existing, LinkSet = true };
                        // One existing flat continues as one flat only.
                        if (req.Existing is not null)
                            for (int i = 0; i < places.Count; i++) if (i != at && places[i].Link == req.Existing) places[i] = places[i] with { Link = null, LinkSet = false };
                        break;
                    default: return Problems.BadRequest("Unknown change.");
                }
                drawing.DraftJson = Json.Serialize(draft with { Floors = draft.Floors.Select(f => f.Key == floor.Key ? set(f, places) : f).ToList() });
                audit.Record(projectId, m.Actor, $"drawing.{one}_{req.Kind.ToString().ToLowerInvariant()}", "drawing", drawingId,
                    new { floor = floor.Name, names = chosen.Select(c => c!.Name) }, new { drawing.Revision, req.Name, req.Existing });
                return null;
            })).Produces<DrawingDto>();
    }

    private static void ReadAgain(Drawing drawing)
    {
        drawing.Status = DrawingStatus.Waiting;
        drawing.StatusReason = null;
        drawing.Attempts = 0;
    }

    /// <summary>Common checks for every correction: supervisor, still in review, and nobody else changed it meanwhile.</summary>
    private static async Task<IResult> EditAsync(Guid projectId, Guid drawingId, int version, ProjectAccess access, AppDbContext db, CancellationToken ct,
        Func<MemberContext, Drawing, Draft, Task<IResult?>> change, DrawingSignal? signal = null)
    {
        var (m, err) = await access.RequireAsync(projectId, ProjectRole.Supervisor, SupervisorOnly, ct);
        if (err is not null) return err;
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM drawings WHERE id = {drawingId} FOR UPDATE", ct);
        var drawing = await db.Drawings.SingleOrDefaultAsync(d => d.Id == drawingId && d.ProjectId == projectId, ct);
        if (drawing is null) return Problems.NotFound("Drawing not found.");
        if (drawing.Status != DrawingStatus.ReadyForReview) return Problems.Conflict("Only a drawing that is ready for review can be changed.");
        if (drawing.DraftVersion != version) return Problems.Conflict("The drawing was changed in another window. Reload the page and try again.");
        if (await change(m!, drawing, Json.Deserialize<Draft>(drawing.DraftJson!)!) is { } problem) return problem;
        drawing.DraftVersion++;
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        if (drawing.Status == DrawingStatus.Waiting) signal?.Notify();
        return TypedResults.Ok(await Dtos(db, db.Drawings.Where(d => d.Id == drawingId)).SingleAsync(ct));
    }

    private static async Task<IResult> UploadAsync(Guid projectId, HttpRequest request, ProjectAccess access, AppDbContext db, IPhotoStorage storage,
        AuditLog audit, DrawingSignal signal, TimeProvider time, IOptions<DrawingOptions> options, CancellationToken ct)
    {
        // The role is checked before the body is read, so nothing from anyone else is stored.
        var (m, err) = await access.RequireAsync(projectId, ProjectRole.Supervisor, SupervisorOnly, ct);
        if (err is not null) return err;
        long max = options.Value.MaxMegabytes * 1024L * 1024L;
        IResult TooLarge(long size) => Problems.TooLarge($"This drawing is {size / 1024.0 / 1024.0:0} MB; the limit is {options.Value.MaxMegabytes} MB. Run PURGE in AutoCAD, or split it.");
        if (request.ContentLength > max + 1024 * 1024) return TooLarge(request.ContentLength.Value);
        if (!request.HasFormContentType) return Problems.BadRequest("Send the drawing as multipart/form-data.");
        IFormCollection form;
        try { form = await request.ReadFormAsync(ct); }
        catch (BadHttpRequestException ex) when (ex.StatusCode == 413) { return TooLarge(request.ContentLength ?? max); }

        var file = form.Files.GetFile("file");
        if (file is null || file.Length == 0) return Problems.BadRequest("Choose a DWG or DXF file.");
        if (file.Length > max) return TooLarge(file.Length);
        var bytes = new byte[file.Length];
        await using (var s = file.OpenReadStream()) await s.ReadExactlyAsync(bytes, ct);
        if (DrawingFileCheck.Check(bytes).Error is { } wrong) return Problems.Unsupported(wrong);

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM projects WHERE id = {projectId} FOR UPDATE", ct);   // revision numbers in order
        var name = Path.GetFileName(file.FileName.Replace('\\', '/'));
        var drawing = new Drawing
        {
            Id = Guid.CreateVersion7(),
            ProjectId = projectId,
            Revision = (await db.Drawings.Where(d => d.ProjectId == projectId).MaxAsync(d => (int?)d.Revision, ct) ?? 0) + 1,
            FileName = name.Length > 200 ? name[^200..] : name,
            Sha256 = Hashing.Sha256Hex(bytes),
            SizeBytes = bytes.LongLength,
            Status = DrawingStatus.Waiting,
            UploadedById = m!.UserId,
            UploadedAt = time.GetUtcNow(),
        };
        db.Drawings.Add(drawing);
        await storage.SaveDrawingAsync(drawing.Id, bytes, ct);
        audit.Record(projectId, m.Actor, "drawing.uploaded", "drawing", drawing.Id, after: new { drawing.Revision, drawing.FileName, drawing.Sha256, drawing.SizeBytes });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        signal.Notify();
        return TypedResults.Created($"/api/v1/projects/{projectId}/drawings/{drawing.Id}", await Dtos(db, db.Drawings.Where(d => d.Id == drawing.Id)).SingleAsync(ct));
    }

    private static IQueryable<DrawingDto> Dtos(AppDbContext db, IQueryable<Drawing> drawings) => drawings.AsNoTracking().Select(d => new DrawingDto(
        d.Id, d.Revision, d.FileName, d.SizeBytes, d.Sha256, d.Status, d.StatusReason,
        db.Users.Where(u => u.Id == d.UploadedById).Select(u => u.DisplayName).FirstOrDefault() ?? "", d.UploadedAt,
        db.Users.Where(u => u.Id == d.PublishedById).Select(u => u.DisplayName).FirstOrDefault(), d.PublishedAt));

    private static async Task<DrawingReviewDto> ReviewAsync(AppDbContext db, Drawing drawing, CancellationToken ct)
    {
        var draft = Json.Deserialize<Draft>(drawing.DraftJson!)!;
        var regions = Json.Deserialize<List<FloorRegion>>(drawing.FloorsJson!)!;
        var layers = await db.DrawingLayers.AsNoTracking().Where(l => l.DrawingId == drawing.Id).ToListAsync(ct);
        var blocks = await db.DrawingBlocks.AsNoTracking().Where(b => b.DrawingId == drawing.Id).OrderByDescending(b => b.Count).ThenBy(b => b.BlockName).ToListAsync(ct);
        var now = await CurrentBuilding.LoadAsync(db, drawing.ProjectId, ct);
        var review = drawing.Status is DrawingStatus.ReadyForReview;
        var match = BuildingMatcher.Match(draft, now);
        var floorName = now.Floors.ToDictionary(f => f.Id, f => f.Name);
        var flats = now.Flats.ToDictionary(f => f.Id);

        var counts = draft.Floors.SelectMany(f =>
        {
            var names = f.Flats.ToDictionary(p => p.Id, p => p.Name.Length == 0 ? "(no name)" : p.Name);
            var rooms = f.Rooms.ToDictionary(p => p.Id, p => p.Name.Length == 0 ? "(no name)" : p.Name);
            return ElementAssigner.Assign(f).GroupBy(e => (e.FlatId, e.RoomId, e.System, e.Type, e.Unit))
                .Select(x => new ReviewCount($"{f.Name} / {(x.Key.FlatId is { } id ? names[id] : "Common area")}{(x.Key.RoomId is { } r ? $" / {rooms[r]}" : "")}",
                    x.Key.System, x.Key.Type, x.Key.Unit, Math.Round(x.Sum(e => e.Quantity), 1)));
        }).ToList();

        // From the lowest floor to the top of the highest one; without elevations, the sum of the heights.
        double? height = draft.Floors.Count == 0 || draft.Floors.Any(f => f.Height is null) ? null
            : draft.Floors.All(f => f.Elevation is not null) ? draft.Floors.Max(f => f.Elevation + f.Height) - draft.Floors.Min(f => f.Elevation)
            : draft.Floors.Sum(f => f.Height);

        return new(await Dtos(db, db.Drawings.Where(d => d.Id == drawing.Id)).SingleAsync(ct), drawing.DraftVersion, drawing.UnitToMetres ?? 0.001,
            height is { } h ? Math.Round(h, 2) : null,
            regions.Select(r => new ReviewFloor(r.Key, r.Name, r.Elevation, r.Height, r.Skip,
                draft.Floors.FirstOrDefault(f => f.Key == r.Key)?.Flats.Count ?? 0, draft.Floors.FirstOrDefault(f => f.Key == r.Key)?.Rooms.Count ?? 0)).ToList(),
            layers.OrderBy(l => l.Category == LayerCategory.Ignore).ThenBy(l => l.LayerName, StringComparer.OrdinalIgnoreCase)
                .Select(l => new ReviewLayer(l.LayerName, l.Category, l.System, l.Lines, Json.Deserialize<LayerInfo>(l.InfoJson)!)).ToList(),
            blocks.Select(b => new ReviewBlock(b.BlockName, b.ElementType, b.Ignored, b.Count, b.Systems.Split(',', StringSplitOptions.RemoveEmptyEntries))).ToList(),
            review ? DraftReview.Blockers(draft) : [], DraftReview.Flags(draft, blocks), review ? DraftReview.Changes(match, now) : [],
            counts,
            match.SelectMany(f => f.Flats).SelectMany(f => f.Rooms.Select(r => new PlaceMatch(r.Draft.Id.ToString(), r.Existing?.Id, r.Existing?.Name))
                .Prepend(new PlaceMatch(f.Draft.Id.ToString(), f.Existing?.Id, f.Existing?.Name))).ToList(),
            now.Flats.Select(f => new ExistingPlace(f.Id, floorName[f.FloorId], f.Name, f.ArchivedAt is not null)).ToList(),
            LayerCategory.All, Plans.Systems, ElementTypes.All, LineKinds.All);
    }
}
