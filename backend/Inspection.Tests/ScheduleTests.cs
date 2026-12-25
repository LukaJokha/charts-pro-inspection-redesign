using System.Net;
using System.Net.Http.Json;
using Inspection.Api;
using Inspection.Api.Data;
using Inspection.Api.DrawingImport;
using Inspection.Api.Endpoints;
using Inspection.Api.Reports;

namespace Inspection.Tests;

/// <summary>The schedule rules, without a database.</summary>
public sealed class ScheduleRuleTests
{
    [Theory]
    [InlineData("2027", true, "2027-12-31", DatePrecision.Year, "2027")]
    [InlineData("2027-03", true, "2027-03-31", DatePrecision.Month, "Mar 2027")]
    [InlineData("2028-02", true, "2028-02-29", DatePrecision.Month, "Feb 2028")]
    [InlineData("2027-03-15", true, "2027-03-15", DatePrecision.Day, "15 Mar 2027")]
    [InlineData("2027", false, "2027-01-01", DatePrecision.Year, "2027")]
    [InlineData("2027-03", false, "2027-03-01", DatePrecision.Month, "Mar 2027")]
    public void A_year_or_month_means_its_last_day_as_a_finish_and_is_shown_as_typed(string text, bool finish, string date, DatePrecision precision, string shown)
    {
        var (d, p) = ScheduleDates.Parse(text, finish)!.Value;
        Assert.Equal((DateOnly.Parse(date), precision, shown, text), (d, p, ScheduleDates.Format(d, p), ScheduleDates.Input(d, p)));
    }

    [Theory]
    [InlineData("")]
    [InlineData("27")]
    [InlineData("2027-13")]
    [InlineData("2027-02-30")]
    [InlineData("March 2027")]
    public void Anything_else_is_not_a_date(string text) => Assert.Null(ScheduleDates.Parse(text, true));

    private static readonly DateOnly Start = new(2026, 7, 1), Finish = new(2027, 3, 31);

    [Fact]
    public void Expected_late_and_not_due()
    {
        Assert.Equal(ExpectedState.NotDue, ScheduleRules.Expected(Start, Finish, new(2026, 6, 30)));
        Assert.Equal(ExpectedState.InProgress, ScheduleRules.Expected(Start, Finish, Start));
        Assert.Equal(ExpectedState.InProgress, ScheduleRules.Expected(Start, Finish, Finish));   // the deadline day is still a working day
        Assert.Equal(ExpectedState.Done, ScheduleRules.Expected(Start, Finish, Finish.AddDays(1)));
        var visit = new DateOnly(2027, 5, 1);
        Assert.Equal((ScheduleResult.Late, 31), ScheduleRules.Judge(ExpectedState.Done, SeenState.InProgress, Start, Finish, visit));
        Assert.Equal((ScheduleResult.OnTrack, (int?)null), ScheduleRules.Judge(ExpectedState.Done, SeenState.Done, Start, Finish, visit));
        Assert.Equal((ScheduleResult.NotChecked, (int?)null), ScheduleRules.Judge(ExpectedState.Done, SeenState.NotChecked, Start, Finish, visit));   // no photo, no verdict
        Assert.Equal((ScheduleResult.NotDue, (int?)null), ScheduleRules.Judge(ExpectedState.NotDue, SeenState.NotStarted, Start, Finish, visit));
        Assert.Equal((ScheduleResult.OnTrack, (int?)null), ScheduleRules.Judge(ExpectedState.NotDue, SeenState.InProgress, Start, Finish, visit));   // ahead
        Assert.Equal((ScheduleResult.Late, 2), ScheduleRules.Judge(ExpectedState.InProgress, SeenState.NotStarted, Start, Finish, Start.AddDays(2)));
    }

