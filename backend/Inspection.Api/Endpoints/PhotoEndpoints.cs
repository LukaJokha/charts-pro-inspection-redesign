using Inspection.Api.Ai;
using Inspection.Api.Reports;
using Inspection.Api.Data;
using Inspection.Api.Jobs;
using Inspection.Api.Photos;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Inspection.Api.Endpoints;

public sealed record PhotoDto(
    Guid Id, Guid ProjectId, Guid VisitId, Guid FlatId, DateOnly VisitDate,
    string Sha256, long SizeBytes, int Width, int Height, int PreviewWidth, int PreviewHeight,
    DateTimeOffset CapturedAt, CaptureTimeSource CaptureTimeSource,
    string? CameraModel, string? CameraSerial, string? GoProFileName,
    PhotoStatus Status, string? StatusReason, Guid UploadedById, DateTimeOffset UploadedAt, bool Duplicate,
    Guid? RoomId, string? RoomName);

public sealed record AiJobDto(Guid Id, AiJobKind Kind, int Attempt, AiJobStatus Status, string? Provider, string? Model,
    string? Error, DateTimeOffset CreatedAt, DateTimeOffset? FinishedAt);

/// <summary>Multipart form the mobile app sends after downloading a photo from the GoPro (documentation only).</summary>
public sealed class UploadPhotoForm
{
    public IFormFile File { get; set; } = null!;
    /// <summary>SHA-256 (hex) computed on the phone right after the download.</summary>
    public string Sha256 { get; set; } = "";
    public Guid FlatId { get; set; }
    /// <summary>The room chosen on the plan. Leave out for "whole flat".</summary>
    public Guid? RoomId { get; set; }
    public string? CameraModel { get; set; }
    public string? CameraSerial { get; set; }
    /// <summary>Path on the GoPro card, e.g. 100GOPRO/GOPR0042.JPG.</summary>
    public string? GoProFileName { get; set; }
}

public static class PhotoEndpoints
{
    public const long MaxPhotoBytes = 25L * 1024 * 1024;

