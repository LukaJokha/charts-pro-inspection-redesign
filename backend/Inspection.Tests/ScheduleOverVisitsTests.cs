using System.Net;
using System.Net.Http.Json;
using Inspection.Api;
using Inspection.Api.Ai;
using Inspection.Api.Data;
using Inspection.Api.DrawingImport;
using Inspection.Api.Endpoints;
using Inspection.Api.Reports;

namespace Inspection.Tests;

/// <summary>The schedule over several visits and rooms, with the answers of the photo model written in the test.</summary>
public sealed class ScheduleOverVisitsTests(ScheduleOverVisitsTests.Host host) : IClassFixture<ScheduleOverVisitsTests.Host>
{
    public sealed class Host : TestHost
    {
        public Scripted Ai { get; } = new();
        protected override IVisionAnalyzer Analyzer => Ai;
    }

    /// <summary>Answers per photo, as written in the test.</summary>
    public sealed class Scripted : IVisionAnalyzer
    {
        public Dictionary<string, string> Answers { get; } = [];
        public string Provider => "fake";
        public bool IsDemo => false;
        public Task<AiOutput> AnalyzePhotoAsync(PhotoAnalysisInput i, CancellationToken ct) => Task.FromResult(new AiOutput(Provider, "m", "p", Answers[i.OriginalSha256], null));
        public Task<AiOutput> CompareAsync(ComparisonInput i, CancellationToken ct) => throw new NotSupportedException();
    }

    private static readonly string[] AllStages = ["Structure", "Walls and plaster", "Electrical", "Plumbing", "Windows", "Flooring", "Painting", "Fixtures"];

    private static string Answer(string stages, string trades = "", string elements = "")
    {
        var given = stages.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(s => s.Split('=')).ToDictionary(p => p[0], p => p[1]);
        var st = string.Join(",", AllStages.Select(s => $$"""{"stage":"{{s}}","status":"{{given.GetValueOrDefault(s, "not_visible")}}","reason":"r"}"""));
        var tr = trades.Length == 0 ? "" : ",\"trades\":{" + string.Join(",", trades.Split(',').Select(t => t.Split('=')).Select(p => $"\"{p[0].Trim()}\":\"{p[1].Trim()}\"")) + "}";
        return "{\"findings\":[],\"stages\":[" + st + "]" + tr + ",\"elements\":[" + elements + "]}";
    }

    private static string Element(string type, string system, string installed, int count = 1) =>
        "{\"type\":\"" + type + "\",\"system\":\"" + system + "\",\"count\":" + count + ",\"installed\":\"" + installed + "\",\"what\":\"" + type
        + "\",\"confidence\":\"high\",\"box\":{\"x1\":100,\"y1\":100,\"x2\":400,\"y2\":400}}";

    /// <summary>A valid JPEG without a capture date, different for each name.</summary>
    private static byte[] Photo(string name)
    {
        var original = TestHost.Fixture("sched-2027-bedroom.jpg");
        var note = System.Text.Encoding.ASCII.GetBytes(name);
        return [0xFF, 0xD8, 0xFF, 0xFE, (byte)((note.Length + 2) >> 8), (byte)((note.Length + 2) & 0xFF), .. note, .. original.AsSpan(2)];
    }

    private sealed record Site(Guid Project, string Url, Dictionary<string, Guid> Flats, Guid Bedroom, Guid Bathroom);

    private async Task<Site> SiteAsync(string name, params object[] packages)
    {
        host.SetLocalTime(TestHost.Day1, 9);
        var nino = await host.SignInAsync("Nino");
        var project = await nino.CreateSiteAsync(name);
        await nino.AssignAsync(project.Id, "Alice");
        var drawing = await DrawingTests.UploadAndWait(nino, project.Id, TestHost.Fixture("test-building.dwg"));
        await DrawingTests.Publish(nino, project.Id, drawing.Id, withSchedule: false);
        var url = $"/api/v1/projects/{project.Id}";
        var building = await nino.GetAsync<BuildingDto>($"{url}/building");
        var plan = await nino.GetAsync<FloorPlan>($"{url}/floors/{building.Floors.Single(f => f.Name == "Floor 2").Id}/plan");
        foreach (var p in packages) await nino.PostAsync<ScheduleDto>($"{url}/schedule/packages", p, HttpStatusCode.Created);
        await nino.PostAsync<ScheduleDto>($"{url}/schedule/publish", null);
        return new(project.Id, url, building.Floors.SelectMany(f => f.Flats).ToDictionary(f => f.Name, f => f.Id),
            Guid.Parse(plan.Rooms.Single(r => r.Name == "Bedroom").Id), Guid.Parse(plan.Rooms.Single(r => r.Name == "Bathroom").Id));
    }

