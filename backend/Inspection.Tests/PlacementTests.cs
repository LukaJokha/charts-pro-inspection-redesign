using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using Anthropic;
using Inspection.Api.Ai;
using Inspection.Api.Data;
using Inspection.Api.DrawingImport;
using Inspection.Api.Endpoints;
using Inspection.Api.Reports;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Inspection.Tests;

/// <summary>
/// Marking missing planned items on the photos, from the upload to the report, with a stand-in for the real provider.
/// Every call costs money, so most of this is about how often the model is asked.
/// </summary>
public sealed class PlacementTests(PlacementTests.Host host) : IClassFixture<PlacementTests.Host>
{
    public sealed class Host : TestHost
    {
        public FakeClaude Ai { get; } = new();
        protected override IVisionAnalyzer Analyzer => Ai;
    }

    public enum Mode { Works, BadAnswers, Down }

    public sealed class FakeClaude : IVisionAnalyzer
    {
        public string Provider => "fake";
        public bool IsDemo => false;
        public bool HasPlacement { get; set; } = true;
        public Mode Mode { get; set; }
        /// <summary>When set, a placement call waits for it: the marks are "being made".</summary>
        public TaskCompletionSource? Hold { get; set; }
        /// <summary>The call with this number crashes the job.</summary>
        public int? CrashAt { get; set; }
        public ConcurrentQueue<PlacementInput> Calls { get; } = new();

        /// <summary>A photo of an empty room: everything the drawing plans in it is missing.</summary>
        public Task<AiOutput> AnalyzePhotoAsync(PhotoAnalysisInput i, CancellationToken ct) =>
            Task.FromResult(new AiOutput(Provider, "m", "p", """{"findings":[],"elements":[],"stages":[]}""", null, 0.05m));

        public async Task<AiOutput> PlacePlannedAsync(PlacementInput i, CancellationToken ct)
        {
            Calls.Enqueue(i);
            if (Hold is { } hold) await hold.Task.WaitAsync(ct);
            if (Calls.Count == CrashAt) throw new InvalidOperationException("Crash in the middle of the job.");
            if (Mode == Mode.Down) return new(Provider, "m", "placement", null, "Overloaded.");
            var marks = Mode == Mode.BadAnswers ? "" : string.Join(",", i.Targets.Select((t, n) =>
                $"\"{t.Ref}\":{{\"where\":\"{(n == 0 ? "visible" : "likely")}\",\"box\":{{\"x1\":{100 + n * 300},\"y1\":500,\"x2\":{300 + n * 300},\"y2\":800}},\"note\":\"Low on the wall.\"}}"));
            return new(Provider, "m", "placement", "{\"marks\":{" + marks + "}}", null, 0.07m);
        }

        public Task<AiOutput> CompareAsync(ComparisonInput i, CancellationToken ct) => throw new NotSupportedException();
    }

    private sealed record Site(Api Alice, Guid Project, Guid Flat, Guid Bedroom);

    /// <summary>The test building; AC units and heating pipes are due. Flat 2B's Bedroom plans both.</summary>
    private async Task<Site> NewSiteAsync(string name, Mode mode)
    {
        (host.Ai.Mode, host.Ai.HasPlacement, host.Ai.Hold, host.Ai.CrashAt) = (mode, true, null, null);
        host.Ai.Calls.Clear();
        host.SetLocalTime(TestHost.Day1, 11);
        var nino = await host.SignInAsync("Nino");
        var site = await nino.CreateSiteAsync(name);
        await nino.AssignAsync(site.Id, "Alice");
        var url = $"/api/v1/projects/{site.Id}";
        var drawing = await DrawingTests.UploadAndWait(nino, site.Id, TestHost.Fixture("test-building.dwg"));
        await DrawingTests.Publish(nino, site.Id, drawing.Id);
        await Api.Ensure(await nino.Http.PutAsync($"{url}/checks", JsonContent.Create(new { keys = new[] { "|AcUnit", "heating|Pipe" } })), HttpStatusCode.OK);
        var alice = await host.SignInAsync("Alice");
        var plan = await alice.GetAsync<FloorPlan>($"{url}/floors/{(await alice.GetAsync<BuildingDto>($"{url}/building")).Floors[1].Id}/plan");
        return new(alice, site.Id, Guid.Parse(plan.Flats.Single(f => f.Name == "2B").Id), Guid.Parse(plan.Rooms.Single(r => r.Name == "Bedroom").Id));
    }