    public static void MapPhotoEndpoints(this RouteGroupBuilder api)
    {
        var g = api.MapGroup("/projects/{projectId:guid}/photos").WithTags("Photos");

        g.MapPost("/", UploadAsync)
            .Accepts<UploadPhotoForm>("multipart/form-data")
            .Produces<PhotoDto>(201)
            .Produces<PhotoDto>(200)
            .WithMetadata(new RequestSizeLimitAttribute(MaxPhotoBytes + 1024 * 1024))
            .DisableAntiforgery();

        g.MapGet("/{photoId:guid}", async (Guid projectId, Guid photoId, ProjectAccess access, AppDbContext db, CancellationToken ct) =>
        {
            var (_, err) = await access.RequireAsync(projectId, ct: ct);
            if (err is not null) return err;
            if (!await VisiblePhotoAsync(db, projectId, photoId, access, ct)) return Problems.NotFound("Photo not found.");
            var dto = await LoadDtoAsync(db, projectId, photoId, false, ct);
            return dto is null ? Problems.NotFound("Photo not found.") : TypedResults.Ok(dto);
        }).Produces<PhotoDto>();

        g.MapGet("/{photoId:guid}/original", (Guid projectId, Guid photoId, ProjectAccess access, AppDbContext db, IPhotoStorage storage, HttpContext http, CancellationToken ct) =>
            ServeAsync(projectId, photoId, PhotoContentKind.Original, access, db, storage, http, ct)).Produces(200, contentType: "image/jpeg");

        g.MapGet("/{photoId:guid}/preview", (Guid projectId, Guid photoId, ProjectAccess access, AppDbContext db, IPhotoStorage storage, HttpContext http, CancellationToken ct) =>
            ServeAsync(projectId, photoId, PhotoContentKind.Preview, access, db, storage, http, ct)).Produces(200, contentType: "image/jpeg");

        g.MapGet("/{photoId:guid}/jobs", async (Guid projectId, Guid photoId, ProjectAccess access, AppDbContext db, CancellationToken ct) =>
        {
            var (_, err) = await access.RequireAsync(projectId, ct: ct);
            if (err is not null) return err;
            if (!await VisiblePhotoAsync(db, projectId, photoId, access, ct)) return Problems.NotFound("Photo not found.");
            var jobs = await db.AiJobs.AsNoTracking().Where(j => j.PhotoId == photoId).OrderBy(j => j.Attempt)
                .Select(j => new AiJobDto(j.Id, j.Kind, j.Attempt, j.Status, j.Provider, j.Model, j.Error, j.CreatedAt, j.FinishedAt))
                .ToListAsync(ct);
            return TypedResults.Ok(jobs);
        }).Produces<List<AiJobDto>>();

        g.MapPost("/{photoId:guid}/retry", async (Guid projectId, Guid photoId, ProjectAccess access, AppDbContext db, VisitAnalysis visits, AuditLog audit, JobSignal signal, CancellationToken ct) =>
        {
            var (m, err) = await access.RequireAsync(projectId, ct: ct);
            if (err is not null) return err;
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            var photo = await db.Photos.SingleOrDefaultAsync(p => p.Id == photoId && p.ProjectId == projectId, ct);
            if (photo is null) return Problems.NotFound("Photo not found.");
            await db.LockVisitAsync(photo.VisitId, ct);
            // Another retry or dismissal may have committed while this request waited.
            await db.Entry(photo).ReloadAsync(ct);
            var visit = await db.Visits.SingleAsync(v => v.Id == photo.VisitId, ct);
            if (visit.Status != ReportStatus.Draft) return Problems.Conflict("This report is already submitted and cannot be changed.");
            if (m!.Role != ProjectRole.Employee) return Problems.Forbidden("Only the employee can retry or dismiss a photo.");
            if (photo.Status != PhotoStatus.Failed) return Problems.Conflict("Only a photo whose analysis failed can be retried.");
            var attempt = await db.AiJobs.Where(j => j.PhotoId == photoId).MaxAsync(j => (int?)j.Attempt, ct) ?? 0;
            db.AiJobs.Add(visits.NewJob(AiJobKind.PhotoAnalysis, visit, photo.Id, null, attempt + 1, m!.UserId));
            audit.Record(projectId, m.Actor, "photo.analysis_retried", "photo", photo.Id,
                new { photo.Status, photo.StatusReason }, new { Status = PhotoStatus.Waiting, attempt = attempt + 1 });
            photo.Status = PhotoStatus.Waiting;
            photo.StatusReason = null;
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            signal.Notify();
            return TypedResults.Ok(await LoadDtoAsync(db, projectId, photoId, false, ct));
        }).Produces<PhotoDto>();

        g.MapPost("/{photoId:guid}/dismiss", async (Guid projectId, Guid photoId, ProjectAccess access, AppDbContext db, VisitAnalysis visits, AuditLog audit, CancellationToken ct) =>
        {
            var (m, err) = await access.RequireAsync(projectId, ct: ct);
            if (err is not null) return err;
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            var photo = await db.Photos.SingleOrDefaultAsync(p => p.Id == photoId && p.ProjectId == projectId, ct);
            if (photo is null) return Problems.NotFound("Photo not found.");
            await db.LockVisitAsync(photo.VisitId, ct);
            // Another retry or dismissal may have committed while this request waited.
            await db.Entry(photo).ReloadAsync(ct);
            var visit = await db.Visits.SingleAsync(v => v.Id == photo.VisitId, ct);
            if (visit.Status != ReportStatus.Draft) return Problems.Conflict("This report is already submitted and cannot be changed.");
            if (m!.Role != ProjectRole.Employee) return Problems.Forbidden("Only the employee can retry or dismiss a photo.");
            if (photo.Status != PhotoStatus.Failed) return Problems.Conflict("Only a photo whose analysis failed can be dismissed.");
            audit.Record(projectId, m!.Actor, "photo.dismissed", "photo", photo.Id, new { photo.Status, photo.StatusReason }, new { Status = PhotoStatus.Dismissed });
            photo.Status = PhotoStatus.Dismissed;
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            await visits.RefreshAsync(visit.Id, findingsChanged: false, ct);
            return TypedResults.Ok(await LoadDtoAsync(db, projectId, photoId, false, ct));
        }).Produces<PhotoDto>();
    }

