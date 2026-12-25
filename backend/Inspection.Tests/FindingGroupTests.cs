using System.Net;
using System.Net.Http.Json;
using Inspection.Api.Ai;
using Inspection.Api.Data;
using Inspection.Api.DrawingImport;
using Inspection.Api.Endpoints;
using Inspection.Api.Reports;
using static Inspection.Tests.ScheduleTests;

namespace Inspection.Tests;

/// <summary>The rule that puts a finding into Issues, Deadlines or Uncertain, without a database.</summary>
public sealed class FindingGroupRuleTests
{
    private static Finding Sorted(FindingKind kind, string? aiDoubt = null, string? onePhotoOf = null, string? label = null, bool cut = false)
    {
        var f = new Finding { Kind = kind, UnknownLabel = label, CircleCut = cut };
        FindingGroups.Set(f, aiDoubt, onePhotoOf);
        return f;
    }

    [Theory]
    [InlineData(FindingKind.Ai, FindingGroup.Issue)]
    [InlineData(FindingKind.Missing, FindingGroup.Issue)]
    [InlineData(FindingKind.Overdue, FindingGroup.Deadline)]
    public void A_sure_finding_goes_by_its_kind_and_any_doubt_makes_it_uncertain(FindingKind kind, FindingGroup sure)
    {
        var f = Sorted(kind);
        Assert.Equal((sure, false, null), (f.Group, f.Uncertain, f.UncertainReason));
        foreach (var (doubtful, why) in new[]
                 {
                     (Sorted(kind, aiDoubt: FindingGroups.AiNotSure), "the AI is not sure"),
                     (Sorted(kind, label: "hazard"), "the AI used a label this app does not know: \"hazard\""),
                     (Sorted(kind, cut: true), "the circle was cut at the edge of the photo"),
                     (Sorted(kind, onePhotoOf: "room"), "only 1 photo of this room"),
                     (Sorted(kind, onePhotoOf: "flat"), "only 1 photo of this flat"),
                 })
            Assert.Equal((FindingGroup.Uncertain, true, why), (doubtful.Group, doubtful.Uncertain, doubtful.UncertainReason));
        // Several reasons: all of them are said.
        Assert.Equal("the AI is not sure; the circle was cut at the edge of the photo; only 1 photo of this room",
            Sorted(kind, FindingGroups.AiNotSure, "room", cut: true).UncertainReason);
        // Sorted again when the doubt is gone.
        FindingGroups.Set(f, FindingGroups.AiNotSure);
        FindingGroups.Set(f);
        Assert.Equal((sure, false, null), (f.Group, f.Uncertain, f.UncertainReason));
    }

    [Theory]
    [InlineData(FindingKind.Ai, false, FindingGroup.Issue)]
    [InlineData(FindingKind.Ai, true, FindingGroup.Uncertain)]
    [InlineData(FindingKind.Overdue, false, FindingGroup.Deadline)]
    public void Reports_from_before_the_groups_get_them_by_the_same_rule(FindingKind kind, bool uncertain, FindingGroup group)
    {
        var old = new ReportFinding(Guid.NewGuid(), Guid.NewGuid(), "t", "d", null, uncertain, FindingDecision.Approved, null, null, null, false, Kind: kind);
        Assert.Equal(group, FindingGroups.Of(old));
        Assert.Equal(FindingGroup.Deadline, FindingGroups.Of(old with { Group = FindingGroup.Deadline }));   // what is stored counts
    }
}

