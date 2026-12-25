using Inspection.Api.Data;
using Microsoft.AspNetCore.Authentication.BearerToken;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Inspection.Api.Endpoints;

public sealed record MeDto(Guid Id, string Email, string DisplayName, bool CanCreateProjects);

/// <summary>
/// Sign-in only; there is no registration. Web: <c>POST /auth/login?useCookies=true</c> sets a cookie.
/// Mobile: <c>POST /auth/login</c> returns Identity bearer + refresh tokens.
/// </summary>
public static class AuthEndpoints
{
    public static void MapAuthEndpoints(this RouteGroupBuilder api)
    {
        var g = api.MapGroup("/auth").WithTags("Auth");

        g.MapPost("/login", async Task<Results<Ok<AccessTokenResponse>, EmptyHttpResult, ProblemHttpResult>> (
            LoginRequest login, bool? useCookies, SignInManager<AppUser> signIn) =>
        {
            var cookies = useCookies == true;
            signIn.AuthenticationScheme = cookies ? IdentityConstants.ApplicationScheme : IdentityConstants.BearerScheme;
            var result = await signIn.PasswordSignInAsync(login.Email, login.Password, isPersistent: cookies, lockoutOnFailure: true);
            if (!result.Succeeded)
                return TypedResults.Problem(result.IsLockedOut ? "Too many failed attempts; try again later." : "Wrong email or password.", statusCode: 401);
            return TypedResults.Empty; // the sign-in handler has written the cookie or the token response
        }).AllowAnonymous();

        g.MapPost("/refresh", async Task<Results<Ok<AccessTokenResponse>, UnauthorizedHttpResult, SignInHttpResult, ChallengeHttpResult>> (
            RefreshRequest refresh, SignInManager<AppUser> signIn, IOptionsMonitor<BearerTokenOptions> bearer, TimeProvider time) =>
        {
            var ticket = bearer.Get(IdentityConstants.BearerScheme).RefreshTokenProtector.Unprotect(refresh.RefreshToken);
            if (ticket?.Properties?.ExpiresUtc is not { } expires || time.GetUtcNow() >= expires
                || await signIn.ValidateSecurityStampAsync(ticket.Principal) is not { } user)
                return TypedResults.Challenge();
            var principal = await signIn.CreateUserPrincipalAsync(user);
            return TypedResults.SignIn(principal, authenticationScheme: IdentityConstants.BearerScheme);
        }).AllowAnonymous();

        g.MapPost("/logout", async (SignInManager<AppUser> signIn) =>
        {
            await signIn.SignOutAsync();
            return TypedResults.NoContent();
        });

        api.MapGet("/me", async (ProjectAccess access, AppDbContext db, CancellationToken ct) =>
        {
            var u = await db.Users.AsNoTracking().SingleAsync(x => x.Id == access.UserId, ct);
            return TypedResults.Ok(new MeDto(u.Id, u.Email ?? "", u.DisplayName, u.CanCreateProjects));
        }).WithTags("Auth");

        // Existing users a supervisor can assign to a project.
        api.MapGet("/users", async (ProjectAccess access, AppDbContext db, CancellationToken ct) =>
        {
            var me = await db.Users.AsNoTracking().SingleAsync(x => x.Id == access.UserId, ct);
            // A supervisor of a project assigns its members, with or without the right to create projects.
            if (!me.CanCreateProjects && !await db.ProjectMembers.AnyAsync(m => m.UserId == me.Id && m.Role == ProjectRole.Supervisor, ct))
                return Problems.Forbidden("Only a supervisor can list users.");
            var users = await db.Users.AsNoTracking().OrderBy(u => u.DisplayName)
                .Select(u => new UserDto(u.Id, u.DisplayName, u.Email ?? "", u.CanCreateProjects)).ToListAsync(ct);
            return TypedResults.Ok(users);
        }).WithTags("Auth").Produces<List<UserDto>>();
    }
}