    private static async Task<IResult> UploadAsync(
        Guid projectId, HttpRequest request, ProjectAccess access, AppDbContext db, IPhotoStorage storage,
        VisitAnalysis visits, ScheduleService schedule, AuditLog audit, JobSignal signal, TimeProvider time, IVisionAnalyzer analyzer, CancellationToken ct)
    {
        // Membership first; the role is checked once we know the visit, so adding to a final report is 409 for everyone.
        var (m, err) = await access.RequireAsync(projectId, ct: ct);
        if (err is not null) return err;

        IFormCollection form;
        try
        {
            if (!request.HasFormContentType) return Problems.BadRequest("Send the photo as multipart/form-data.");
            form = await request.ReadFormAsync(ct);
        }
        catch (BadHttpRequestException ex) when (ex.StatusCode == 413)
        {
            return TooLarge(request.ContentLength);
        }

        var file = form.Files.GetFile("file");
        if (file is null || file.Length == 0) return Problems.BadRequest("The 'file' part with the photo is missing.");
        if (file.Length > MaxPhotoBytes) return TooLarge(file.Length);
        if (!Guid.TryParse(form["flatId"], out var flatId)) return Problems.BadRequest("Choose the floor and flat first ('flatId' is missing).");
        var phoneSha = form["sha256"].ToString().Trim().ToLowerInvariant();
        if (phoneSha.Length != 64 || !phoneSha.All(Uri.IsHexDigit)) return Problems.BadRequest("'sha256' must be the 64-character hex SHA-256 computed on the phone.");

        var flat = await db.Flats.AsNoTracking().Include(f => f.Floor).SingleOrDefaultAsync(f => f.Id == flatId && f.ProjectId == projectId, ct);
        if (flat is null) return Problems.NotFound("Flat not found in this project.");
        if (flat.ArchivedAt is not null) return Problems.Conflict($"Flat \"{flat.Name}\" is not in the current drawing any more. Choose the flat on the plan again.");
        Room? room = null;
        if (form["roomId"].ToString() is { Length: > 0 } roomText)
        {
            room = Guid.TryParse(roomText, out var roomId) ? await db.Rooms.AsNoTracking().SingleOrDefaultAsync(r => r.Id == roomId && r.FlatId == flatId, ct) : null;
            if (room is null) return Problems.NotFound("Room not found in this flat.");
        }

        byte[] bytes;
        await using (var s = file.OpenReadStream())
        using (var ms = new MemoryStream((int)file.Length))
        {
            await s.CopyToAsync(ms, ct);
            bytes = ms.ToArray();
        }

        var sha = Hashing.Sha256Hex(bytes);
        if (sha != phoneSha)
            return Problems.Unprocessable("The photo's SHA-256 does not match the one computed on the phone, so it was damaged in transfer. Nothing was stored; upload it again.");

        InspectedPhoto inspected;
        try { inspected = PhotoInspector.Inspect(bytes); }
        catch (InvalidPhotoException ex) { return Problems.Unsupported(ex.Message); }

        var project = await db.Projects.AsNoTracking().SingleAsync(p => p.Id == projectId, ct);
        var tz = TimeZoneInfo.FindSystemTimeZoneById(project.TimeZone);
        var now = time.GetUtcNow();
        DateTimeOffset capturedAt;
        CaptureTimeSource source;
        // A camera clock that is wrong by more than a day ahead would date the visit in the future, where it would stay
        // "the latest visit" of the flat for good: such a time is not used. Neither is one that is not a real moment.
        // Only the exact bytes of registered demo fixtures can use future scenario dates.
        if (inspected.Exif.DateTimeOriginal is { } local &&
            ExifMoment(local, inspected.Exif.Offset ?? tz.GetUtcOffset(local)) is { } taken &&
            (taken <= now.AddDays(1) || (analyzer is DemoVisionAnalyzer demo && demo.IsFixture(sha))))
        {
            capturedAt = taken;
            source = CaptureTimeSource.Exif;
        }
        else
        {
            capturedAt = now;
            source = CaptureTimeSource.Upload;
        }
        var visitDate = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(capturedAt, tz).DateTime);