/// <summary>
/// The groups from the review to the supervisor's views, with the demo AI. Flat 2B of the test building on 1 May 2027; Blocks was
/// due on 31 March and is half built on every photo of that day.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class FindingGroupTests(TestHost host)
{
    private static readonly DateOnly May1 = new(2027, 5, 1);
    private static readonly object Blocks = Package("Blocks", "masonry", "2026-07", "2027-03-31");

    private sealed record Site(Api Nino, Api Alice, Guid Project, Guid Flat2A, Guid Flat2B, Guid Bedroom, Guid Bathroom, string Url);

    private async Task<Site> SiteAsync(string name, params object[] packages)
    {
        host.SetLocalTime(May1, 12);
        var nino = await host.SignInAsync("Nino");
        var project = await nino.CreateSiteAsync(name);
        await nino.AssignAsync(project.Id, "Alice");
        var drawing = await DrawingTests.UploadAndWait(nino, project.Id, TestHost.Fixture("test-building.dwg"));
        await DrawingTests.Publish(nino, project.Id, drawing.Id, withSchedule: false);
        var url = $"/api/v1/projects/{project.Id}";
        foreach (var p in packages) await nino.PostAsync<ScheduleDto>($"{url}/schedule/packages", p, HttpStatusCode.Created);
        await nino.PostAsync<ScheduleDto>($"{url}/schedule/publish", null);
        var floor2 = (await nino.GetAsync<BuildingDto>($"{url}/building")).Floors.Single(f => f.Name == "Floor 2");
        var plan = await nino.GetAsync<FloorPlan>($"{url}/floors/{floor2.Id}/plan");
        Guid Flat(string n) => floor2.Flats.Single(f => f.Name == n).Id;
        Guid Room(string n) => Guid.Parse(plan.Rooms.Single(r => r.Name == n).Id);
        return new(nino, await host.SignInAsync("Alice"), project.Id, Flat("2A"), Flat("2B"), Room("Bedroom"), Room("Bathroom"), url);
    }

    /// <summary>Uploads photos of one visit of flat 2B and waits for the AI.</summary>
    private static async Task<(Guid Visit, VisitReview Review)> VisitAsync(Site s, params (Guid Room, string Fixture)[] photos)
    {
        Guid visit = default;
        foreach (var (room, fixture) in photos)
        {
            var res = await s.Alice.UploadRawAsync(s.Project, s.Flat2B, TestHost.Fixture(fixture), roomId: room);
            await Api.Ensure(res, HttpStatusCode.Created);
            visit = (await res.Content.ReadFromJsonAsync<PhotoDto>(Api.JsonOptions))!.VisitId;
        }
        return (visit, await s.Alice.WaitForAnalysisAsync(s.Project, visit));
    }

    /// <summary>Two photos of the Bedroom (a crack; something that may be debris) and one of the Bathroom.</summary>
    private static Task<(Guid Visit, VisitReview Review)> FirstVisitAsync(Site s) =>
        VisitAsync(s, (s.Bedroom, "groups-1-bedroom-a.jpg"), (s.Bedroom, "groups-1-bedroom-b.jpg"), (s.Bathroom, "groups-1-bathroom.jpg"));

    private static async Task<ReportDocument> SubmitAsync(Site s, Guid visit) => await s.Alice.PostAsync<ReportDocument>($"{s.Url}/visits/{visit}/submit", null);

    private static List<string> Lines(ReportDocument r) => [.. r.Findings.Select(f => $"{f.Group}|{f.Kind}|{f.Title}|{f.Room?.Name}|{f.UncertainReason}")];

    private static ReportFinding One(ReportDocument r, string title, string room) => Assert.Single(r.Findings, f => f.Title == title && f.Room?.Name == room);

    [Fact]
    public async Task Every_finding_is_in_one_group_from_the_review_to_the_supervisors_views()
    {
        var s = await SiteAsync("Groups", Package("Monolith", "structure", "2025", "2026-06-30"), Blocks, Package("Wiring", "electrical", "2028", "2028-06-30", types: ["Socket"]));
        var (visit, review) = await FirstVisitAsync(s);

        // Issues 1 (the crack), Deadlines 1 (Blocks in the Bedroom, two photos), Uncertain 2 (the debris, and Blocks in the Bathroom).
        string[] expected =
        [
            "Issue|Ai|Wall crack|Bedroom|",
            "Deadline|Overdue|Late: Blocks|Bedroom|",
            "Uncertain|Overdue|Late: Blocks|Bathroom|only 1 photo of this room",
            "Uncertain|Ai|Debris pile|Bedroom|the AI is not sure",
        ];
        Assert.Equal(expected, Lines(review.Report));
        var counts = new GroupCounts(1, 1, 2);
        Assert.Equal((counts, counts), (review.Review.Groups, review.Review.Waiting));
        var deadline = One(review.Report, "Late: Blocks", "Bedroom");
        Assert.Equal(("Blocks", "31 Mar 2027", 31), (deadline.Package, deadline.Due, deadline.DaysLate));

        var approveAll = $"{s.Url}/visits/{visit}/approve-all";
        async Task RefusedAsync(string waiting)
        {
            var res = await s.Alice.PostRawAsync($"{s.Url}/visits/{visit}/submit");
            Assert.Equal(HttpStatusCode.Conflict, res.StatusCode);
            Assert.Contains($"still waiting for approval or rejection: {waiting}.", await res.Content.ReadAsStringAsync());
        }
        await RefusedAsync("Issues 1, Deadlines 1, Uncertain 2");

        // Uncertain has no "Approve all": the server refuses it, and one that names no group. Nothing changes.
        foreach (var body in new object[] { new { group = "Uncertain" }, new { group = "Uncertain", expectedCount = 2 }, new { expectedCount = 4 }, new { } })
            Assert.Equal(HttpStatusCode.BadRequest, (await s.Alice.PostRawAsync(approveAll, body)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await s.Alice.Http.GetAsync($"{approveAll}?group=Uncertain")).StatusCode);
        Assert.All((await s.Alice.ReviewAsync(s.Project, visit)).Report.Findings, f => Assert.Equal(FindingDecision.Pending, f.Decision));

        // "Approve all" in Issues approves only Issues.
        Assert.Equal(1, (await s.Alice.PostAsync<ApproveAllResult>(approveAll, new { group = "Issue", expectedCount = 1 })).Approved);
        review = await s.Alice.ReviewAsync(s.Project, visit);
        Assert.Equal("Wall crack", Assert.Single(review.Report.Findings, f => f.Decision != FindingDecision.Pending).Title);
        Assert.Equal((counts, new GroupCounts(0, 1, 2)), (review.Review.Groups, review.Review.Waiting));
        await RefusedAsync("Deadlines 1, Uncertain 2");
        Assert.Equal(1, (await s.Alice.PostAsync<ApproveAllResult>(approveAll, new { group = "Deadline", expectedCount = 1 })).Approved);
        await RefusedAsync("Uncertain 2");

        // Uncertain ones one by one. A request cannot change the group or the reason.
        var debris = One(review.Report, "Debris pile", "Bedroom");
        var rejected = await s.Alice.PostAsync<FindingDto>($"{s.Url}/findings/{debris.Id}/reject", new { comment = "Only shadows.", group = "Issue", uncertainReason = "none", uncertain = false });
        Assert.Equal((FindingGroup.Uncertain, "the AI is not sure", FindingDecision.Rejected), (rejected.Group, rejected.UncertainReason, rejected.Decision));
        foreach (var send in new[] { HttpMethod.Put, HttpMethod.Patch })
            Assert.Equal(HttpStatusCode.MethodNotAllowed, (await s.Alice.Http.SendAsync(new(send, $"{s.Url}/findings/{debris.Id}") { Content = JsonContent.Create(new { group = "Issue" }) })).StatusCode);
        await RefusedAsync("Uncertain 1");
        await s.Alice.PostAsync<FindingDto>($"{s.Url}/findings/{One(review.Report, "Late: Blocks", "Bathroom").Id}/approve", null);
        await SubmitAsync(s, visit);

        // The supervisor sees the same groups and counts, stored in the report; the rejected finding stays in its group.
        var raw = await s.Nino.Http.GetStringAsync($"{s.Url}/reports/{visit}");
        Assert.Contains("\"group\":\"Deadline\"", raw);
        Assert.Contains("\"uncertainReason\":\"only 1 photo of this room\"", raw);
        var report = await s.Nino.GetAsync<ReportDocument>($"{s.Url}/reports/{visit}");
        Assert.Equal(expected, Lines(report));
        Assert.Equal(FindingDecision.Rejected, One(report, "Debris pile", "Bedroom").Decision);
        Assert.Equal(counts, Assert.Single((await s.Nino.GetAsync<ReportList>($"{s.Url}/reports")).Reports).Groups);
        Assert.Equal(counts, Assert.Single((await s.Nino.GetAsync<FlatHistory>($"{s.Url}/flats/{s.Flat2B}/history")).Visits).Groups);
        Assert.Equal([(FindingGroup.Deadline, null), (FindingGroup.Uncertain, "only 1 photo of this room")],
            (await s.Nino.GetAsync<List<LateWorkItem>>($"{s.Url}/late-work")).Select(i => (i.Group, i.UncertainReason)).Order());

        // The building counts what is open now: not the rejected debris, and not the crack once a person closed it.
        async Task<GroupCounts> OpenAsync(Guid flat) => (await s.Nino.GetAsync<BuildingDto>($"{s.Url}/building")).Floors.SelectMany(f => f.Flats).Single(f => f.Id == flat).Open;
        Assert.Equal((new GroupCounts(1, 1, 1), new GroupCounts(0, 0, 0)), (await OpenAsync(s.Flat2B), await OpenAsync(s.Flat2A)));
        var crack = Assert.Single(await s.Nino.GetAsync<List<DefectDto>>($"{s.Url}/flats/{s.Flat2B}/defects"));
        Assert.Equal((FindingGroup.Issue, null), (crack.Group, crack.UncertainReason));
        await Api.Ensure(await s.Nino.PostRawAsync($"{s.Url}/defects/{crack.Id}/close"), HttpStatusCode.NoContent);
        Assert.Equal(new GroupCounts(0, 1, 1), await OpenAsync(s.Flat2B));
    }

    [Fact]
    public async Task Deadlines_are_sorted_by_days_late()
    {
        var s = await SiteAsync("Groups, sorting", Blocks, Package("Render", "plaster", "2027-01", "2027-04-15"), Package("Plaster", "plaster", "2027-01", "2027-02"));
        var (visit, review) = await VisitAsync(s, (s.Bedroom, "groups-1-bedroom-a.jpg"), (s.Bedroom, "groups-1-bedroom-b.jpg"));
        static List<(string?, string?, int?)> Deadlines(ReportDocument r) => [.. r.Findings.Where(f => f.Group == FindingGroup.Deadline).Select(f => (f.Package, f.Due, f.DaysLate))];
        (string?, string?, int?)[] expected = [("Plaster", "Feb 2027", 62), ("Blocks", "31 Mar 2027", 31), ("Render", "15 Apr 2027", 16)];
        Assert.Equal(expected, Deadlines(review.Report));
        await s.Alice.ApproveEverythingAsync(s.Project, visit);
        Assert.Equal(expected, Deadlines(await SubmitAsync(s, visit)));
    }

    [Fact]
    public async Task The_next_day_each_item_is_new_still_open_or_resolved_in_its_group()
    {
        var s = await SiteAsync("Groups, next day", Blocks);
        var (first, _) = await FirstVisitAsync(s);
        await s.Alice.ApproveEverythingAsync(s.Project, first);
        await SubmitAsync(s, first);

        // One photo of the Bedroom: the blocks are finished, the crack is still there, a cable is new. No photo of the Bathroom.
        host.SetLocalTime(May1.AddDays(1), 12);
        s = s with { Alice = await host.SignInAsync("Alice") };
        var (_, review) = await VisitAsync(s, (s.Bedroom, "groups-2-bedroom.jpg"));
        Assert.Equal(["Issue|New|Exposed cable", "Issue|Unchanged|Wall crack", "Uncertain|Gone|Debris pile"],
            review.Report.Comparison.Findings.Select(i => $"{i.Group}|{i.Change}|{(i.Current ?? i.Previous)!.Title}").Order());
        // An item without a finding today keeps the group it had. Not photographed is neither done nor forgotten.
        Assert.Equal(["Bathroom|NotCheckedNow|Uncertain|", "Bedroom|DoneLate|Deadline|32"],
            review.Report.Schedule!.Items.Select(i => $"{i.Room!.Name}|{i.Change}|{i.Group}|{i.DoneDaysLate}").Order());
    }

    [Fact]
    public async Task Work_is_only_called_done_when_it_is_and_rejected_late_work_was_not_late()
    {
        var s = await SiteAsync("Groups, late work", Blocks, Package("Plaster", "plaster", "2027-04", "2027-12"));
        async Task<(Guid Visit, ReportDocument Report)> NextAsync(string fixture)
        {
            var (visit, review) = await VisitAsync(s, (s.Bedroom, fixture));
            return (visit, review.Report);
        }
        static (string?, int?) Change(ReportDocument r, string package) => r.Schedule!.Items.Where(i => i.Package == package && i.Room!.Name == "Bedroom").Select(i => (i.Change, i.DoneDaysLate)).Single();

        // The blocks are up, the plaster has not been started: it was due to start a month ago.
        var (v1, r1) = await NextAsync("sched-blocks-no-plaster.jpg");
        Assert.Equal("Late: Plaster", Assert.Single(r1.Findings).Title);
        await s.Alice.ApproveEverythingAsync(s.Project, v1);
        await SubmitAsync(s, v1);

        // Now it has been started, which is not the same as done. The blocks look unfinished; Alice says they are not late.
        var (v2, r2) = await NextAsync("sched-2027-bedroom.jpg");
        Assert.Equal((("StartedLate", 30), ("NewlyLate", null)), (Change(r2, "Plaster"), Change(r2, "Blocks")));
        await s.Alice.PostAsync<FindingDto>($"{s.Url}/findings/{Assert.Single(r2.Findings).Id}/reject", new { comment = "They are finished." });
        await SubmitAsync(s, v2);

        // Seen unfinished again: it was not late last time, so it is new.
        var (v3, r3) = await NextAsync("groups-1-bedroom-a.jpg");
        Assert.Equal(("NewlyLate", null), Change(r3, "Blocks"));
        await s.Alice.ApproveEverythingAsync(s.Project, v3);
        await SubmitAsync(s, v3);

        // The supervisor gives the blocks more time: not late any more, but nobody saw them done.
        var key = (await s.Nino.GetAsync<ScheduleDto>($"{s.Url}/schedule")).Packages.Single(p => p.Name == "Blocks").Key;
        await Api.Ensure(await s.Nino.Http.PutAsJsonAsync($"{s.Url}/schedule/packages/{key}", Package("Blocks", "masonry", "2026-07", "2027-06-30"), Api.JsonOptions), HttpStatusCode.OK);
        await s.Nino.PostAsync<ScheduleDto>($"{s.Url}/schedule/publish", null);
        var (_, r4) = await NextAsync("groups-1-bedroom-b.jpg");
        Assert.Equal(("DateMoved", null), Change(r4, "Blocks"));
        Assert.Equal(FindingGroup.Uncertain, r4.Schedule!.Items.Single(i => i.Package == "Blocks" && i.Room!.Name == "Bedroom").Group);   // the group it had: one photo of the room
    }

    [Fact]
    public async Task Missing_items_are_issues_and_a_second_photo_of_the_room_settles_what_one_could_not()
    {
        var s = await SiteAsync("Groups, missing", Blocks);
        await Api.Ensure(await s.Nino.Http.PutAsJsonAsync($"{s.Url}/checks", new { keys = new[] { "|AcUnit", "heating|Pipe", "sewer|Pipe" } }, Api.JsonOptions), HttpStatusCode.OK);

        // One photo of the Bedroom: everything judged from it is uncertain. Alice decides about the pipe right away.
        var (visit, review) = await VisitAsync(s, (s.Bedroom, "groups-1-bedroom-a.jpg"));
        Assert.Equal(["Issue|Ai|Wall crack|Bedroom|", "Uncertain|Missing|Missing: AC unit|Bedroom|only 1 photo of this room", "Uncertain|Missing|Missing: Heating pipe|Bedroom|only 1 photo of this room",
            "Uncertain|Overdue|Late: Blocks|Bedroom|only 1 photo of this room"], Lines(review.Report).Order());
        await s.Alice.PostAsync<FindingDto>($"{s.Url}/findings/{One(review.Report, "Missing: Heating pipe", "Bedroom").Id}/approve", null);

        // The second photo settles what nobody has decided about; a decision keeps the group it was made in.
        (_, review) = await VisitAsync(s, (s.Bedroom, "groups-1-bedroom-b.jpg"), (s.Bathroom, "groups-1-bathroom.jpg"));
        Assert.Equal([
            "Issue|Ai|Wall crack|Bedroom|", "Issue|Missing|Missing: AC unit|Bedroom|",
            "Deadline|Overdue|Late: Blocks|Bedroom|",
            "Uncertain|Missing|Missing: Heating pipe|Bathroom|only 1 photo of this room", "Uncertain|Missing|Missing: Sewer pipe|Bathroom|only 1 photo of this room",
            "Uncertain|Overdue|Late: Blocks|Bathroom|only 1 photo of this room",
            "Uncertain|Ai|Debris pile|Bedroom|the AI is not sure", "Uncertain|Missing|Missing: Heating pipe|Bedroom|only 1 photo of this room"], Lines(review.Report));
        Assert.Equal(FindingDecision.Approved, One(review.Report, "Missing: Heating pipe", "Bedroom").Decision);

        // "Approve all" in Issues covers the missing AC unit: the comparison with the drawing says the same.
        Assert.Equal(2, (await s.Alice.PostAsync<ApproveAllResult>($"{s.Url}/visits/{visit}/approve-all", new { group = "Issue", expectedCount = 2 })).Approved);
        // Rejecting a missing item: it is there, the AI missed it.
        await s.Alice.PostAsync<FindingDto>($"{s.Url}/findings/{One(review.Report, "Missing: Sewer pipe", "Bathroom").Id}/reject", new { comment = "Behind the wall." });
        await s.Alice.ApproveEverythingAsync(s.Project, visit);
        var report = await SubmitAsync(s, visit);
        ReportCheck Item(ReportDocument r, string label, string room) => r.DrawingCheck!.Items.Single(i => i.Label == label && i.Room!.Name == room);
        Assert.Equal((FindingDecision.Approved, false, CheckSource.Employee), (Item(report, "AC unit", "Bedroom").Decision, Item(report, "AC unit", "Bedroom").Present, Item(report, "AC unit", "Bedroom").Source));
        Assert.Equal((FindingDecision.Rejected, true, "Behind the wall."), (Item(report, "Sewer pipe", "Bathroom").Decision, Item(report, "Sewer pipe", "Bathroom").Present, Item(report, "Sewer pipe", "Bathroom").Comment));

        // The next day: still missing in the Bedroom; what was missing in the Bathroom was not photographed, and the sewer pipe was there.
        host.SetLocalTime(May1.AddDays(1), 12);
        s = s with { Alice = await host.SignInAsync("Alice") };
        (_, review) = await VisitAsync(s, (s.Bedroom, "groups-2-bedroom.jpg"));
        Assert.Equal(["AC unit|Bedroom|StillMissing|Uncertain", "Heating pipe|Bathroom|NotCheckedNow|Uncertain", "Heating pipe|Bedroom|StillMissing|Uncertain", "Sewer pipe|Bathroom||"],
            review.Report.DrawingCheck!.Items.Where(i => i.Status != CheckStatus.NotDue).Select(i => $"{i.Label}|{i.Room!.Name}|{i.Change}|{i.Group}").Order());
    }
}

