using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Inspection.Api;
using Inspection.Api.Data;
using Inspection.Api.Endpoints;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

using Testcontainers.PostgreSql;

namespace Inspection.Tests;

/// <summary>
/// The real app (real migrations, real AI job worker, demo AI) on a throwaway PostgreSQL 16 container.
/// Time is a settable TestClock so tests can move to the next day (and back, for the next test).
/// </summary>
public class TestHost : WebApplicationFactory<Program>, IAsyncLifetime
{
    /// <summary>Replaces the demo AI (tests of what only a real provider does).</summary>
    protected virtual Inspection.Api.Ai.IVisionAnalyzer? Analyzer => null;

    public static readonly TimeZoneInfo Tbilisi = TimeZoneInfo.FindSystemTimeZoneById("Asia/Tbilisi");
    public static readonly DateOnly Day1 = new(2026, 12, 14);
    public static readonly DateOnly Day2 = Day1.AddDays(1);
    public static readonly DateOnly Day3 = Day1.AddDays(2);

    private readonly PostgreSqlContainer _db = new PostgreSqlBuilder("postgres:16-alpine").Build();

    public TestClock Clock { get; } = new(new DateTimeOffset(2026, 12, 14, 6, 0, 0, TimeSpan.Zero));

    public static string FixturesDir { get; } = FindFixtures();

    public async Task InitializeAsync()
    {
        await _db.StartAsync();
        _ = Server; // start the host: migrate + seed
    }

    async Task IAsyncLifetime.DisposeAsync()
    {
        await base.DisposeAsync();
        await _db.DisposeAsync();
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("ConnectionStrings:Default", _db.GetConnectionString());
        builder.UseSetting("Ai:Provider", "Demo");
        builder.UseSetting("Ai:DemoFixturesPath", FixturesDir);
        builder.UseSetting("Ai:PollInterval", "00:00:00.200");
        builder.UseSetting("Drawings:ReadInProcess", "true");
        builder.UseSetting("Seed:DemoUsers", "true");
        builder.ConfigureServices(s =>
        {
            s.RemoveAll<TimeProvider>();
            s.AddSingleton<TimeProvider>(Clock);
            if (Analyzer is { } ai) { s.RemoveAll<Inspection.Api.Ai.IVisionAnalyzer>(); s.AddSingleton(ai); }
            s.AddDataProtection().UseEphemeralDataProtectionProvider();
        });
    }

    /// <summary>Sets the fake clock to a local time in the project's zone (Asia/Tbilisi).</summary>
    public void SetLocalTime(DateOnly day, int hour, int minute = 0)
    {
        var local = day.ToDateTime(new TimeOnly(hour, minute));
        Clock.SetUtcNow(new DateTimeOffset(local, Tbilisi.GetUtcOffset(local)).ToUniversalTime());
    }

    /// <summary>Signs in like the mobile app (bearer token). Sign in again after moving the clock.</summary>
    public async Task<Api> SignInAsync(string name)
    {
        var client = CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        var res = await client.PostAsJsonAsync("/api/v1/auth/login", new { email = $"{name.ToLowerInvariant()}@demo.test", password = "Inspect-2026!" });
        res.EnsureSuccessStatusCode();
        var token = (await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("accessToken").GetString();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return new Api(client, name);
    }

    public static byte[] Fixture(string name) => File.ReadAllBytes(Path.Combine(FixturesDir, name));

    private static string FindFixtures()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "fixtures");
            if (File.Exists(Path.Combine(candidate, "demo-ai.json"))) return candidate;
        }
        throw new InvalidOperationException("fixtures/ folder not found");
    }
}

[CollectionDefinition(Name)]
public sealed class ApiCollection : ICollectionFixture<TestHost>
{
    public const string Name = "api";
}

/// <summary>Thin wrapper over HttpClient that speaks the public API like the clients do.</summary>
public sealed class Api(HttpClient http, string name)
{
    public HttpClient Http { get; } = http;
    public string Name { get; } = name;

    public static readonly JsonSerializerOptions JsonOptions = Json.Create();

    public async Task<T> GetAsync<T>(string url)
    {
        var res = await Http.GetAsync(url);
        await Ensure(res, HttpStatusCode.OK);
        return (await res.Content.ReadFromJsonAsync<T>(JsonOptions))!;
    }

    public async Task<T> PostAsync<T>(string url, object? body, HttpStatusCode expected = HttpStatusCode.OK)
    {
        var res = await Http.PostAsJsonAsync(url, body ?? new { }, JsonOptions);
        await Ensure(res, expected);
        return (await res.Content.ReadFromJsonAsync<T>(JsonOptions))!;
    }

    public Task<HttpResponseMessage> PostRawAsync(string url, object? body = null) => Http.PostAsJsonAsync(url, body ?? new { }, JsonOptions);

    public static async Task Ensure(HttpResponseMessage res, HttpStatusCode expected)
    {
        if (res.StatusCode != expected)
            throw new Xunit.Sdk.XunitException($"{res.RequestMessage?.Method} {res.RequestMessage?.RequestUri} → {(int)res.StatusCode}, expected {(int)expected}: {await res.Content.ReadAsStringAsync()}");
    }

    // ----- setup helpers (supervisor) -----