        string? Field(string name, int max) => form[name].ToString().Trim() is { Length: > 0 } v ? (v.Length > max ? v[..max] : v) : null;
        var cameraModel = Field("cameraModel", 100)
                          ?? (inspected.Exif.Model is null ? null : $"{inspected.Exif.Make} {inspected.Exif.Model}".Trim());
        var cameraSerial = Field("cameraSerial", 100) ?? inspected.Exif.Serial;
        var goProFileName = Field("goProFileName", 200);

        if (m!.Role != ProjectRole.Employee)
            return Problems.Forbidden("Only an employee can take and upload photos.");
        // A building with a drawing is judged against its schedule, so photos wait until the schedule is published.
        if (await schedule.BlocksPhotosAsync(projectId, ct)) return Problems.Conflict(ScheduleService.NotReady);

        // Two tries: a concurrent upload may create the same visit or photo first (unique indexes decide).
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                await using var tx = await db.Database.BeginTransactionAsync(ct);
                var sameDay = await db.Visits.AsNoTracking().Where(v => v.FlatId == flatId && v.VisitDate == visitDate)
                    .Select(v => new { v.Id, v.Number, v.Status }).ToListAsync(ct);

                // The same photo uploaded again (e.g. a retry after a lost response) stays where it is, even if
                // that visit was submitted in the meantime; it must not start a new visit.
                var sameDayIds = sameDay.Select(v => v.Id).ToList();
                var already = await db.Photos.AsNoTracking()
                    .Where(p => sameDayIds.Contains(p.VisitId) && p.Sha256 == sha).Select(p => p.Id).FirstOrDefaultAsync(ct);
                if (already != Guid.Empty)
                {
                    // Uploading a photo whose analysis failed again means "try it again": while its report is still a draft,
                    // queue a new analysis, as the Retry button does. A photo a person dismissed stays dismissed.
                    var first = await db.Photos.AsNoTracking().Where(p => p.Id == already).Select(p => new { p.VisitId, p.Status }).SingleAsync(ct);
                    if (first.Status == PhotoStatus.Failed)
                        await db.LockVisitAsync(first.VisitId, ct);
                    // Read again after the lock: two uploads of the same file at once must not queue two analyses.
                    var existing = await db.Photos.SingleAsync(p => p.Id == already, ct);
                    if (first.Status == PhotoStatus.Failed && existing.Status == PhotoStatus.Failed)
                    {
                        var ofPhoto = await db.Visits.SingleAsync(v => v.Id == existing.VisitId, ct);
                        if (ofPhoto.Status == ReportStatus.Draft)
                        {
                            var tries = await db.AiJobs.Where(j => j.PhotoId == existing.Id).MaxAsync(j => (int?)j.Attempt, ct) ?? 0;
                            db.AiJobs.Add(visits.NewJob(AiJobKind.PhotoAnalysis, ofPhoto, existing.Id, null, tries + 1, m!.UserId));
                            audit.Record(projectId, m.Actor, "photo.analysis_retried", "photo", existing.Id,
                                new { existing.Status, existing.StatusReason }, new { Status = PhotoStatus.Waiting, attempt = tries + 1, by = "upload again" });
                            existing.Status = PhotoStatus.Waiting;
                            existing.StatusReason = null;
                            await db.SaveChangesAsync(ct);
                            await tx.CommitAsync(ct);
                            signal.Notify();
                            return TypedResults.Ok(await LoadDtoAsync(db, projectId, already, true, ct));
                        }
                    }
                    await tx.CommitAsync(ct);
                    return TypedResults.Ok(await LoadDtoAsync(db, projectId, already, true, ct));
                }

