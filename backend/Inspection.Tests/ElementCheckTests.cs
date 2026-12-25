using System.Net;
using System.Text.Json;
using Inspection.Api;
using Inspection.Api.Ai;
using Inspection.Api.Data;
using Inspection.Api.DrawingImport;
using Inspection.Api.Endpoints;
using Inspection.Api.Photos;
using Inspection.Api.Reports;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Inspection.Tests;

/// <summary>The rules of the comparison with the drawing, without a server.</summary>
public sealed class CompareRuleTests
{
    private static readonly Guid Bedroom = Guid.NewGuid(), Bath = Guid.NewGuid(), P1 = Guid.NewGuid(), P2 = Guid.NewGuid();
    private static ElementChecks.Planned Plan(string system, string type, double n, Guid? room = null, string unit = "pcs") => new(room, system, type, unit, n);
    private static ElementChecks.Seen See(string type, string? system, int n, Guid photo, InstalledState state = InstalledState.Installed, Guid? id = null, Guid? same = null) => new(id ?? Guid.NewGuid(), photo, type, system, n, state, same);
    private static ElementChecks.Line One(List<ElementChecks.Line> l, string type) => Assert.Single(l, x => x.Type == type);

    [Fact]
    public void Devices_are_counted_and_the_same_one_on_two_photos_counts_once()
    {
        var plan = new[] { Plan("heating", "Radiator", 2), Plan("heating", "Radiator", 1) };
        var due = new HashSet<string> { "|Radiator" };
        var a = Guid.NewGuid();
        var two = ElementChecks.Compare(plan, [(P1, null), (P2, null)], [See("Radiator", "heating", 1, P1, id: a, same: a), See("Radiator", null, 1, P2, same: a), See("Radiator", null, 1, P2)], due);
        Assert.Equal((3.0, 2, CheckStatus.Missing, false), (One(two, "Radiator").Planned, One(two, "Radiator").Seen, One(two, "Radiator").Status, One(two, "Radiator").FewPhotos));
        var all = ElementChecks.Compare(plan, [(P1, null)], [See("Radiator", null, 4, P1)], due);
        Assert.Equal((CheckStatus.Present, true), (One(all, "Radiator").Status, One(all, "Radiator").FewPhotos));
        // Material lying around, and brackets alone, are not a radiator.
        var loose = ElementChecks.Compare(plan, [(P1, null)], [See("Radiator", null, 3, P1, InstalledState.Loose), See("Radiator", null, 3, P1, InstalledState.Started)], due);
        Assert.Equal((0, CheckStatus.Missing), (One(loose, "Radiator").Seen, One(loose, "Radiator").Status));
    }

    [Fact]
    public void Pipes_are_seen_or_not_and_a_pipe_of_unknown_kind_is_only_clear_when_one_kind_is_planned()
    {
        var due = new HashSet<string> { "heating|Pipe", "water|Pipe" };
        var two = new[] { Plan("heating", "Pipe", 80, unit: "m"), Plan("water", "Pipe", 30, unit: "m") };
        var l = ElementChecks.Compare(two, [(P1, null)], [See("Pipe", null, 5, P1)], due);
        Assert.All(l, x => Assert.Equal(CheckStatus.Unclear, x.Status));
        l = ElementChecks.Compare(two, [(P1, null)], [See("Pipe", "heating", 5, P1, InstalledState.Started)], due);
        Assert.Equal((CheckStatus.Present, 1, CheckStatus.Missing), (l.Single(x => x.System == "heating").Status, l.Single(x => x.System == "heating").Seen, l.Single(x => x.System == "water").Status));
        l = ElementChecks.Compare([two[0]], [(P1, null)], [See("Pipe", null, 1, P1)], due);
        Assert.Equal(CheckStatus.Present, l.Single().Status);
    }