    private async Task<(Guid Visit, ReportDocument Report)> VisitAsync(Site s, DateOnly day, string flat, params (string Photo, Guid? Room, string Answer)[] photos)
    {
        host.SetLocalTime(day, 12);
        var alice = await host.SignInAsync("Alice");
        var visit = Guid.Empty;
        foreach (var (photo, room, answer) in photos)
        {
            var bytes = Photo(photo);
            host.Ai.Answers[Hashing.Sha256Hex(bytes)] = answer;
            var res = await alice.UploadRawAsync(s.Project, s.Flats[flat], bytes, roomId: room);
            await Api.Ensure(res, HttpStatusCode.Created);
            visit = (await res.Content.ReadFromJsonAsync<PhotoDto>(Api.JsonOptions))!.VisitId;
            await alice.WaitForAnalysisAsync(s.Project, visit);
        }
        return (visit, (await alice.ReviewAsync(s.Project, visit)).Report);
    }

    private async Task SubmitAsync(Site s, Guid visit)
    {
        var alice = await host.SignInAsync("Alice");
        await alice.ApproveEverythingAsync(s.Project, visit);
        await alice.PostAsync<ReportDocument>($"{s.Url}/visits/{visit}/submit", null);
    }

    private async Task<Dictionary<string, ScheduleResult>> TimelineAsync(Site s, string flat)
    {
        var nino = await host.SignInAsync("Nino");
        var overview = await nino.GetAsync<ScheduleOverview>($"{s.Url}/schedule/overview");
        return overview.Packages.Where(p => p.Seen.Any(x => x.FlatId == s.Flats[flat])).ToDictionary(p => p.Name, p => p.Seen.Single(x => x.FlatId == s.Flats[flat]).Result);
    }

    private const string MasonryDone = "masonry=done,plaster=done,plumbing=not_visible,heating=not_visible,ventilation=not_visible";
    private const string MasonryOpen = "masonry=in_progress,plaster=not_started,plumbing=not_visible,heating=not_visible,ventilation=not_visible";
    private static readonly string Finished = Answer("Structure=done,Walls and plaster=done", MasonryDone);
    private static readonly object[] Shell = [ScheduleTests.Package("Monolith", "structure", "2025", "2026-06-30"), ScheduleTests.Package("Blocks", "masonry", "2026-07", "2027-03-31")];

    [Fact]
    public async Task Progress_does_not_drop_because_only_one_room_was_photographed_again()
    {
        var s = await SiteAsync("Rooms over visits", Shell);
        var (v1, r1) = await VisitAsync(s, new(2027, 5, 1), "2B", ("rooms-1a", s.Bedroom, Finished), ("rooms-1b", s.Bathroom, Finished));
        Assert.Equal(100m, r1.Progress.Percent);
        await SubmitAsync(s, v1);

        // The Bedroom only, twice: the second time the Bathroom was last seen two visits ago.
        foreach (var (day, photo) in new[] { (new DateOnly(2027, 5, 11), "rooms-2"), (new DateOnly(2027, 5, 21), "rooms-3") })
        {
            var (v, r) = await VisitAsync(s, day, "2B", (photo, s.Bedroom, Finished));
            Assert.Equal((100m, (decimal?)0m), (r.Progress.Percent!.Value, r.Comparison.ChangePoints));
            Assert.Contains("Bathroom was not checked now: done on 2027-05-01.", r.Progress.Stages.Single(x => x.Name == "Blocks").Reason);
            // The visit itself still says that the Bathroom was not checked.
            Assert.All(r.Schedule!.Items.Where(i => i.Room?.Name == "Bathroom"), i => Assert.Equal(ScheduleResult.NotChecked, i.Result));
            await SubmitAsync(s, v);
            Assert.All((await TimelineAsync(s, "2B")).Values, x => Assert.Equal(ScheduleResult.OnTrack, x));
        }
    }

