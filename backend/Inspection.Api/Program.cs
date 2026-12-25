using System.Text.Json.Serialization;
using Anthropic;
using Inspection.Api;
using Inspection.Api.Ai;
using Inspection.Api.Data;
using Inspection.Api.DrawingImport;
using Inspection.Api.Endpoints;
using Inspection.Api.Jobs;
using Inspection.Api.Photos;
using Inspection.Api.Reports;
using Inspection.Api.Seed;
using Microsoft.AspNetCore.Authentication.BearerToken;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

// The same program, started by DrawingReaderHost to read one drawing and stop.
if (args is [DrawingReading.Command, var input, var request, var output]) return DrawingReading.RunCommand(input, request, output);

var builder = WebApplication.CreateBuilder(args);
var services = builder.Services;

services.AddSingleton(TimeProvider.System);
services.AddDbContext<AppDbContext>(o => o
    .UseNpgsql(builder.Configuration.GetConnectionString("Default"))
    .UseSnakeCaseNamingConvention());

// ----- identity: cookie for web, bearer tokens for mobile, no registration -----
services.AddIdentityApiEndpoints<AppUser>(o =>
    {
        o.User.RequireUniqueEmail = true;
        o.Lockout.MaxFailedAccessAttempts = 10;
    })
    .AddEntityFrameworkStores<AppDbContext>();
services.Configure<BearerTokenOptions>(IdentityConstants.BearerScheme, o =>
{
    o.BearerTokenExpiration = TimeSpan.FromHours(8);
    o.RefreshTokenExpiration = TimeSpan.FromDays(30);
});
services.ConfigureApplicationCookie(o =>
{
    o.Cookie.Name = "inspection.auth";
    o.Cookie.SameSite = SameSiteMode.Strict;
    o.Cookie.HttpOnly = true;
    o.ExpireTimeSpan = TimeSpan.FromDays(7);
    o.SlidingExpiration = true;
    o.Events.OnRedirectToLogin = c => { c.Response.StatusCode = 401; return Task.CompletedTask; };
    o.Events.OnRedirectToAccessDenied = c => { c.Response.StatusCode = 403; return Task.CompletedTask; };
});
services.AddAuthorization();
services.AddHttpContextAccessor();
services.ConfigureHttpJsonOptions(o =>
{
    o.SerializerOptions.NumberHandling = JsonNumberHandling.Strict;
    o.SerializerOptions.Converters.Add(new JsonStringEnumConverter());
});
services.AddProblemDetails();
services.AddOpenApi("v1", o => o.AddDocumentTransformer((doc, _, _) =>
{
    doc.Info = new() { Title = "Charts-PRO inspection API", Version = "v1" };
    return Task.CompletedTask;
}));

// ----- app services -----
services.Configure<SeedOptions>(builder.Configuration.GetSection(SeedOptions.Section));
services.Configure<AiOptions>(builder.Configuration.GetSection(AiOptions.Section));
services.AddScoped<ProjectAccess>();
services.AddScoped<AuditLog>();
services.AddScoped<IPhotoStorage, DatabasePhotoStorage>();
services.AddScoped<ReportBuilder>();
services.AddScoped<InstalledList>();
services.AddScoped<ScheduleService>();
services.AddScoped<ElementChecks>();
services.AddScoped<DefectRegister>();
services.AddScoped<VisitAnalysis>();
services.AddScoped<AiJobProcessor>();
services.AddSingleton<JobSignal>();
services.Configure<DrawingOptions>(builder.Configuration.GetSection(DrawingOptions.Section));
services.AddSingleton<DrawingSignal>();
services.AddSingleton<DrawingReaderHost>();

var aiProvider = builder.Configuration["Ai:Provider"] ?? "Demo";
if (aiProvider.Equals("Anthropic", StringComparison.OrdinalIgnoreCase))
{
    services.AddSingleton(_ => new AnthropicClient()); // `ant auth login` profile or ANTHROPIC_API_KEY
    services.AddSingleton<IVisionAnalyzer, ClaudeVisionAnalyzer>();
}
else
{
    services.AddSingleton<IVisionAnalyzer, DemoVisionAnalyzer>();
}

// Build-time OpenAPI generation (GetDocument.Insider) loads this program without a database.
var generatingOpenApi = System.Reflection.Assembly.GetEntryAssembly()?.GetName().Name == "GetDocument.Insider";
if (!generatingOpenApi) services.AddHostedService<StartupTasks>(); // migrate + seed first
if (!generatingOpenApi && builder.Configuration.GetValue("Ai:RunWorker", true))
{
    services.AddSingleton<AiJobWorker>();
    services.AddHostedService(sp => sp.GetRequiredService<AiJobWorker>());
}

if (!generatingOpenApi && builder.Configuration.GetValue("Drawings:RunWorker", true)) services.AddHostedService<DrawingWorker>();

var app = builder.Build();

app.UseExceptionHandler();
app.UseStatusCodePages();
app.UseDefaultFiles();
app.UseStaticFiles();
app.UseAuthentication();
app.UseAuthorization();

app.MapOpenApi("/openapi/{documentName}.json");

var api = app.MapGroup("/api/v1").RequireAuthorization();
api.MapAuthEndpoints();
api.MapProjectEndpoints();
api.MapDrawingEndpoints();
api.MapBuildingEndpoints();
api.MapCheckEndpoints();
api.MapScheduleEndpoints();
api.MapDefectEndpoints();
api.MapPhotoEndpoints();
api.MapReviewEndpoints();
api.MapReportEndpoints();
api.MapGet("/health", (IVisionAnalyzer ai) => TypedResults.Ok(new HealthDto("ok", ai.Provider, ai.IsDemo)))
    .AllowAnonymous().WithTags("Auth");

// The React web client (built into wwwroot in production; Vite serves it in development).
// API and OpenAPI paths are excluded so unknown API routes stay 404/405.
app.MapFallbackToFile("{*path:nonfile:regex(^(?!api/|openapi/).*$)}", "index.html");

app.Run();
return 0;

public partial class Program;
public sealed record HealthDto(string Status, string AiProvider, bool DemoAi);