    [Theory]
    [InlineData(SeenState.NotStarted)]
    [InlineData(SeenState.InProgress)]
    public void Past_the_deadline_unfinished_work_is_late_counted_from_the_deadline(SeenState seen)
    {
        // Nothing or only part of it: late either way, by the days since the finish (not since the start).
        Assert.Equal((ScheduleResult.Late, 1), ScheduleRules.Judge(ScheduleRules.Expected(Start, Finish, Finish.AddDays(1)), seen, Start, Finish, Finish.AddDays(1)));
        Assert.Equal((ScheduleResult.Late, 45), ScheduleRules.Judge(ScheduleRules.Expected(Start, Finish, Finish.AddDays(45)), seen, Start, Finish, Finish.AddDays(45)));
    }

    [Fact]
    public void Past_the_deadline_finished_work_is_on_track_and_without_photos_it_is_not_judged()
    {
        var visit = Finish.AddDays(45);
        var expected = ScheduleRules.Expected(Start, Finish, visit);
        Assert.Equal(ExpectedState.Done, expected);
        Assert.Equal((ScheduleResult.OnTrack, (int?)null), ScheduleRules.Judge(expected, SeenState.Done, Start, Finish, visit));
        Assert.Equal((ScheduleResult.NotChecked, (int?)null), ScheduleRules.Judge(expected, SeenState.NotChecked, Start, Finish, visit));
    }

    [Fact]
    public void On_the_deadline_day_unfinished_work_is_not_late_yet()
    {
        var expected = ScheduleRules.Expected(Start, Finish, Finish);
        Assert.Equal((ScheduleResult.OnTrack, (int?)null), ScheduleRules.Judge(expected, SeenState.InProgress, Start, Finish, Finish));
        // Not even started by then is late, counted from the start, as before the deadline.
        Assert.Equal(ScheduleResult.Late, ScheduleRules.Judge(expected, SeenState.NotStarted, Start, Finish, Finish).Result);
    }

    [Fact]
    public void Seen_needs_everything_planned_and_the_stage_for_done()
    {
        ScheduleRules.Deliverable Socket(CheckStatus s, int seen, bool there = false) => new("|Socket", s, seen, 2, false, there);
        Assert.Equal(SeenState.NotChecked, ScheduleRules.Seen(false, [Socket(CheckStatus.Present, 2)], StageStatus.Done).Seen);
        Assert.Equal(SeenState.Done, ScheduleRules.Seen(true, [Socket(CheckStatus.Present, 2)], StageStatus.Done).Seen);
        Assert.Equal(SeenState.InProgress, ScheduleRules.Seen(true, [Socket(CheckStatus.Present, 2)], StageStatus.InProgress).Seen);
        Assert.Equal(SeenState.InProgress, ScheduleRules.Seen(true, [Socket(CheckStatus.Missing, 1)], null).Seen);
        Assert.Equal(SeenState.NotStarted, ScheduleRules.Seen(true, [Socket(CheckStatus.Missing, 0)], StageStatus.NotStarted).Seen);
        Assert.Equal(SeenState.Done, ScheduleRules.Seen(true, [Socket(CheckStatus.Missing, 0, there: true)], StageStatus.Done).Seen);   // "It is there"
        Assert.Equal(SeenState.InProgress, ScheduleRules.Seen(true, [], StageStatus.InProgress).Seen);
        Assert.Equal(SeenState.NotChecked, ScheduleRules.Seen(true, [], StageStatus.NotVisible).Seen);   // photographed, but the work is not in the picture
    }
}