    [Fact]
    public void A_room_without_photos_is_not_checked_and_what_is_not_due_is_never_missing()
    {
        var plan = new[] { Plan("cooling", "AcUnit", 1, Bedroom), Plan("cooling", "AcUnit", 1, Bath), Plan("heating", "Radiator", 1, Bedroom), Plan("heating", "Fittings", 9, Bedroom) };
        var l = ElementChecks.Compare(plan, [(P1, Bedroom)], [], new HashSet<string> { "|AcUnit" });
        Assert.Equal(3, l.Count);   // fittings are not compared
        Assert.Equal(CheckStatus.Missing, l.Single(x => x.RoomId == Bedroom && x.Type == "AcUnit").Status);
        Assert.Equal(CheckStatus.NotChecked, l.Single(x => x.RoomId == Bath).Status);
        Assert.Equal(CheckStatus.NotDue, l.Single(x => x.Type == "Radiator").Status);
        // Photos of the "whole flat" only: one comparison for the flat.
        l = ElementChecks.Compare(plan, [(P1, null)], [], new HashSet<string> { "|AcUnit" });
        Assert.Equal((2.0, (Guid?)null), (One(l, "AcUnit").Planned, One(l, "AcUnit").RoomId));
    }
}

/// <summary>MOD: what the app accepts from the model. Recorded answers are real ones from 20 December 2026, shortened.</summary>
public sealed class ModelAnswerTests
{
    private static readonly string[] Stages = ["Electrical"];
    private static readonly (int, int) Size = (2044, 1788);
    private static readonly HashSet<string> Codes = ["MEP-02", "FRM-03"];
    private static readonly Dictionary<string, string> Map = new AiOptions().Mapping;
    private const string Stage = """ "stages":[{"stage":"Electrical","status":"in_progress","reason":"Cables are clipped to the walls."}] """;

    [Fact]
    public void Findings_with_pixel_boxes_become_circles_with_urgency_and_question()
    {
        var r = AnalysisValidator.ValidatePhoto("""{"findings":[{"rule":"FRM-03","kind":"check","title":"Opening in the floor","description":"An opening beside the duct has no cover.","question":"Who closes it?","confidence":"high","urgency":"now","box":{"x1":511,"y1":894,"x2":1022,"y2":1788}}],"elements":[],""" + Stage + "}", Stages, Size, Codes, Map);
        Assert.True(r.Ok, string.Join(" ", r.Errors));
        var f = Assert.Single(r.Value!.Findings);
        Assert.Equal((true, Urgency.Now, "FRM-03", "Who closes it?"), (f.Uncertain, f.Urgency, f.RuleCode, f.Question));
        Assert.Equal(0.375, f.Ellipse.Cx, 0.01);
        Assert.True(f.Ellipse.Cy + f.Ellipse.Ry <= 1.0001 && f.Ellipse.Rx > 0.125);
    }

    [Fact]
    public void An_open_edge_without_an_urgent_finding_is_a_contradiction()
    {
        const string finding = """{"rule":"FRM-03","kind":"defect","title":"Gap in the rail","description":"The rail ends before the column.","question":null,"confidence":"high","urgency":"now","box":{"x1":10,"y1":10,"x2":60,"y2":120}}""";
        string Answer(string closed, string findings) => "{\"shows\":\"outside\",\"edges\":[{\"where\":\"balcony\",\"closed\":\"" + closed + "\"}],\"findings\":[" + findings + "],\"elements\":[]," + Stage + "}";
        Assert.False(AnalysisValidator.ValidatePhoto(Answer("gap", ""), Stages, Size, Codes, Map).Ok);
        Assert.False(AnalysisValidator.ValidatePhoto(Answer("open", finding.Replace("\"now\"", "\"later\"")), Stages, Size, Codes, Map).Ok);
        var ok = AnalysisValidator.ValidatePhoto(Answer("gap", finding), Stages, Size, Codes, Map);
        Assert.Equal((true, "balcony"), (ok.Value!.Outside, Assert.Single(ok.Value.OpenEdges!)));
        Assert.True(AnalysisValidator.ValidatePhoto(Answer("cannot_tell", ""), Stages, Size, Codes, Map).Ok);
        Assert.True(AnalysisValidator.ValidatePhoto(Answer("closed", ""), Stages, Size, Codes, Map).Ok);
    }