    private static async Task<PhotoDto> UploadAsync(Site s, string fixture, HttpStatusCode expected = HttpStatusCode.Created)
    {
        var res = await s.Alice.UploadRawAsync(s.Project, s.Flat, TestHost.Fixture(fixture), roomId: s.Bedroom);
        await Api.Ensure(res, expected);
        return (await res.Content.ReadFromJsonAsync<PhotoDto>(Api.JsonOptions))!;
    }

    /// <summary>The draft, once every AI job of the visit has finished.</summary>
    private async Task<ReportDrawingCheck> SettledAsync(Site s, Guid visit)
    {
        await QuietAsync(visit);
        return (await s.Alice.ReviewAsync(s.Project, visit)).Report.DrawingCheck!;
    }

    /// <summary>No AI job of the visit for a whole second: a refresh queues the marks a moment after the last analysis.</summary>
    private async Task QuietAsync(Guid visit)
    {
        var until = DateTime.UtcNow.AddSeconds(60);
        for (var quiet = 0; quiet < 10; await Task.Delay(100))
        {
            Assert.True(DateTime.UtcNow < until, "The AI jobs did not finish.");
            quiet = await WithDbAsync(db => db.AiJobs.AnyAsync(j => j.VisitId == visit && (j.Status == AiJobStatus.Queued || j.Status == AiJobStatus.Running))) ? 0 : quiet + 1;
        }
    }

    private async Task<T> WithDbAsync<T>(Func<AppDbContext, Task<T>> read)
    {
        await using var scope = host.Services.CreateAsyncScope();
        return await read(scope.ServiceProvider.GetRequiredService<AppDbContext>());
    }

    private static List<string> Marks(ReportDrawingCheck check, PhotoDto photo) =>
        [.. check.Placed!.Where(m => m.PhotoId == photo.Id).Select(m => m.Label + (m.Likely ? " (probably)" : "")).Order()];

    [Fact]
    public async Task Each_photo_is_asked_about_once_and_a_new_photo_costs_one_call()
    {
        var s = await NewSiteAsync("Marks", Mode.Works);
        var first = await UploadAsync(s, "day1-flat2b.jpg");
        var check = await SettledAsync(s, first.VisitId);
        Assert.Equal(["AC unit (probably)", "Heating pipe"], Marks(check, first));
        Assert.False(check.Placing);
        var call = Assert.Single(host.Ai.Calls);
        Assert.Equal(("Bedroom", "AC unit|Heating pipe"), (call.RoomName, string.Join("|", call.Targets.Select(t => t.Label).Order())));
        Assert.Equal([0x89, 0x50, 0x4E, 0x47], call.PlanPng.Take(4).Select(b => (int)b));   // a real picture of the plan
        Assert.True(call.PlanPng.Length > 2000 && call.Jpeg.Length > 1000);

        // A second photo of the room: only that one is asked about; the first keeps its marks.
        var second = await UploadAsync(s, "corridor.jpg");
        check = await SettledAsync(s, first.VisitId);
        Assert.Equal(2, host.Ai.Calls.Count);
        Assert.NotEqual(call.Jpeg, host.Ai.Calls.Last().Jpeg);
        Assert.Equal((2, 2), (Marks(check, first).Count, Marks(check, second).Count));

        // "It is there": its marks go, nobody is asked again.
        var ac = check.Items.Single(i => i.Type == "AcUnit" && i.Status == CheckStatus.Missing);
        await Api.Ensure(await s.Alice.PostRawAsync($"/api/v1/projects/{s.Project}/visits/{first.VisitId}/checks/{ac.Id}/decide", new { missing = false }), HttpStatusCode.NoContent);
        Assert.Equal(["Heating pipe"], Marks(await SettledAsync(s, first.VisitId), first));

        // A third photo is asked only about what is still missing. The same file again costs nothing.
        var third = await UploadAsync(s, "broken.jpg");
        await UploadAsync(s, "corridor.jpg", HttpStatusCode.OK);
        check = await SettledAsync(s, first.VisitId);
        Assert.Equal(3, host.Ai.Calls.Count);
        Assert.Equal(["Heating pipe"], host.Ai.Calls.Last().Targets.Select(t => t.Label));
        Assert.Equal((1, 1, 1), (Marks(check, first).Count, Marks(check, second).Count, Marks(check, third).Count));
        Assert.Equal(3 * 0.07m, await WithDbAsync(db => db.AiJobs.Where(j => j.VisitId == first.VisitId && j.Kind == AiJobKind.Placement).SumAsync(j => j.CostUsd)));

        // The server restarted before the last job was finished: it is picked up again and pays for nothing it already has.
        Assert.Equal(1, await WithDbAsync(db => db.AiJobs.Where(j => j.VisitId == first.VisitId && j.Kind == AiJobKind.Placement && j.Attempt == 3)
            .ExecuteUpdateAsync(u => u.SetProperty(j => j.Status, AiJobStatus.Running).SetProperty(j => j.LockedUntil, host.Clock.GetUtcNow().AddMinutes(-1)))));
        check = await SettledAsync(s, first.VisitId);
        Assert.Equal(3, host.Ai.Calls.Count);
        Assert.Equal((1, 1, 1), (Marks(check, first).Count, Marks(check, second).Count, Marks(check, third).Count));
    }