/// <summary>
/// The work schedule on the test building: Monolith (whole building, by 30 June 2026), Blocks (Floor 2, by 31 March 2027),
/// Wiring (Floor 2, 2028, by 30 June 2028: sockets and the cable layer). Visits to flat 2B's Bedroom with the demo AI.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class ScheduleTests(TestHost host)
{
    private sealed record Site(Guid Project, Guid Floor2, Guid Flat2A, Guid Flat2B, Guid Bedroom, Guid Bathroom, string Url);

    private async Task<(Api Nino, Api Alice, Site Site)> SiteAsync(string name)
    {
        host.SetLocalTime(TestHost.Day1, 9);
        var nino = await host.SignInAsync("Nino");
        var project = await nino.CreateSiteAsync(name);
        await nino.AssignAsync(project.Id, "Alice");
        var drawing = await DrawingTests.UploadAndWait(nino, project.Id, TestHost.Fixture("test-building.dwg"));
        await DrawingTests.Publish(nino, project.Id, drawing.Id, withSchedule: false);
        var url = $"/api/v1/projects/{project.Id}";
        var building = await nino.GetAsync<BuildingDto>($"{url}/building");
        var floor2 = building.Floors.Single(f => f.Name == "Floor 2");
        var plan = await nino.GetAsync<FloorPlan>($"{url}/floors/{floor2.Id}/plan");
        Guid Id(string s) => Guid.Parse(s);
        return (nino, await host.SignInAsync("Alice"), new Site(project.Id, floor2.Id, floor2.Flats.Single(f => f.Name == "2A").Id, floor2.Flats.Single(f => f.Name == "2B").Id,
            Id(plan.Rooms.Single(r => r.Name == "Bedroom").Id), Id(plan.Rooms.Single(r => r.Name == "Bathroom").Id), url));
    }

    internal static object Package(string name, string trade, string start, string finish, Guid? floor = null, string[]? types = null, string[]? layers = null, Guid[]? after = null) => new
    {
        name, trade, start, finish, wholeBuilding = floor is null, floorIds = floor is { } f ? new[] { f } : Array.Empty<Guid>(),
        elementTypes = types ?? [], layers = layers ?? [], dependsOn = after ?? [],
    };

    private static async Task<ScheduleDto> AddFixtureScheduleAsync(Api nino, Site s)
    {
        await nino.PostAsync<ScheduleDto>($"{s.Url}/schedule/packages", Package("Monolith", "structure", "2025", "2026-06-30"), HttpStatusCode.Created);
        var blocks = (await nino.PostAsync<ScheduleDto>($"{s.Url}/schedule/packages", Package("Blocks", "masonry", "2026-07", "2027-03-31", s.Floor2), HttpStatusCode.Created))
            .Packages.Single(p => p.Name == "Blocks");
        return await nino.PostAsync<ScheduleDto>($"{s.Url}/schedule/packages",
            Package("Wiring", "electrical", "2028", "2028-06-30", s.Floor2, ["Socket"], ["ELECTRIC CABLE"], [blocks.Key]), HttpStatusCode.Created);
    }

    private async Task<(Guid Visit, ReportDocument Report)> VisitAsync(Api alice, Site s, Guid flat, Guid? room, string fixture)
    {
        var res = await alice.UploadRawAsync(s.Project, flat, TestHost.Fixture(fixture), roomId: room);
        await Api.Ensure(res, HttpStatusCode.Created);
        var visit = (await res.Content.ReadFromJsonAsync<PhotoDto>(Api.JsonOptions))!.VisitId;
        return (visit, (await alice.WaitForAnalysisAsync(s.Project, visit)).Report);
    }

    /// <summary>Approve every finding (what is missing is really missing), then submit.</summary>
    private static async Task<ReportDocument> SubmitAsync(Api alice, Site s, Guid visit)
    {
        await alice.ApproveEverythingAsync(s.Project, visit);
        return await alice.PostAsync<ReportDocument>($"{s.Url}/visits/{visit}/submit", null);
    }

    private static ReportPackageCheck Check(ReportDocument r, string package, string? room) =>
        Assert.Single(r.Schedule!.Items, i => i.Package == package && i.Room?.Name == room);

    [Fact]
    public async Task No_photos_before_the_schedule_is_published_and_only_the_supervisor_makes_it()
    {
        var (nino, alice, s) = await SiteAsync("Schedule gate");
        Assert.False((await alice.GetAsync<ProjectDetail>(s.Url)).PhotosAllowed);
        var refused = await alice.UploadRawAsync(s.Project, s.Flat2B, TestHost.Fixture("day1-flat2b.jpg"), roomId: s.Bedroom);
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Contains("Schedule not ready yet", await refused.Content.ReadAsStringAsync());

        // Employees: 403 on every schedule action.
        var package = Package("Monolith", "structure", "2025", "2026-06-30");
        Assert.Equal(HttpStatusCode.Forbidden, (await alice.Http.GetAsync($"{s.Url}/schedule")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await alice.PostRawAsync($"{s.Url}/schedule/packages", package)).StatusCode);
        var schedule = await nino.PostAsync<ScheduleDto>($"{s.Url}/schedule/packages", package, HttpStatusCode.Created);
        var key = Assert.Single(schedule.Packages).Key;
        Assert.Equal(HttpStatusCode.Forbidden, (await alice.Http.PutAsJsonAsync($"{s.Url}/schedule/packages/{key}", package, Api.JsonOptions)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await alice.Http.DeleteAsync($"{s.Url}/schedule/packages/{key}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await alice.PostRawAsync($"{s.Url}/schedule/publish")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await alice.Http.GetAsync($"{s.Url}/late-work")).StatusCode);

        // A year means 31 December, a month its last day, shown the way it was typed.
        schedule = await nino.PostAsync<ScheduleDto>($"{s.Url}/schedule/packages", Package("Plaster", "plaster", "2027", "2027", s.Floor2), HttpStatusCode.Created);
        var plaster = schedule.Packages.Single(p => p.Name == "Plaster");
        Assert.Equal((new DateOnly(2027, 1, 1), new DateOnly(2027, 12, 31), "2027", "2027"), (plaster.StartOn, plaster.FinishOn, plaster.FinishLabel, plaster.Finish));
        schedule = await nino.Http.PutAsJsonAsync($"{s.Url}/schedule/packages/{plaster.Key}", Package("Plaster", "plaster", "2027", "2027-03", s.Floor2), Api.JsonOptions) is var put
            ? (await put.Content.ReadFromJsonAsync<ScheduleDto>(Api.JsonOptions))! : null!;
        plaster = schedule.Packages.Single(p => p.Name == "Plaster");
        Assert.Equal((new DateOnly(2027, 3, 31), "Mar 2027"), (plaster.FinishOn, plaster.FinishLabel));
        Assert.Equal(HttpStatusCode.BadRequest, (await nino.PostRawAsync($"{s.Url}/schedule/packages", Package("Bad", "plaster", "2027-05", "2027-03"))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await nino.PostRawAsync($"{s.Url}/schedule/packages", Package("Bad", "plaster", "2027", "2027", types: ["Boiler"]))).StatusCode);
        // Plaster after Monolith, and Monolith after Plaster: a circle.
        await Api.Ensure(await nino.Http.PutAsJsonAsync($"{s.Url}/schedule/packages/{plaster.Key}", Package("Plaster", "plaster", "2027", "2027-03", s.Floor2, after: [key]), Api.JsonOptions), HttpStatusCode.OK);
        Assert.Equal(HttpStatusCode.BadRequest, (await nino.Http.PutAsJsonAsync($"{s.Url}/schedule/packages/{key}", Package("Monolith", "structure", "2025", "2026-06-30", after: [plaster.Key]), Api.JsonOptions)).StatusCode);

        Assert.Null(schedule.PublishedRevision);
        schedule = await nino.PostAsync<ScheduleDto>($"{s.Url}/schedule/publish", null);
        Assert.Equal((1, (int?)null), (schedule.PublishedRevision!.Value, schedule.DraftRevision));
        Assert.True((await alice.GetAsync<ProjectDetail>(s.Url)).PhotosAllowed);
        await alice.UploadAsync(s.Project, s.Flat2B, "day1-flat2b.jpg");

        // The first change after publishing starts a draft copied from the published schedule. A new package is checked
        // against that copy: it can come after an existing package, goes to the end, and cannot repeat a name.
        schedule = await nino.PostAsync<ScheduleDto>($"{s.Url}/schedule/packages", Package("Screed", "plaster", "2027-04", "2027-06", s.Floor2, after: [plaster.Key]), HttpStatusCode.Created);
        Assert.Equal((1, (int?)2), (schedule.PublishedRevision!.Value, schedule.DraftRevision));
        Assert.Equal(["Monolith", "Plaster", "Screed"], schedule.Packages.Select(p => p.Name));
        await nino.PostAsync<ScheduleDto>($"{s.Url}/schedule/discard", null);
        Assert.Equal(HttpStatusCode.Conflict, (await nino.PostRawAsync($"{s.Url}/schedule/packages", Package("Monolith", "structure", "2025", "2026-06-30"))).StatusCode);
    }

    [Fact]
    public async Task Late_work_is_pointed_out_on_the_plan_and_where_the_model_located_it_on_the_photo()
    {
        var (nino, alice, s) = await SiteAsync("Schedule");
        await AddFixtureScheduleAsync(nino, s);
        await nino.PostAsync<ScheduleDto>($"{s.Url}/schedule/publish", null);

        // 1 May 2027, the Bedroom: monolith done, blocks in progress, no sockets.
        host.SetLocalTime(new DateOnly(2027, 5, 1), 12);
        alice = await host.SignInAsync("Alice");
        nino = await host.SignInAsync("Nino");
        var (v1, r1) = await VisitAsync(alice, s, s.Flat2B, s.Bedroom, "sched-2027-bedroom.jpg");
        Assert.Equal(1, r1.Schedule!.Revision);
        Assert.Equal((ScheduleResult.OnTrack, ExpectedState.Done), (Check(r1, "Monolith", "Bedroom").Result, Check(r1, "Monolith", "Bedroom").Expected));
        var blocks = Check(r1, "Blocks", "Bedroom");
        Assert.Equal((ScheduleResult.Late, 31, "31 Mar 2027", SeenState.InProgress), (blocks.Result, blocks.DaysLate, blocks.DueLabel, blocks.Seen));
        Assert.Equal((ScheduleResult.NotDue, ExpectedState.NotDue), (Check(r1, "Wiring", "Bedroom").Result, Check(r1, "Wiring", "Bedroom").Expected));
        // The Bathroom was not photographed: not checked, never late.
        Assert.All(r1.Schedule.Items.Where(i => i.Room?.Name == "Bathroom"), i => Assert.Equal(ScheduleResult.NotChecked, i.Result));
        // One Overdue finding, for Blocks, with a marker on the plan; the missing sockets (not due) make none, and nothing is Missing.
        var overdue = Assert.Single(r1.Findings);
        Assert.Equal((FindingKind.Overdue, "Blocks", "Late: Blocks", blocks.FindingId), (overdue.Kind, overdue.Package, overdue.Title, (Guid?)overdue.Id));
        Assert.Contains("31 days late", overdue.Description);
        Assert.Null(overdue.Ellipse);   // the model did not locate unfinished blocks
        Assert.NotEmpty(blocks.Markers);
        Assert.All(r1.DrawingCheck!.Items.Where(i => i.Label == "Socket"), i => Assert.Equal(CheckStatus.NotDue, i.Status));
        Assert.NotNull(r1.Schedule.Plan);
        // Progress is counted over the flat's packages: Monolith done in the Bedroom but not checked in the Bathroom, so in progress
        // for the flat; Blocks in progress, Wiring not started.
        Assert.Equal(["Monolith", "Blocks", "Wiring"], r1.Progress.Stages.Select(x => x.Name));
        Assert.Equal(33.3m, r1.Progress.Percent);
        var submitted1 = await SubmitAsync(alice, s, v1);
        var snapshot1 = await nino.GetAsync<ReportDocument>($"{s.Url}/reports/{v1}");

        // The building shows the flat in red; the supervisor's list of late work has it.
        var flat = (await nino.GetAsync<BuildingDto>($"{s.Url}/building")).Floors.SelectMany(f => f.Flats).Single(f => f.Id == s.Flat2B);
        Assert.Equal(1, flat.Late);
        var late = Assert.Single(await nino.GetAsync<List<LateWorkItem>>($"{s.Url}/late-work"));
        Assert.Equal(("Blocks", "Bedroom", 31, "31 Mar 2027"), (late.Package, late.Room, late.DaysLate, late.Due));
        Assert.Empty(await nino.GetAsync<List<LateWorkItem>>($"{s.Url}/late-work?packageKey={Guid.NewGuid()}"));

        // A new revision: Blocks moved to June. The submitted report keeps revision 1 and does not change.
        var schedule = await nino.GetAsync<ScheduleDto>($"{s.Url}/schedule");
        var blocksPackage = schedule.Packages.Single(p => p.Name == "Blocks");
        await Api.Ensure(await nino.Http.PutAsJsonAsync($"{s.Url}/schedule/packages/{blocksPackage.Key}",
            Package("Blocks", "masonry", "2026-07", "2027-06-30", s.Floor2), Api.JsonOptions), HttpStatusCode.OK);
        Assert.Equal((2, 1), ((await nino.GetAsync<ScheduleDto>($"{s.Url}/schedule")).DraftRevision!.Value, (await nino.GetAsync<ScheduleDto>($"{s.Url}/schedule")).PublishedRevision!.Value));
        await nino.PostAsync<ScheduleDto>($"{s.Url}/schedule/publish", null);
        var again = await nino.GetAsync<ReportDocument>($"{s.Url}/reports/{v1}");
        Assert.Equal(Json.Serialize(snapshot1), Json.Serialize(again));
        Assert.Equal((1, 31), (again.Schedule!.Revision, Check(again, "Blocks", "Bedroom").DaysLate!.Value));
        Assert.Equal(Json.Serialize(submitted1.Schedule), Json.Serialize(again.Schedule));

        // 15 July 2028: still no sockets. Wiring is 15 days late, with markers at the planned sockets. In the Bedroom the model
        // located an empty socket box: a circle there. In 2A it located nothing: no circle.
        host.SetLocalTime(new DateOnly(2028, 7, 15), 12);
        alice = await host.SignInAsync("Alice");
        nino = await host.SignInAsync("Nino");
        var (v2, r2) = await VisitAsync(alice, s, s.Flat2B, s.Bedroom, "sched-2028-bedroom.jpg");
        Assert.Equal(2, r2.Schedule!.Revision);
        var wiring = Check(r2, "Wiring", "Bedroom");
        Assert.Equal((ScheduleResult.Late, 15, 2), (wiring.Result, wiring.DaysLate, wiring.Markers.Count));
        var wiringFinding = Assert.Single(r2.Findings, f => f.Id == wiring.FindingId);
        Assert.Equal((0.62, 0.55), (wiringFinding.Ellipse!.Cx, wiringFinding.Ellipse.Cy));
        Assert.Contains("empty socket box", wiringFinding.Description);
        Assert.Equal((ScheduleResult.OnTrack, "DoneLate"), (Check(r2, "Blocks", "Bedroom").Result, Check(r2, "Blocks", "Bedroom").Change));
        Assert.Equal("NewlyLate", wiring.Change);
        Assert.Equal(CheckStatus.Missing, Assert.Single(r2.DrawingCheck!.Items, i => i.Label == "Socket" && i.Room?.Name == "Bedroom").Status);   // now due
        await SubmitAsync(alice, s, v2);

        var (v3, r3) = await VisitAsync(alice, s, s.Flat2A, null, "sched-2028-flat2a.jpg");
        var wiring2A = Check(r3, "Wiring", null);
        Assert.Equal((ScheduleResult.Late, 15), (wiring2A.Result, wiring2A.DaysLate));
        Assert.NotEmpty(wiring2A.Markers);
        Assert.Null(Assert.Single(r3.Findings, f => f.Id == wiring2A.FindingId).Ellipse);
        await SubmitAsync(alice, s, v3);
        var lateNow = await nino.GetAsync<List<LateWorkItem>>($"{s.Url}/late-work");
        Assert.Equal(["2A Wiring", "2B Wiring"], lateNow.Select(i => $"{i.Flat} {i.Package}").Order());
        Assert.Single(await nino.GetAsync<List<LateWorkItem>>($"{s.Url}/late-work?flatId={s.Flat2A}"));

        // Next visit: the sockets are in. "Wiring done, 32 days late."
        host.SetLocalTime(new DateOnly(2028, 8, 1), 12);
        alice = await host.SignInAsync("Alice");
        nino = await host.SignInAsync("Nino");
        var (_, r4) = await VisitAsync(alice, s, s.Flat2B, s.Bedroom, "sched-next-bedroom.jpg");
        var done = Check(r4, "Wiring", "Bedroom");
        Assert.Equal((ScheduleResult.OnTrack, SeenState.Done, "DoneLate", 32), (done.Result, done.Seen, done.Change, done.DoneDaysLate!.Value));
        Assert.DoesNotContain(r4.Findings, f => f.Kind == FindingKind.Overdue);

        // The timeline: each package with the latest result per flat.
        var overview = await nino.GetAsync<ScheduleOverview>($"{s.Url}/schedule/overview");
        var w = overview.Packages.Single(p => p.Name == "Wiring");
        Assert.Equal((ScheduleResult.Late, 15), (w.Seen.Single(x => x.FlatId == s.Flat2A).Result, w.Seen.Single(x => x.FlatId == s.Flat2A).DaysLate!.Value));
        Assert.Equal(2, w.FlatIds.Count);
    }

    [Fact]
    public async Task It_is_there_counts_for_the_package_but_the_stage_still_decides_whether_it_is_done()
    {
        var (nino, alice, s) = await SiteAsync("Schedule decision");
        await AddFixtureScheduleAsync(nino, s);
        await nino.PostAsync<ScheduleDto>($"{s.Url}/schedule/publish", null);
        host.SetLocalTime(new DateOnly(2028, 7, 15), 12);
        alice = await host.SignInAsync("Alice");
        var (v, r) = await VisitAsync(alice, s, s.Flat2B, s.Bedroom, "sched-2028-bedroom.jpg");
        Assert.Equal(ScheduleResult.Late, Check(r, "Wiring", "Bedroom").Result);
        var socket = r.DrawingCheck!.Items.Single(i => i.Label == "Socket" && i.Room?.Name == "Bedroom");
        await Api.Ensure(await alice.PostRawAsync($"{s.Url}/visits/{v}/checks/{socket.Id}/decide", new { missing = false }), HttpStatusCode.NoContent);
        r = (await alice.ReviewAsync(s.Project, v)).Report;
        // The sockets are there, but the Electrical stage is still in progress: in progress, so still late, and still one finding.
        Assert.Equal((ScheduleResult.Late, SeenState.InProgress), (Check(r, "Wiring", "Bedroom").Result, Check(r, "Wiring", "Bedroom").Seen));
        Assert.Single(r.Findings, f => f.Kind == FindingKind.Overdue && f.Package == "Wiring");
    }

    /// <summary>
    /// "Walls and plaster" is one stage for two trades. Finished block walls without plaster are "in progress" for the
    /// stage, but masonry is done and plaster has not started: the model rates the two trades on their own.
    /// </summary>
    [Fact]
    public async Task Finished_blocks_without_plaster_are_not_late_masonry_but_late_plaster()
    {
        var (nino, alice, s) = await SiteAsync("Blocks and plaster");
        await nino.PostAsync<ScheduleDto>($"{s.Url}/schedule/packages", Package("Monolith", "structure", "2025", "2026-06-30"), HttpStatusCode.Created);
        await nino.PostAsync<ScheduleDto>($"{s.Url}/schedule/packages", Package("Blocks", "masonry", "2026-07", "2027-03-31", s.Floor2), HttpStatusCode.Created);
        await nino.PostAsync<ScheduleDto>($"{s.Url}/schedule/packages", Package("Plaster", "plaster", "2027-04", "2027-06-30", s.Floor2), HttpStatusCode.Created);
        await nino.PostAsync<ScheduleDto>($"{s.Url}/schedule/publish", null);

        host.SetLocalTime(new DateOnly(2027, 5, 1), 12);
        alice = await host.SignInAsync("Alice");
        var (_, r) = await VisitAsync(alice, s, s.Flat2B, s.Bedroom, "sched-blocks-no-plaster.jpg");

        // The stage alone says "in progress"; the trades say which part of it is done.
        var blocks = Check(r, "Blocks", "Bedroom");
        Assert.Equal((ScheduleResult.OnTrack, SeenState.Done), (blocks.Result, blocks.Seen));
        var plaster = Check(r, "Plaster", "Bedroom");
        Assert.Equal((ScheduleResult.Late, 30, SeenState.NotStarted), (plaster.Result, plaster.DaysLate, plaster.Seen));
        var overdue = Assert.Single(r.Findings, f => f.Kind == FindingKind.Overdue);
        Assert.Equal("Late: Plaster", overdue.Title);

        // The same photo analysed before trades were rated (only the stage): Blocks still follows the stage, as before.
        var (_, before) = await VisitAsync(alice, s, s.Flat2A, null, "sched-2027-bedroom.jpg");
        Assert.Equal(ScheduleResult.Late, Assert.Single(before.Schedule!.Items, i => i.Package == "Blocks").Result);
    }
    /// <summary>
    /// The visit is past the deadline of both packages (31 March 2027; the photo is of 1 May 2027): what is finished is on
    /// track however late the visit, what is not is late by the days since the deadline, and the supervisor's list says so.
    /// </summary>
    [Fact]
    public async Task Past_the_deadline_finished_work_is_on_track_and_unfinished_work_is_late_since_the_deadline()
    {
        var (nino, alice, s) = await SiteAsync("Past the deadline");
        await nino.PostAsync<ScheduleDto>($"{s.Url}/schedule/packages", Package("Blocks", "masonry", "2026-07", "2027-03-31", s.Floor2), HttpStatusCode.Created);
        await nino.PostAsync<ScheduleDto>($"{s.Url}/schedule/packages", Package("Plaster", "plaster", "2027-01", "2027-03-31", s.Floor2), HttpStatusCode.Created);
        await nino.PostAsync<ScheduleDto>($"{s.Url}/schedule/publish", null);

        host.SetLocalTime(new DateOnly(2027, 5, 1), 12);
        alice = await host.SignInAsync("Alice");
        nino = await host.SignInAsync("Nino");
        var (visit, r) = await VisitAsync(alice, s, s.Flat2B, s.Bedroom, "sched-blocks-no-plaster.jpg");

        // Both should be done by the visit.
        var blocks = Check(r, "Blocks", "Bedroom");
        var plaster = Check(r, "Plaster", "Bedroom");
        Assert.Equal((ExpectedState.Done, ExpectedState.Done), (blocks.Expected, plaster.Expected));
        // Blocks finished: on track, no days late, no finding, even a month after the deadline.
        Assert.Equal((ScheduleResult.OnTrack, (int?)null, SeenState.Done), (blocks.Result, blocks.DaysLate, blocks.Seen));
        Assert.Null(blocks.FindingId);
        // Plaster not started: late by the 31 days since 31 March (not since its start in January).
        Assert.Equal((ScheduleResult.Late, 31, "31 Mar 2027", SeenState.NotStarted), (plaster.Result, plaster.DaysLate, plaster.DueLabel, plaster.Seen));
        var overdue = Assert.Single(r.Findings, f => f.Kind == FindingKind.Overdue);
        Assert.Equal(("Late: Plaster", "Plaster", plaster.FindingId), (overdue.Title, overdue.Package, (Guid?)overdue.Id));
        Assert.Contains("should be done by 31 Mar 2027: 31 days late", overdue.Description);
        Assert.NotNull(overdue.Question);   // the employee is asked whether it was really unfinished or just not in the photo
        // The Bathroom was not photographed: not checked, never late.
        Assert.All(r.Schedule!.Items.Where(i => i.Room?.Name == "Bathroom"), i => Assert.Equal(ScheduleResult.NotChecked, i.Result));

        // Submitted: the supervisor's list of late work has the plaster only.
        await SubmitAsync(alice, s, visit);
        var late = Assert.Single(await nino.GetAsync<List<LateWorkItem>>($"{s.Url}/late-work"));
        Assert.Equal(("Plaster", "Bedroom", 31, "31 Mar 2027", SeenState.NotStarted), (late.Package, late.Room, late.DaysLate, late.Due, late.Seen));
        var flat = (await nino.GetAsync<BuildingDto>($"{s.Url}/building")).Floors.SelectMany(f => f.Flats).Single(f => f.Id == s.Flat2B);
        Assert.Equal(1, flat.Late);
    }
}