    [Theory]
    [InlineData("\"rule\":\"MEP-02\",\"kind\":\"defect\"", "MEP-02", null)]
    [InlineData("\"rule\":\"XXX-01\",\"kind\":\"defect\"", null, "XXX-01")]             // a card that does not exist
    [InlineData("\"rule\":\"MEP-02\",\"kind\":\"hazard\"", "MEP-02", "hazard")]         // a kind that does not exist
    [InlineData("\"rule\":\"XXX-01\",\"kind\":\"hazard\"", null, "hazard, XXX-01")]
    [InlineData("\"rule\":\"FRAME-3\",\"kind\":\"defect\"", "FRM-03", null)]            // translated by Ai:Mapping
    public void A_label_this_app_does_not_know_does_not_cost_the_finding(string labels, string? rule, string? unknown)
    {
        var map = new Dictionary<string, string>(Map) { ["FRAME-3"] = "FRM-03" };
        var r = AnalysisValidator.ValidatePhoto("{\"findings\":[{" + labels + ",\"title\":\"t\",\"description\":\"d\",\"question\":null,\"confidence\":\"high\",\"urgency\":\"soon\",\"box\":{\"x1\":1,\"y1\":1,\"x2\":50,\"y2\":50}}],\"elements\":[]," + Stage + "}", Stages, Size, Codes, map);
        Assert.True(r.Ok, string.Join(" ", r.Errors));
        var f = Assert.Single(r.Value!.Findings);
        Assert.Equal((rule, unknown, false, false), (f.RuleCode, f.UnknownLabel, f.Uncertain, f.CircleCut));
    }

    [Theory]
    [InlineData(0, 2044, false)]      // from edge to edge
    [InlineData(1900, 2044, false)]   // touches the edge: our larger circle is moved inside, the AI's box was fine
    [InlineData(1900, 2060, true)]    // the AI's own box went over the edge
    [InlineData(-5, 100, true)]
    public void A_box_over_the_edge_of_the_photo_is_cut_there_and_said_so(int x1, int x2, bool cut)
    {
        var r = AnalysisValidator.ValidatePhoto("{\"findings\":[{\"rule\":\"MEP-02\",\"kind\":\"defect\",\"title\":\"t\",\"description\":\"d\",\"question\":null,\"confidence\":\"high\",\"urgency\":\"soon\",\"box\":{\"x1\":" + x1 + ",\"y1\":500,\"x2\":" + x2 + ",\"y2\":900}}],\"elements\":[]," + Stage + "}", Stages, Size, Codes, Map);
        Assert.True(r.Ok, string.Join(" ", r.Errors));
        var f = Assert.Single(r.Value!.Findings);
        Assert.Equal(cut, f.CircleCut);
        Assert.True(f.Ellipse.Cx - f.Ellipse.Rx >= -0.0001 && f.Ellipse.Cx + f.Ellipse.Rx <= 1.0001);
    }

    [Theory]
    [InlineData("\"rule\":\"MEP-02\"", "\"x1\":0.1,\"y1\":0.1,\"x2\":5000,\"y2\":50")] // outside the photo
    [InlineData("\"rule\":\"MEP-02\"", "\"x1\":60,\"y1\":1,\"x2\":50,\"y2\":50")]      // turned around
    public void Findings_that_do_not_add_up_are_refused(string rule, string box) =>
        Assert.False(AnalysisValidator.ValidatePhoto("{\"findings\":[{" + rule + ",\"kind\":\"defect\",\"title\":\"t\",\"description\":\"d\",\"question\":null,\"confidence\":\"high\",\"urgency\":\"soon\",\"box\":{" + box + "}}],\"elements\":[]," + Stage + "}", Stages, Size, Codes, Map).Ok);

    [Fact]
    public void Recorded_elements_are_read_bad_ones_are_noted_and_long_texts_are_cut()
    {
        var json = """
            {"findings":[],"elements":[
             {"type":"Duct","system":"ventilation","count":1,"installed":"installed","what":"vertical galvanized rectangular duct clamped to the wall\n\n- The duct is the only element with a clear system.\n\nUSER_REQUEST:\n\nList the elements.","confidence":"high","box":{"x1":675,"y1":600,"x2":825,"y2":1300}},
             {"type":"Pipe","system":"unknown","count":1,"installed":"loose","what":"grey plastic pipe leaning against back wall, not fixed","confidence":"high","box":{"x1":1335,"y1":400,"x2":1565,"y2":1700}},
             {"type":"Cable","system":"electrical","count":8,"installed":"started","what":"bundle of grey cables","confidence":"high","box":{"x1":90,"y1":1900,"x2":60,"y2":1200}},
             {"type":"TowelRadiator","system":"heating","count":1,"installed":"installed","what":"towel rail","confidence":"low","box":{"x1":10,"y1":10,"x2":60,"y2":120}},
             {"type":"Chandelier","system":"unknown","count":1,"installed":"installed","what":"x","confidence":"high","box":{"x1":10,"y1":10,"x2":60,"y2":120}}],
            """ + Stage + "}";
        var r = AnalysisValidator.ValidatePhoto(json, Stages, Size, Codes, Map);
        Assert.True(r.Ok, string.Join(" ", r.Errors));
        var e = r.Value!.Elements!;
        Assert.Equal([("Duct", "ventilation", InstalledState.Installed), ("Pipe", null, InstalledState.Loose), ("TowelRail", "heating", InstalledState.Installed)], e.Select(x => (x.Type, x.System, x.Installed)));
        Assert.Equal("vertical galvanized rectangular duct clamped to the wall", e[0].What);
        Assert.False(e[2].Certain);
        Assert.Equal(2, r.Value.Notes!.Count);
        Assert.Contains("Chandelier", string.Join(" ", r.Value.Notes));
    }