    [Fact]
    public async Task Switched_off_the_missing_items_are_listed_but_no_photo_is_marked_or_paid_for()
    {
        var s = await NewSiteAsync("Marks off", Mode.Works);
        host.Ai.HasPlacement = false;
        var photo = await UploadAsync(s, "day1-flat2b.jpg");
        var check = await SettledAsync(s, photo.VisitId);
        Assert.Contains(check.Items, i => i.Status == CheckStatus.Missing);
        Assert.Empty(host.Ai.Calls);
        Assert.Empty(check.Placed ?? []);
        Assert.False(check.Placing);
        Assert.False(await WithDbAsync(db => db.AiJobs.AnyAsync(j => j.VisitId == photo.VisitId && j.Kind == AiJobKind.Placement)));
    }

    /// <summary>The server's setting (deploy/docker-compose.prod.yml), read the way the app reads it.</summary>
    [Theory]
    [InlineData("false", false)]
    [InlineData("true", true)]
    public void The_setting_switches_the_marks_on_and_off(string value, bool on)
    {
        var settings = new ConfigurationBuilder().AddInMemoryCollection([new("Ai:Placement", value)]).Build();
        var services = new ServiceCollection().Configure<AiOptions>(settings.GetSection(AiOptions.Section)).BuildServiceProvider();
        var claude = new ClaudeVisionAnalyzer(new AnthropicClient { ApiKey = "not-a-key" }, services.GetRequiredService<IOptions<AiOptions>>(), NullLogger<ClaudeVisionAnalyzer>.Instance);
        Assert.Equal(on, claude.HasPlacement);
    }

    [Fact]
    public async Task An_unusable_answer_is_paid_for_twice_at_most()
    {
        var s = await NewSiteAsync("Bad answers", Mode.BadAnswers);
        var first = await UploadAsync(s, "day1-flat2b.jpg");
        var check = await SettledAsync(s, first.VisitId);
        Assert.Equal(2, host.Ai.Calls.Count);   // asked again once, right away
        Assert.Equal((0, false), (check.Placed!.Count, check.Placing));

        // The report goes on without marks, and later photos do not bring the old question back.
        host.Ai.Mode = Mode.Works;
        var second = await UploadAsync(s, "corridor.jpg");
        check = await SettledAsync(s, first.VisitId);
        Assert.Equal(3, host.Ai.Calls.Count);
        Assert.Equal((0, 2), (Marks(check, first).Count, Marks(check, second).Count));
    }

