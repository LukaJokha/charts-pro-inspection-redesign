using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Inspection.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace Inspection.Api;

public static class Json
{
    /// <summary>One serializer setup for API bodies, snapshots, audit before/after and AI results.</summary>
    public static readonly JsonSerializerOptions Options = Create();

    public static JsonSerializerOptions Create()
    {
        var o = new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = false, NumberHandling = JsonNumberHandling.Strict };
        o.Converters.Add(new JsonStringEnumConverter());
        return o;
    }

    public static string Serialize<T>(T value) => JsonSerializer.Serialize(value, Options);
    public static T? Deserialize<T>(string json) => JsonSerializer.Deserialize<T>(json, Options);
}

public static class Hashing
{
    public static string Sha256Hex(ReadOnlySpan<byte> bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
    public static string Sha256Hex(string text) => Sha256Hex(System.Text.Encoding.UTF8.GetBytes(text));
}

/// <summary>Error responses as RFC 7807 problem details with a plain-language <c>detail</c>.</summary>
public static class Problems
{
    public static IResult NotFound(string detail = "Not found.") => TypedResults.Problem(detail, statusCode: 404, title: "Not found");
    public static IResult Forbidden(string detail) => TypedResults.Problem(detail, statusCode: 403, title: "Not allowed");
    public static IResult Conflict(string detail) => TypedResults.Problem(detail, statusCode: 409, title: "Conflict");
    public static IResult BadRequest(string detail) => TypedResults.Problem(detail, statusCode: 400, title: "Invalid request");
    public static IResult Unprocessable(string detail) => TypedResults.Problem(detail, statusCode: 422, title: "Rejected");
    public static IResult TooLarge(string detail) => TypedResults.Problem(detail, statusCode: 413, title: "Too large");
    public static IResult Unsupported(string detail) => TypedResults.Problem(detail, statusCode: 415, title: "Unsupported file");
}

public sealed record Actor(Guid? UserId, string UserName, string Role, bool IsAi)
{
    public static readonly Actor Ai = new(null, "AI", "AI", true);
    public static readonly Actor System = new(null, "System", "System", false);
}

public sealed record MemberContext(Guid ProjectId, Guid UserId, string UserName, ProjectRole Role)
{
    public Actor Actor => new(UserId, UserName, Role.ToString(), false);
}

public static class ClaimsExtensions
{
    public static Guid UserId(this ClaimsPrincipal user) =>
        Guid.Parse(user.FindFirstValue(ClaimTypes.NameIdentifier) ?? throw new InvalidOperationException("No user id claim."));
}

/// <summary>
/// Every project rule is enforced here, on the server. Not a member: 404 (the project's existence is not revealed).
/// Member with the wrong role: 403.
/// </summary>
public sealed class ProjectAccess(AppDbContext db, IHttpContextAccessor http)
{
    public Guid UserId => http.HttpContext!.User.UserId();

    public async Task<(MemberContext? Member, IResult? Error)> RequireAsync(
        Guid projectId, ProjectRole? role = null, string? forbidden = null, CancellationToken ct = default)
    {
        var userId = UserId;
        var row = await db.ProjectMembers.AsNoTracking()
            .Where(m => m.ProjectId == projectId && m.UserId == userId)
            .Select(m => new { m.Role, m.User!.DisplayName })
            .SingleOrDefaultAsync(ct);
        if (row is null) return (null, Problems.NotFound("Project not found."));
        if (role is not null && row.Role != role)
            return (null, Problems.Forbidden(forbidden ?? $"Only a project {role.ToString()!.ToLowerInvariant()} can do this."));
        return (new MemberContext(projectId, userId, row.DisplayName, row.Role), null);
    }
}

public sealed class AuditLog(AppDbContext db, TimeProvider time)
{
    /// <summary>Adds an audit row to the current unit of work; it is saved with the change it describes.</summary>
    public void Record(Guid? projectId, Actor actor, string action, string entity, Guid? entityId,
        object? before = null, object? after = null, string? reason = null)
    {
        db.AuditEvents.Add(new AuditEvent
        {
            At = time.GetUtcNow(),
            ProjectId = projectId,
            UserId = actor.UserId,
            UserName = actor.UserName,
            Role = actor.Role,
            IsAi = actor.IsAi,
            Action = action,
            Entity = entity,
            EntityId = entityId,
            BeforeJson = before is null ? null : Json.Serialize(before),
            AfterJson = after is null ? null : Json.Serialize(after),
            Reason = reason,
        });
    }
}

public static class DbExtensions
{
    /// <summary>Row lock on a visit for the rest of the current transaction (serialises review actions on one report).</summary>
    public static Task LockVisitAsync(this AppDbContext db, Guid visitId, CancellationToken ct) =>
        db.Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM visits WHERE id = {visitId} FOR UPDATE", ct);

    /// <summary>
    /// Locks the visit like <see cref="LockVisitAsync"/> and reads it again: the supervisor may have published another drawing or
    /// schedule meanwhile. False when it was submitted and must not be touched. Save changes to the visit before.
    /// </summary>
    public static async Task<bool> LockDraftAsync(this AppDbContext db, Visit visit, CancellationToken ct)
    {
        await db.LockVisitAsync(visit.Id, ct);
        await db.Entry(visit).ReloadAsync(ct);
        return visit.Status == ReportStatus.Draft;
    }

    /// <summary>Photo → the job of its latest successful analysis.</summary>
    public static Task<Dictionary<Guid, Guid>> AnalysisJobsAsync(this AppDbContext db, Guid visitId, CancellationToken ct) =>
        db.AiJobs.AsNoTracking().Where(j => j.VisitId == visitId && j.Kind == AiJobKind.PhotoAnalysis && j.Status == AiJobStatus.Succeeded && j.PhotoId != null)
            .GroupBy(j => j.PhotoId!.Value).Select(g => new { Photo = g.Key, Job = g.OrderByDescending(j => j.Attempt).First().Id })
            .ToDictionaryAsync(x => x.Photo, x => x.Job, ct);

    public static bool IsUniqueViolation(this DbUpdateException ex) =>
        ex.InnerException is Npgsql.PostgresException { SqlState: "23505" };
}