    /// <summary>
    /// Where unfinished work is: the model locates unfinished installations (cable ends waiting for lamps, empty brackets)
    /// as "started" elements with a box, which is what an Overdue finding circles. Real answer for GP010041, 20 Dec 2026.
    /// It does not locate unfinished surfaces (bare walls, missing plaster): it is not asked to.
    /// </summary>
    [Fact]
    public void Recorded_answers_locate_unfinished_installations()
    {
        var json = """
            {"findings":[],"elements":[
             {"type":"Cable","system":"electrical","count":4,"installed":"started","what":"cables fixed across ceiling with coiled ends for light points","confidence":"high","box":{"x1":360,"y1":0,"x2":1625,"y2":360}},
             {"type":"Cable","system":"electrical","count":1,"installed":"started","what":"single cable down left wall with coiled end","confidence":"high","box":{"x1":480,"y1":300,"x2":825,"y2":1415}},
             {"type":"Pipe","system":"unknown","count":1,"installed":"loose","what":"grey plastic pipe leaning against back wall, not fixed","confidence":"high","box":{"x1":1335,"y1":405,"x2":1565,"y2":1690}},
             {"type":"Other","system":"unknown","count":2,"installed":"started","what":"pipe clamps fixed on back wall, no pipe in them","confidence":"high","box":{"x1":1495,"y1":845,"x2":1565,"y2":1395}},
             {"type":"Duct","system":"ventilation","count":1,"installed":"installed","what":"vertical galvanized duct in right corner","confidence":"high","box":{"x1":1600,"y1":200,"x2":1800,"y2":1700}}],
            """ + Stage + "}";
        var r = AnalysisValidator.ValidatePhoto(json, Stages, Size, Codes, Map);
        Assert.True(r.Ok, string.Join(" ", r.Errors));
        var started = r.Value!.Elements!.Where(e => e.Installed == InstalledState.Started).ToList();
        Assert.Equal(["Cable", "Cable", "Other"], started.Select(e => e.Type));
        // Each comes with a place on the photo, inside it: the ceiling cable ends are in the top fifth.
        Assert.All(started, e => Assert.True(e.Ellipse.Cx is > 0 and < 1 && e.Ellipse.Cy is > 0 and < 1 && e.Ellipse.Rx > 0 && e.Ellipse.Ry > 0));
        Assert.True(started[0].Ellipse.Cy < 0.2);
    }