                // Photos go into the day's open visit. When every visit that day is already submitted, the photo
                // starts the next visit of the day, which is compared with the one submitted before it.
                var openId = sameDay.Where(v => v.Status == ReportStatus.Draft).OrderByDescending(v => v.Number)
                    .Select(v => (Guid?)v.Id).FirstOrDefault();
                var visit = openId is { } oid ? await db.Visits.SingleAsync(v => v.Id == oid, ct) : null;
                if (visit is null)
                {
                    visit = new Visit
                    {
                        Id = Guid.CreateVersion7(),
                        ProjectId = projectId,
                        FlatId = flatId,
                        VisitDate = visitDate,
                        Number = sameDay.Count == 0 ? 1 : sameDay.Max(v => v.Number) + 1,
                        Status = ReportStatus.Draft,
                        CreatedAt = now,
                        CreatedById = m!.UserId,
                        ComparisonState = ComparisonState.Pending,
                        DrawingId = await db.Drawings.Where(d => d.ProjectId == projectId && d.Status == DrawingStatus.Published).Select(d => (Guid?)d.Id).SingleOrDefaultAsync(ct),
                        ScheduleRevisionId = (await schedule.PublishedAsync(projectId, ct))?.Id,
                    };
                    db.Visits.Add(visit);
                    audit.Record(projectId, m.Actor, "visit.created", "visit", visit.Id,
                        after: new { floor = flat.Floor!.Name, flat = flat.Name, date = visitDate, number = visit.Number });
                    await db.SaveChangesAsync(ct);
                }
                else
                {
                    await db.LockVisitAsync(visit.Id, ct);
                    await db.Entry(visit).ReloadAsync(ct);
                }

                if (visit.Status != ReportStatus.Draft)
                {
                    // Submitted between our read and the lock: try again, which starts the next visit of the day.
                    if (attempt == 0) { await tx.RollbackAsync(ct); db.ChangeTracker.Clear(); continue; }
                    return SubmittedProblem(flat, visitDate);
                }