    [Fact]
    public async Task A_room_that_was_unfinished_or_never_checked_keeps_the_flat_open()
    {
        var s = await SiteAsync("Open rooms", Shell);
        var open = Answer("Structure=done,Walls and plaster=in_progress", MasonryOpen);
        var (v1, _) = await VisitAsync(s, new(2027, 5, 1), "2B", ("open-1", s.Bathroom, open));
        await SubmitAsync(s, v1);
        var (v2, r2) = await VisitAsync(s, new(2027, 5, 11), "2B", ("open-2", s.Bedroom, Finished));
        // Monolith is done in both rooms, Blocks only in the Bedroom.
        Assert.Equal((StageStatus.Done, StageStatus.InProgress), (r2.Progress.Stages.Single(x => x.Name == "Monolith").Status, r2.Progress.Stages.Single(x => x.Name == "Blocks").Status));
        await SubmitAsync(s, v2);
        var timeline = await TimelineAsync(s, "2B");
        Assert.Equal((ScheduleResult.OnTrack, ScheduleResult.NotChecked), (timeline["Monolith"], timeline["Blocks"]));

        // Another site: the Bedroom only, never the Bathroom.
        var other = await SiteAsync("Never checked", Shell);
        var (v3, r3) = await VisitAsync(other, new(2027, 5, 1), "2B", ("open-3", other.Bedroom, Finished));
        Assert.Equal(50m, r3.Progress.Percent);
        await SubmitAsync(other, v3);
        Assert.All((await TimelineAsync(other, "2B")).Values, x => Assert.Equal(ScheduleResult.NotChecked, x));
    }

    [Fact]
    public async Task A_flat_is_finished_without_the_package_that_has_nothing_to_do_there()
    {
        // 1A has cables but no sockets in the drawing.
        var s = await SiteAsync("Nothing to do", ScheduleTests.Package("Cables", "electrical", "2026-07", "2027-03-31", layers: ["ELECTRIC CABLE"]),
            ScheduleTests.Package("Sockets", "electrical", "2026-07", "2027-04-30", types: ["Socket"]));
        var (v, r) = await VisitAsync(s, new(2027, 5, 11), "1A", ("nothing-1", null, Answer("Electrical=done", "", Element("Cable", "electrical", "installed"))));
        Assert.Equal(["Cables"], r.Progress.Stages.Select(x => x.Name));
        Assert.Equal(["Cables"], r.Schedule!.Items.Select(i => i.Package));
        Assert.Equal(100m, r.Progress.Percent);
        await SubmitAsync(s, v);
        Assert.Equal(["Cables"], (await TimelineAsync(s, "1A")).Keys);
    }

    [Fact]
    public async Task One_visible_cable_does_not_hide_late_work()
    {
        var s = await SiteAsync("One cable", ScheduleTests.Package("Cables", "electrical", "2026-07", "2027-03-31", layers: ["ELECTRIC CABLE"]),
            ScheduleTests.Package("Sockets", "electrical", "2027-06", "2027-12-31", types: ["Socket"]));
        var (_, r) = await VisitAsync(s, new(2027, 5, 11), "2A", ("cable-1", null, Answer("Electrical=in_progress", "", Element("Cable", "electrical", "installed"))));
        var cables = r.Schedule!.Items.Single(i => i.Package == "Cables");
        Assert.Equal((SeenState.NotChecked, ScheduleResult.NotChecked), (cables.Seen, cables.Result));
        Assert.Contains("still in progress", cables.Note);
    }

    [Fact]
    public async Task An_unfixed_pipe_is_never_done_whether_its_kind_is_known_or_not()
    {
        foreach (var kind in new[] { "heating", "unknown" })   // only heating pipes are planned there, so an unknown one is a heating pipe
        {
            var s = await SiteAsync("Unfixed " + kind, ScheduleTests.Package("Heating pipes", "heating", "2026-07", "2027-03-31", layers: ["HEATING PIPE DN32"]),
                ScheduleTests.Package("Radiators", "heating", "2027-04", "2027-12-31"));
            var (_, r) = await VisitAsync(s, new(2027, 5, 11), "1A", ("pipe-" + kind, null,
                Answer("Plumbing=in_progress", "plumbing=not_visible,heating=in_progress,ventilation=not_visible,masonry=not_visible,plaster=not_visible", Element("Pipe", kind, "started"))));
            Assert.Equal(ScheduleResult.Late, r.Schedule!.Items.Single(i => i.Package == "Heating pipes").Result);
        }
    }
}