    [Fact]
    public void Second_review_must_decide_every_item_and_describe_every_finding()
    {
        const string ok = """{"decisions":{"F1":{"finding":"N1","reason":"clear"},"F2":{"finding":"N1","reason":"same pipe"},"F3":{"finding":"dropped","reason":"normal cable end"}},"findings":[{"key":"N1","best_item":"F2","kind":"defect","urgency":"soon","title":"Loose pipe","description":"The pipe has no bracket.","question":null}],"same_devices":[["D1","D3"]]}""";
        var r = AnalysisValidator.ValidateSecondReview(ok, ["F1", "F2", "F3"], ["D1", "D2", "D3"]);
        Assert.True(r.Ok, string.Join(" ", r.Errors));
        Assert.Equal(["F2", "F1"], Assert.Single(r.Value!.Findings).Items);
        Assert.Equal("F3", Assert.Single(r.Value.Dropped).Ref);
        Assert.Equal(["D1", "D3"], Assert.Single(r.Value.SameDevices));
        Assert.False(AnalysisValidator.ValidateSecondReview(ok, ["F1", "F2", "F3", "F4"], []).Ok);              // F4 forgotten
        Assert.False(AnalysisValidator.ValidateSecondReview(ok.Replace("\"key\":\"N1\"", "\"key\":\"N2\""), ["F1", "F2", "F3"], []).Ok);
        Assert.False(AnalysisValidator.ValidateSecondReview(ok.Replace("\"best_item\":\"F2\"", "\"best_item\":\"F3\""), ["F1", "F2", "F3"], []).Ok);
        Assert.False(AnalysisValidator.ValidateSecondReview(ok.Replace("[[\"D1\",\"D3\"]]", "[[\"D1\",\"D3\"],[\"D3\",\"D2\"]]"), ["F1", "F2", "F3"], ["D1", "D2", "D3"]).Ok);
    }

    [Theory]
    [InlineData(5568, 4872)]
    [InlineData(4000, 3000)]
    [InlineData(1200, 900)]
    [InlineData(3000, 3000)]
    public void The_photo_is_never_larger_than_the_model_looks_at(int w, int h)
    {
        var (a, b) = PhotoInspector.ModelSize(w, h);
        Assert.True(Math.Max(a, b) <= 2576 && Math.Ceiling(a / 28.0) * Math.Ceiling(b / 28.0) <= 4784);
        Assert.Equal((double)w / h, (double)a / b, 0.01);
    }
}