    public async Task<ProjectDetail> CreateSiteAsync(string name, params (string Floor, string[] Flats)[] floors)
    {
        var p = await PostAsync<ProjectSummary>("/api/v1/projects", new { name }, HttpStatusCode.Created);
        foreach (var (floor, flats) in floors)
        {
            var f = await PostAsync<FloorDto>($"/api/v1/projects/{p.Id}/floors", new { name = floor }, HttpStatusCode.Created);
            foreach (var flat in flats)
                await PostAsync<FlatDto>($"/api/v1/projects/{p.Id}/floors/{f.Id}/flats", new { name = flat }, HttpStatusCode.Created);
        }
        return await GetAsync<ProjectDetail>($"/api/v1/projects/{p.Id}");
    }

    public async Task AssignAsync(Guid projectId, string userName)
    {
        var users = await GetAsync<List<UserDto>>("/api/v1/users");
        var u = users.Single(x => x.DisplayName == userName);
        await PostAsync<MemberDto>($"/api/v1/projects/{projectId}/members", new { userId = u.Id, role = "Employee" }, HttpStatusCode.Created);
    }

    // ----- what the mobile app sends after downloading a photo from the GoPro -----

    public Task<HttpResponseMessage> UploadRawAsync(Guid projectId, Guid flatId, byte[] bytes, string? sha256 = null,
        string fileName = "100GOPRO/GOPR0042.JPG", string contentType = "image/jpeg", Guid? roomId = null)
    {
        var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(bytes);
        file.Headers.ContentType = new MediaTypeHeaderValue(contentType);
        form.Add(file, "file", Path.GetFileName(fileName));
        form.Add(new StringContent(sha256 ?? Hashing.Sha256Hex(bytes)), "sha256");
        form.Add(new StringContent(flatId.ToString()), "flatId");
        if (roomId is { } room) form.Add(new StringContent(room.ToString()), "roomId");
        form.Add(new StringContent("HERO12 Black"), "cameraModel");
        form.Add(new StringContent("C3501325471234"), "cameraSerial");
        form.Add(new StringContent(fileName), "goProFileName");
        return Http.PostAsync($"/api/v1/projects/{projectId}/photos", form);
    }

    public async Task<PhotoDto> UploadAsync(Guid projectId, Guid flatId, string fixture, string? goProName = null,
        HttpStatusCode expected = HttpStatusCode.Created)
    {
        var res = await UploadRawAsync(projectId, flatId, TestHost.Fixture(fixture), fileName: goProName ?? "100GOPRO/GOPR0042.JPG");
        await Ensure(res, expected);
        return (await res.Content.ReadFromJsonAsync<PhotoDto>(JsonOptions))!;
    }

    /// <summary>Polls the review (as the clients do) until every photo is finished and the comparison is settled.</summary>
    public async Task<VisitReview> WaitForAnalysisAsync(Guid projectId, Guid visitId, TimeSpan? timeout = null)
    {
        var until = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(60));
        while (true)
        {
            var r = await GetAsync<VisitReview>($"/api/v1/projects/{projectId}/visits/{visitId}/review");
            var photosDone = r.Report.Photos.Count > 0 && r.Report.Photos.All(p => p.Status is not (PhotoStatus.Waiting or PhotoStatus.Analyzing));
            var anyUsable = r.Report.Photos.Any(p => p.Status is PhotoStatus.Done or PhotoStatus.NoIssuesFound);
            if (photosDone && (r.Review.ComparisonState != ComparisonState.Pending || !anyUsable)) return r;
            if (DateTime.UtcNow > until) throw new TimeoutException($"Analysis did not finish: {JsonSerializer.Serialize(r.Review, JsonOptions)}");
            await Task.Delay(150);
        }
    }

    public Task<VisitReview> ReviewAsync(Guid projectId, Guid visitId) =>
        GetAsync<VisitReview>($"/api/v1/projects/{projectId}/visits/{visitId}/review");

    /// <summary>What an employee does before submitting: "Approve all" in Issues and in Deadlines, then every Uncertain finding on its own.</summary>
    public async Task ApproveEverythingAsync(Guid projectId, Guid visitId)
    {
        var url = $"/api/v1/projects/{projectId}/visits/{visitId}/approve-all";
        foreach (var group in new[] { FindingGroup.Issue, FindingGroup.Deadline })
        {
            var n = (await GetAsync<ApproveAllPreview>($"{url}?group={group}")).ToApprove;
            if (n > 0) await PostAsync<ApproveAllResult>(url, new { group, expectedCount = n });
        }
        foreach (var f in (await ReviewAsync(projectId, visitId)).Report.Findings.Where(f => f.Decision == FindingDecision.Pending))
        {
            Assert.Equal(FindingGroup.Uncertain, f.Group);
            await PostAsync<FindingDto>($"/api/v1/projects/{projectId}/findings/{f.Id}/approve", null);
        }
    }
}

/// <summary>A TimeProvider whose "now" the test sets. Timers and delays still run on real time.</summary>
public sealed class TestClock(DateTimeOffset start) : TimeProvider
{
    private long _ticks = start.UtcTicks;
    public override DateTimeOffset GetUtcNow() => new(Interlocked.Read(ref _ticks), TimeSpan.Zero);
    public void SetUtcNow(DateTimeOffset value) => Interlocked.Exchange(ref _ticks, value.UtcTicks);
}