/// <summary>What only a real provider can answer, from its answer to the review: labels this app does not know and circles over the edge.</summary>
public sealed class UnknownLabelTests(UnknownLabelTests.Host host) : IClassFixture<UnknownLabelTests.Host>
{
    public sealed class Host : TestHost
    {
        public FakeClaude Ai { get; } = new();
        protected override IVisionAnalyzer Analyzer => Ai;
    }

    public sealed class FakeClaude : IVisionAnalyzer
    {
        public string Provider => "fake";
        public bool IsDemo => false;
        public bool HasSecondReview { get; set; }
        public IReadOnlySet<string> RuleCodes { get; } = new HashSet<string> { "FRM-03" };

        public Task<AiOutput> AnalyzePhotoAsync(PhotoAnalysisInput i, CancellationToken ct)
        {
            static string F(string title, string rule, string kind, int x1, int x2) => $$"""
                {"rule":"{{rule}}","kind":"{{kind}}","title":"{{title}}","description":"Seen.","question":null,"confidence":"high","urgency":"soon","box":{"x1":{{x1}},"x2":{{x2}},"y1":100,"y2":300} }
                """;
            return Task.FromResult(new AiOutput(Provider, "m", "p", "{\"findings\":[" + string.Join(",",
                F("Known", "FRM-03", "defect", 100, 300), F("Unknown card", "XYZ-99", "defect", 100, 300), F("Unknown kind", "FRM-03", "hazard", 100, 300),
                F("Over the edge", "FRM-03", "defect", i.Width - 200, i.Width + 10), F("To check", "FRM-03", "check", 100, 300)) + "],\"elements\":[],\"stages\":[]}", null, 0.01m));
        }