/// <summary>The comparison with the drawing through the API, with the demo AI: two visits of flat 2B's Bedroom.</summary>
[Collection(ApiCollection.Name)]
public sealed class ElementCheckTests(TestHost host)
{
    [Fact]
    public async Task Missing_present_not_checked_and_installed_since_the_last_visit()
    {
        host.SetLocalTime(TestHost.Day1, 9);
        var nino = await host.SignInAsync("Nino");
        var site = await nino.CreateSiteAsync("Checks");
        await nino.AssignAsync(site.Id, "Alice");
        var url = $"/api/v1/projects/{site.Id}";
        Assert.Empty(await nino.GetAsync<List<CheckKind>>($"{url}/checks"));
        var drawing = await DrawingTests.UploadAndWait(nino, site.Id, TestHost.Fixture("test-building.dwg"));
        await DrawingTests.Publish(nino, site.Id, drawing.Id);
        var alice = await host.SignInAsync("Alice");
        var building = await alice.GetAsync<BuildingDto>($"{url}/building");
        var plan = await alice.GetAsync<FloorPlan>($"{url}/floors/{building.Floors[1].Id}/plan");
        Guid flat = Guid.Parse(plan.Flats.Single(f => f.Name == "2B").Id), bedroom = Guid.Parse(plan.Rooms.Single(r => r.Name == "Bedroom").Id);

        // What can be checked comes from the drawing; only the supervisor chooses.
        var kinds = await nino.GetAsync<List<CheckKind>>($"{url}/checks");
        Assert.Equal([("|AcUnit", 3.0, 2), ("electrical|Cable", 16.0, 2), ("heating|Pipe", 36.0, 4), ("sewer|Pipe", 5.0, 2), ("|Socket", 4.0, 2)], kinds.OrderBy(k => k.Key, StringComparer.Ordinal).Select(k => (k.Key, k.Quantity, k.Flats)).OrderByDescending(k => k.Key == "|AcUnit"));
        Assert.All(kinds, k => Assert.False(k.Due));
        Assert.Equal(HttpStatusCode.Forbidden, (await alice.Http.PutAsync($"{url}/checks", System.Net.Http.Json.JsonContent.Create(new { keys = new[] { "|AcUnit" } }))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await nino.Http.PutAsync($"{url}/checks", System.Net.Http.Json.JsonContent.Create(new { keys = new[] { "|Boiler" } }))).StatusCode);

        // Day 1: one photo of the Bedroom shows 1 of 2 AC units, a heating pipe, and a radiator nobody planned.
        host.SetLocalTime(TestHost.Day1, 10);
        alice = await host.SignInAsync("Alice");
        nino = await host.SignInAsync("Nino");
        var res = await alice.UploadRawAsync(site.Id, flat, TestHost.Fixture("day1-flat2b.jpg"), roomId: bedroom);
        await Api.Ensure(res, HttpStatusCode.Created);
        var visit1 = (await System.Net.Http.Json.HttpContentJsonExtensions.ReadFromJsonAsync<PhotoDto>(res.Content, Api.JsonOptions))!.VisitId;
        var review = await alice.WaitForAnalysisAsync(site.Id, visit1);
        // Nothing is due yet: shown, but nothing is missing and nothing blocks.
        Assert.All(review.Report.DrawingCheck!.Items, i => Assert.Equal(CheckStatus.NotDue, i.Status));
        Assert.Equal(0, review.Review.PendingChecks);

        // The supervisor switches checks on; the open visit follows at once.
        await Api.Ensure(await nino.Http.PutAsync($"{url}/checks", System.Net.Http.Json.JsonContent.Create(new { keys = new[] { "|AcUnit", "heating|Pipe", "sewer|Pipe" } })), HttpStatusCode.OK);
        review = await alice.ReviewAsync(site.Id, visit1);
        var check = review.Report.DrawingCheck!;
        Assert.Equal([
            "Bathroom|Heating pipe|NotChecked|0", "Bathroom|Sewer pipe|NotChecked|0",
            "Bedroom|AC unit|Missing|1", "Bedroom|Heating pipe|Present|1"], check.Items.Where(i => i.Type != "Socket").Select(i => $"{i.Room?.Name}|{i.Label}|{i.Status}|{i.Seen}"));
        var ac = check.Items.Single(i => i.Type == "AcUnit");
        Assert.Equal((2.0, true, FindingDecision.Pending, CheckSource.Ai), (ac.Planned, ac.FewPhotos, ac.Decision, ac.Source));
        Assert.Equal(("Radiator", 1), check.NotInDrawing.Select(x => (x.Label, x.Count)).Single());   // listed, not a finding
        Assert.DoesNotContain(review.Report.Findings, f => f.Title.Contains("adiator"));
        Assert.Equal(["Bathroom", "Bedroom"], check.Plan.Rooms.Select(r => r.Name));
        // The missing item is a finding like the others. The Bedroom has one photo only, so it is uncertain.
        var missing = Assert.Single(review.Report.Findings, f => f.Kind == FindingKind.Missing);
        Assert.Equal(("Missing: AC unit", "The drawing plans 2 in Bedroom. The photos show 1.", FindingGroup.Uncertain, "only 1 photo of this room", "Bedroom", ac.Id, ac.FindingId),
            (missing.Title, missing.Description, missing.Group!.Value, missing.UncertainReason, missing.Room!.Name, missing.CheckId!.Value, (Guid?)missing.Id));
        Assert.Null(missing.Ellipse);
        Assert.Equal(1, review.Review.PendingChecks);
        Assert.Contains("3 finding(s) still waiting for approval or rejection: Issues 2, Uncertain 1.", review.Review.Blockers);

        // Approve all in Issues leaves it waiting: it needs its own answer.
        await alice.PostAsync<ApproveAllResult>($"{url}/visits/{visit1}/approve-all", new { group = "Issue", expectedCount = 2 });
        Assert.Equal(HttpStatusCode.Conflict, (await alice.PostRawAsync($"{url}/visits/{visit1}/submit")).StatusCode);
        var decide = $"{url}/visits/{visit1}/checks/{ac.Id}/decide";
        Assert.Equal(HttpStatusCode.Forbidden, (await nino.PostRawAsync(decide, new { missing = true })).StatusCode);
        // "It is there": counts as present, said by the employee.
        Assert.Equal(HttpStatusCode.NoContent, (await alice.PostRawAsync(decide, new { missing = false, comment = "behind the door" })).StatusCode);
        ac = (await alice.ReviewAsync(site.Id, visit1)).Report.DrawingCheck!.Items.Single(i => i.Type == "AcUnit");
        Assert.Equal((true, CheckSource.Employee, "behind the door"), (ac.Present, ac.Source, ac.Comment));
        Assert.Equal((FindingDecision.Rejected, "behind the door"), (await alice.ReviewAsync(site.Id, visit1)).Report.Findings.Where(f => f.Id == missing.Id).Select(f => (f.Decision, f.Comment)).Single());
        // …and changing one's mind is possible until the report is submitted, here by approving the finding: the same decision.
        await alice.PostAsync<FindingDto>($"{url}/findings/{missing.Id}/approve", null);
        var report = await alice.PostAsync<ReportDocument>($"{url}/visits/{visit1}/submit", null);
        Assert.False(report.DrawingCheck!.Items.Single(i => i.Type == "AcUnit").Present);
        Assert.Equal(1, (await nino.GetAsync<BuildingDto>($"{url}/building")).Floors[1].Flats.Single(f => f.Id == flat).OpenMissing);
        Assert.Equal(HttpStatusCode.Conflict, (await alice.PostRawAsync(decide, new { missing = false })).StatusCode);
        var frozen = await nino.Http.GetStringAsync($"{url}/reports/{visit1}");

        // Day 2: both AC units are there.
        host.SetLocalTime(TestHost.Day2, 10);
        alice = await host.SignInAsync("Alice");
        nino = await host.SignInAsync("Nino");
        res = await alice.UploadRawAsync(site.Id, flat, TestHost.Fixture("day2-flat2b.jpg"), roomId: bedroom);
        var visit2 = (await System.Net.Http.Json.HttpContentJsonExtensions.ReadFromJsonAsync<PhotoDto>(res.Content, Api.JsonOptions))!.VisitId;
        var second = (await alice.WaitForAnalysisAsync(site.Id, visit2)).Report.DrawingCheck!;
        Assert.Equal((CheckStatus.Present, "InstalledSince"), (second.Items.Single(i => i.Type == "AcUnit").Status, second.Items.Single(i => i.Type == "AcUnit").Change));
        Assert.Equal((TestHost.Day1, 0), (second.ComparedWith, second.Items.Count(i => i.Status == CheckStatus.Missing)));
        // "A pipe" of unknown kind, and only heating is planned in the Bedroom.
        Assert.Equal(CheckStatus.Present, second.Items.Single(i => i is { System: "heating", Room.Name: "Bedroom" }).Status);
        Assert.Equal(frozen, await nino.Http.GetStringAsync($"{url}/reports/{visit1}"));

        await using var scope = host.Services.CreateAsyncScope();
        var notes = await scope.ServiceProvider.GetRequiredService<AppDbContext>().AiJobs.Where(j => j.VisitId == visit1 && j.Kind == AiJobKind.PhotoAnalysis).Select(j => j.ResultJson).SingleAsync();
        Assert.Contains("Unknown element type 'Chandelier' was ignored.", Json.Deserialize<PhotoAnalysisResult>(notes!)!.Notes!);
    }
}