    [Fact]
    public async Task When_the_AI_was_down_the_next_change_asks_again()
    {
        var s = await NewSiteAsync("AI down", Mode.Down);
        var first = await UploadAsync(s, "day1-flat2b.jpg");
        Assert.Empty((await SettledAsync(s, first.VisitId)).Placed!);
        Assert.Single(host.Ai.Calls);   // no hammering

        host.Ai.Mode = Mode.Works;
        var second = await UploadAsync(s, "corridor.jpg");
        var check = await SettledAsync(s, first.VisitId);
        Assert.Equal(3, host.Ai.Calls.Count);
        Assert.Equal((2, 2), (Marks(check, first).Count, Marks(check, second).Count));
    }

    [Fact]
    public async Task A_crash_in_the_middle_keeps_the_answers_already_paid_for()
    {
        // The first photo waits (the AI was down), so the second upload makes one job for both; it crashes on the second photo.
        var s = await NewSiteAsync("Crash", Mode.Down);
        var first = await UploadAsync(s, "day1-flat2b.jpg");
        await SettledAsync(s, first.VisitId);
        (host.Ai.Mode, host.Ai.CrashAt) = (Mode.Works, 3);
        var second = await UploadAsync(s, "corridor.jpg");
        var check = await SettledAsync(s, first.VisitId);
        Assert.Equal((2, 0), (Marks(check, first).Count, Marks(check, second).Count));
        Assert.Equal(0.07m, await WithDbAsync(db => db.AiJobs.Where(j => j.VisitId == first.VisitId && j.Kind == AiJobKind.Placement).SumAsync(j => j.CostUsd)));

        // The next change asks about the second and the third photo, not the first.
        var third = await UploadAsync(s, "broken.jpg");
        check = await SettledAsync(s, first.VisitId);
        Assert.Equal(5, host.Ai.Calls.Count);
        Assert.Equal((2, 2, 2), (Marks(check, first).Count, Marks(check, second).Count, Marks(check, third).Count));
    }

    [Fact]
    public async Task A_report_submitted_meanwhile_does_not_say_marking_for_ever_and_costs_nothing_more()
    {
        // One job for two photos, held at the first one while the report is submitted.
        var s = await NewSiteAsync("Submitted meanwhile", Mode.Down);
        var photo = await UploadAsync(s, "day1-flat2b.jpg");
        await SettledAsync(s, photo.VisitId);
        host.Ai.Mode = Mode.Works;
        var hold = host.Ai.Hold = new(TaskCreationOptions.RunContinuationsAsynchronously);
        await UploadAsync(s, "corridor.jpg");
        for (var i = 0; host.Ai.Calls.Count < 2 && i < 300; i++) await Task.Delay(100);
        var draft = (await s.Alice.ReviewAsync(s.Project, photo.VisitId)).Report.DrawingCheck!;
        Assert.True(draft.Placing);

        var url = $"/api/v1/projects/{s.Project}/visits/{photo.VisitId}";
        foreach (var item in draft.Items.Where(i => i.Status == CheckStatus.Missing))
            await Api.Ensure(await s.Alice.PostRawAsync($"{url}/checks/{item.Id}/decide", new { missing = true }), HttpStatusCode.NoContent);
        var report = await s.Alice.PostAsync<ReportDocument>($"{url}/submit", null);
        Assert.False(report.DrawingCheck!.Placing);

        // The late answer changes nothing in the submitted report.
        hold.SetResult();
        await QuietAsync(photo.VisitId);
        Assert.Equal(2, host.Ai.Calls.Count);   // the second photo is not paid for
        var after = await s.Alice.GetAsync<ReportDocument>($"/api/v1/projects/{s.Project}/reports/{photo.VisitId}");
        Assert.Equal((ReportStatus.Submitted, false, 0), (after.Status, after.DrawingCheck!.Placing, after.DrawingCheck.Placed!.Count));
    }
}