        /// <summary>Keeps every finding and is sure about all of them.</summary>
        public Task<AiOutput> ReviewVisitAsync(SecondReviewInput i, CancellationToken ct) => Task.FromResult(new AiOutput(Provider, "m", "r",
            "{\"decisions\":{" + string.Join(",", i.Items.Select(x => $"\"{x.Ref}\":{{\"finding\":\"K{x.Ref}\",\"reason\":\"r\"}}")) + "},\"findings\":["
            + string.Join(",", i.Items.Select(x => $"{{\"key\":\"K{x.Ref}\",\"best_item\":\"{x.Ref}\",\"kind\":\"defect\",\"urgency\":\"soon\",\"title\":\"{x.Title}\",\"description\":\"Seen.\",\"question\":null}}"))
            + "],\"same_devices\":[]}", null, 0.01m));

        public Task<AiOutput> CompareAsync(ComparisonInput i, CancellationToken ct) => throw new NotSupportedException();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]   // the second look can settle its own doubts, not a label this app does not know or a cut circle
    public async Task A_finding_with_an_unknown_label_or_a_cut_circle_is_kept_as_uncertain(bool secondLook)
    {
        host.Ai.HasSecondReview = secondLook;
        host.SetLocalTime(TestHost.Day1, 11);
        var nino = await host.SignInAsync("Nino");
        var site = await nino.CreateSiteAsync($"Labels {secondLook}", ("Floor 1", ["1A"]));
        await nino.AssignAsync(site.Id, "Alice");
        var alice = await host.SignInAsync("Alice");
        var photo = await alice.UploadAsync(site.Id, site.Floors[0].Flats[0].Id, "day1-flat2b.jpg");
        var review = await alice.WaitForAnalysisAsync(site.Id, photo.VisitId);
        Assert.Equal(PhotoStatus.Done, Assert.Single(review.Report.Photos).Status);
        Assert.Equal(new[]
        {
            "Known|Issue|",
            "Over the edge|Uncertain|the circle was cut at the edge of the photo",
            secondLook ? "To check|Issue|" : "To check|Uncertain|the AI cannot tell from the photo alone",
            "Unknown card|Uncertain|the AI used a label this app does not know: \"XYZ-99\"",
            "Unknown kind|Uncertain|the AI used a label this app does not know: \"hazard\"",
        }, review.Report.Findings.Select(f => $"{f.Title}|{f.Group}|{f.UncertainReason}").Order(StringComparer.Ordinal));
    }
}