/// <summary>The second look at the findings, with a stand-in for the real provider.</summary>
public sealed class SecondReviewTests(SecondReviewTests.Host host) : IClassFixture<SecondReviewTests.Host>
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
        public bool HasSecondReview => true;
        public bool Broken { get; set; }
        public int Reviews;
        public List<SecondReviewInput> Inputs { get; } = [];

        public Task<AiOutput> AnalyzePhotoAsync(PhotoAnalysisInput i, CancellationToken ct)
        {
            static string F(string title, int x) => "{\"kind\":\"defect\",\"title\":\"" + title + "\",\"description\":\"Seen.\",\"question\":null,\"confidence\":\"high\",\"urgency\":\"soon\",\"box\":{\"x1\":" + x + ",\"y1\":100,\"x2\":" + (x + 200) + ",\"y2\":300}}";
            var json = "{\"findings\":[" + F("Loose pipe", 100) + "," + F("Cable end", 600) + "],\"elements\":[" +
                """{"type":"Radiator","system":"heating","count":1,"installed":"installed","what":"radiator","confidence":"high","box":{"x1":10,"y1":10,"x2":200,"y2":200}}""" + "],\"stages\":[]}";
            Assert.True(i.Jpeg.Length > 1000 && i.Width > 1000);
            return Task.FromResult(new AiOutput(Provider, "m", "p", json, null, 0.03m));
        }

        public Task<AiOutput> ReviewVisitAsync(SecondReviewInput i, CancellationToken ct)
        {
            Interlocked.Increment(ref Reviews);
            lock (Inputs) Inputs.Add(i);
            if (Broken) return Task.FromResult(new AiOutput(Provider, "m", "r", "{}", null, 0.1m));
            var decisions = string.Join(",", i.Items.Select(x => $"\"{x.Ref}\":{{\"finding\":\"{(x.Title == "Cable end" ? "dropped" : "N1")}\",\"reason\":\"r\"}}"));
            var best = i.Items.First(x => x.Title != "Cable end").Ref;
            var same = i.Devices.Count > 1 ? "[" + JsonSerializer.Serialize(i.Devices.Select(d => d.Ref)) + "]" : "[]";
            return Task.FromResult(new AiOutput(Provider, "m", "r", "{\"decisions\":{" + decisions + "},\"findings\":[{\"key\":\"N1\",\"best_item\":\"" + best +
                "\",\"kind\":\"check\",\"urgency\":\"now\",\"title\":\"Pipe without bracket\",\"description\":\"The pipe leans on the wall.\",\"question\":\"Who fixes it?\"}],\"same_devices\":" + same + "}", null, 0.1m));
        }

        public Task<AiOutput> CompareAsync(ComparisonInput i, CancellationToken ct) => throw new NotSupportedException();
    }

    private async Task<(Api Alice, Guid Project, Guid Visit)> VisitAsync(string name)
    {
        host.SetLocalTime(TestHost.Day1, 9);
        var nino = await host.SignInAsync("Nino");
        var site = await nino.CreateSiteAsync(name, ("Floor 1", ["1A"]));
        await nino.AssignAsync(site.Id, "Alice");
        var alice = await host.SignInAsync("Alice");
        await alice.UploadAsync(site.Id, site.Floors[0].Flats[0].Id, "day1-flat2b.jpg");
        var photo = await alice.UploadAsync(site.Id, site.Floors[0].Flats[0].Id, "corridor.jpg");
        return (alice, site.Id, photo.VisitId);
    }

    [Fact]
    public async Task False_alarms_are_dropped_repeats_are_merged_and_the_same_radiator_is_recognised()
    {
        host.Ai.Broken = false;
        var (alice, project, visit) = await VisitAsync("Second look");
        var review = await alice.WaitForAnalysisAsync(project, visit);
        var f = Assert.Single(review.Report.Findings);
        Assert.Equal(("Pipe without bracket", "The pipe leans on the wall. Also on 1 other photo.", true, Urgency.Now, "Who fixes it?"), (f.Title, f.Description, f.Uncertain, f.Urgency, f.Question));
        Assert.Equal(SecondReviewState.Done, review.Review.SecondReviewState);
        // Joined into one finding, but circled on both photos.
        var also = Assert.Single(f.AlsoOn!);
        Assert.Equal(review.Report.Photos.Select(p => p.Id).Order(), new[] { f.PhotoId, also.PhotoId }.Order());
        Assert.Equal(f.Ellipse, also.Ellipse);
        var input = host.Ai.Inputs.Last(i => i.Items.Count == 4);
        Assert.All(input.Items, i => Assert.Null(PhotoInspector.DescribeNonJpeg(i.CloseUp)));
        Assert.Equal((2, 2), (input.Devices.Count, input.Photos.Count));

        await using var scope = host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.Single((await db.SeenElements.Where(s => s.VisitId == visit).ToListAsync()).Select(s => s.SameAsId).Distinct());
        // Nothing disappears: what was dropped is kept with the reason.
        Assert.Equal(3, await db.Findings.IgnoreQueryFilters().CountAsync(x => x.VisitId == visit && x.DroppedReason != null));
        Assert.Equal(0.16m, await db.AiJobs.Where(j => j.VisitId == visit).SumAsync(j => j.CostUsd));
    }

    [Fact]
    public async Task When_the_second_look_fails_every_finding_is_kept_and_the_report_can_go_on()
    {
        host.Ai.Broken = true;
        var before = host.Ai.Reviews;
        var (alice, project, visit) = await VisitAsync("Second look fails");
        var review = await alice.WaitForAnalysisAsync(project, visit);
        Assert.Equal((4, SecondReviewState.Failed), (review.Report.Findings.Count, review.Review.SecondReviewState));
        await Task.Delay(600);
        Assert.Equal(before + 2, host.Ai.Reviews);   // asked twice, then never again
        await alice.ApproveEverythingAsync(project, visit);
        await alice.PostAsync<ReportDocument>($"/api/v1/projects/{project}/visits/{visit}/submit", null);
    }
}