                var photo = new Photo
                {
                    Id = Guid.CreateVersion7(),
                    ProjectId = projectId,
                    VisitId = visit.Id,
                    RoomId = room?.Id,
                    UploadedById = m!.UserId,
                    UploadedAt = now,
                    Sha256 = sha,
                    SizeBytes = bytes.LongLength,
                    Width = inspected.Width,
                    Height = inspected.Height,
                    PreviewWidth = inspected.PreviewWidth,
                    PreviewHeight = inspected.PreviewHeight,
                    CapturedAt = capturedAt,
                    CaptureTimeSource = source,
                    CameraModel = cameraModel,
                    CameraSerial = cameraSerial,
                    GoProFileName = goProFileName,
                    Status = PhotoStatus.Waiting,
                };
                db.Photos.Add(photo);
                await storage.SaveAsync(photo.Id, PhotoContentKind.Original, bytes, "image/jpeg", sha, ct);
                await storage.SaveAsync(photo.Id, PhotoContentKind.Preview, inspected.Preview, "image/jpeg", Hashing.Sha256Hex(inspected.Preview), ct);
                db.AiJobs.Add(visits.NewJob(AiJobKind.PhotoAnalysis, visit, photo.Id, null, 1, m.UserId));
                visit.ComparisonState = ComparisonState.Pending; // settled again once this photo is analysed
                audit.Record(projectId, m.Actor, "photo.uploaded", "photo", photo.Id, after: new
                {
                    visit = visit.Id, floor = flat.Floor!.Name, flat = flat.Name, room = room?.Name, photo.Sha256, photo.SizeBytes,
                    photo.CapturedAt, photo.CaptureTimeSource, photo.CameraModel, photo.CameraSerial, photo.GoProFileName,
                });
                await db.SaveChangesAsync(ct);
                await tx.CommitAsync(ct);
                signal.Notify();
                return TypedResults.Created($"/api/v1/projects/{projectId}/photos/{photo.Id}",
                    await LoadDtoAsync(db, projectId, photo.Id, false, ct));
            }
            catch (DbUpdateException ex) when (ex.IsUniqueViolation() && attempt == 0)
            {
                db.ChangeTracker.Clear();
            }
        }
    }

    private static IResult SubmittedProblem(Flat flat, DateOnly date) => Problems.Conflict(
        $"The report for {flat.Floor!.Name} / Flat {flat.Name} on {date:yyyy-MM-dd} was submitted while this photo was being saved. " +
        "Upload it again to start the next visit of that day.");

    private static IResult TooLarge(long? size) => Problems.TooLarge(
        (size is { } s ? $"This photo is {s / 1024.0 / 1024.0:0.0} MB; " : "This photo is too large; ") +
        $"the limit is {MaxPhotoBytes / 1024 / 1024} MB per photo.");

    private static async Task<IResult> ServeAsync(Guid projectId, Guid photoId, PhotoContentKind kind,
        ProjectAccess access, AppDbContext db, IPhotoStorage storage, HttpContext http, CancellationToken ct)
    {
        var (_, err) = await access.RequireAsync(projectId, ct: ct);
        if (err is not null) return err;
        if (!await VisiblePhotoAsync(db, projectId, photoId, access, ct)) return Problems.NotFound("Photo not found.");
        var stored = await storage.ReadAsync(photoId, kind, ct);
        if (stored is null) return Problems.NotFound("Photo content not found.");
        http.Response.Headers.CacheControl = "private, max-age=86400";
        var name = kind == PhotoContentKind.Original
            ? await db.Photos.Where(p => p.Id == photoId).Select(p => p.GoProFileName).SingleAsync(ct)
            : null;
        return TypedResults.File(stored.Bytes, stored.ContentType,
            fileDownloadName: name is null ? null : Path.GetFileName(name),
            entityTag: new Microsoft.Net.Http.Headers.EntityTagHeaderValue($"\"{stored.Sha256}\""));
    }

    private static DateTimeOffset? ExifMoment(DateTime local, TimeSpan offset)
    {
        try { return new DateTimeOffset(local, offset).ToUniversalTime(); }
        catch (ArgumentException) { return null; } // an offset beyond 14 hours, or a date at the edge of the calendar
    }

    /// <summary>The photo belongs to this project, and a supervisor only sees photos of submitted reports
    /// (or of reports used as a comparison base, which are submitted too).</summary>
    private static async Task<bool> VisiblePhotoAsync(AppDbContext db, Guid projectId, Guid photoId, ProjectAccess access, CancellationToken ct)
    {
        var row = await db.Photos.AsNoTracking().Where(p => p.Id == photoId && p.ProjectId == projectId)
            .Join(db.Visits, p => p.VisitId, v => v.Id, (p, v) => new { v.Status }).SingleOrDefaultAsync(ct);
        if (row is null) return false;
        if (row.Status == ReportStatus.Submitted) return true;
        var (m, _) = await access.RequireAsync(projectId, ct: ct);
        return m?.Role == ProjectRole.Employee;
    }

    internal static async Task<PhotoDto?> LoadDtoAsync(AppDbContext db, Guid projectId, Guid photoId, bool duplicate, CancellationToken ct) =>
        await db.Photos.AsNoTracking().Where(p => p.Id == photoId && p.ProjectId == projectId)
            .Join(db.Visits, p => p.VisitId, v => v.Id, (p, v) => new PhotoDto(
                p.Id, p.ProjectId, p.VisitId, v.FlatId, v.VisitDate, p.Sha256, p.SizeBytes, p.Width, p.Height,
                p.PreviewWidth, p.PreviewHeight, p.CapturedAt, p.CaptureTimeSource, p.CameraModel, p.CameraSerial,
                p.GoProFileName, p.Status, p.StatusReason, p.UploadedById, p.UploadedAt, duplicate,
                p.RoomId, db.Rooms.Where(r => r.Id == p.RoomId).Select(r => r.Name).FirstOrDefault()))
            .SingleOrDefaultAsync(ct);
}
