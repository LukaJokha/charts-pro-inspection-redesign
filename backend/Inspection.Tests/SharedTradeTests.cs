using System.Net;
using Inspection.Api.Data;
using Inspection.Api.Endpoints;
using Inspection.Api.Reports;

namespace Inspection.Tests;

/// <summary>Several work packages of one trade, stray lines in the drawing, the start day, and rooms nobody checked.</summary>
public class SharedTradeRuleTests
{
    private static readonly Guid Photo = Guid.NewGuid();
    private static readonly DateOnly Start = new(2026, 12, 1), Finish = new(2027, 1, 31);

    private static ScheduleRules.Deliverable Run(string system, CheckStatus status, bool there = false) =>
        new($"{system}|Pipe", status, status == CheckStatus.Present ? 1 : 0, 10, true, there);

    private static (SeenState Seen, string Note) Shared(ScheduleRules.Deliverable[] items, StageStatus? stage, ExpectedState expected = ExpectedState.InProgress,
        bool unfinished = false, bool othersMayBeOpen = true) =>
        ScheduleRules.SeenSharingTrade(true, items, stage, expected, unfinished, othersMayBeOpen);

    [Fact]
    public void Water_has_not_started_because_the_sewer_has()
    {
        Assert.Equal(SeenState.NotStarted, Shared([Run("water", CheckStatus.Missing)], StageStatus.InProgress).Seen);
    }

    [Fact]
    public void A_pipe_of_unknown_kind_is_not_checked_unless_the_model_says_not_started()
    {
        var unclear = Shared([Run("water", CheckStatus.Unclear), new("|FloorDrain", CheckStatus.Missing, 0, 1, false, false)], StageStatus.InProgress);
        Assert.Equal(SeenState.NotChecked, unclear.Seen);
        Assert.Contains("which kind", unclear.Note);
        Assert.Equal(SeenState.NotStarted, Shared([Run("water", CheckStatus.Unclear)], StageStatus.NotStarted).Seen);
    }

    [Fact]
    public void A_finished_sewer_is_not_late_because_the_water_is_unfinished()
    {
        var visit = new DateOnly(2027, 2, 10);
        // Seen, but one visible pipe does not prove that all of them are done either: no verdict.
        var seen = Shared([Run("sewer", CheckStatus.Present)], StageStatus.InProgress, ExpectedState.Done);
        Assert.Equal((ScheduleResult.NotChecked, (int?)null), ScheduleRules.Judge(ExpectedState.Done, seen.Seen, Start, Finish, visit));
        Assert.Equal(SeenState.Done, Shared([Run("sewer", CheckStatus.Present)], StageStatus.Done, ExpectedState.Done).Seen);
        // Really unfinished: still late.
        foreach (var open in new[] { Shared([Run("sewer", CheckStatus.Present)], StageStatus.InProgress, ExpectedState.Done, unfinished: true), Shared([Run("sewer", CheckStatus.Missing)], StageStatus.InProgress, ExpectedState.Done) })
            Assert.Equal((ScheduleResult.Late, 10), ScheduleRules.Judge(ExpectedState.Done, open.Seen, Start, Finish, visit));
        Assert.Equal(SeenState.Done, Shared([Run("sewer", CheckStatus.Missing, there: true)], StageStatus.InProgress).Seen);   // "It is there"
    }

    [Fact]
    public void Without_items_of_its_own_unfinished_work_is_only_blamed_on_a_package_when_it_can_be_no_other()
    {
        Assert.Equal(SeenState.NotChecked, Shared([], StageStatus.InProgress, ExpectedState.Done).Seen);
        Assert.Equal(SeenState.InProgress, Shared([], StageStatus.InProgress, ExpectedState.Done, othersMayBeOpen: false).Seen);
        Assert.Equal(SeenState.InProgress, Shared([], StageStatus.InProgress).Seen);
        Assert.Equal(SeenState.NotStarted, Shared([], StageStatus.NotStarted, ExpectedState.Done).Seen);
    }

    [Fact]
    public void A_visible_pipe_or_cable_does_not_prove_the_work_is_done_while_the_trade_is_open()
    {
        var cable = Run("electrical", CheckStatus.Present);
        var socket = new ScheduleRules.Deliverable("|Socket", CheckStatus.Present, 4, 4, false, false);
        Assert.Equal(SeenState.NotChecked, Shared([cable], StageStatus.InProgress, ExpectedState.Done).Seen);
        Assert.Equal(SeenState.NotChecked, Shared([cable], StageStatus.InProgress, ExpectedState.Done, othersMayBeOpen: false).Seen);
        Assert.Equal(SeenState.InProgress, Shared([cable], StageStatus.InProgress).Seen);   // not due yet: seen, not finished
        Assert.Equal(SeenState.Done, Shared([cable], StageStatus.NotVisible, ExpectedState.Done).Seen);   // nothing says it is open
        Assert.Equal(SeenState.Done, Shared([cable, socket], StageStatus.InProgress, ExpectedState.Done).Seen);   // devices are counted
    }

    [Fact]
    public void A_package_is_left_out_only_where_the_drawing_really_plans_it_and_another_one_of_the_trade_remains()
    {
        var flats = Enumerable.Range(0, 8).Select(_ => new Flat { Id = Guid.NewGuid(), Name = "x" }).ToList();
        WorkPackage P(string name) => new() { Id = Guid.NewGuid(), Key = Guid.NewGuid(), Name = name, Trade = "electrical" };
        WorkPackage cables = P("Cables"), sockets = P("Sockets"), lamps = P("Lamps");
        bool Has(int withSockets, WorkPackage package, params WorkPackage[] all)
        {
            var set = new ScheduleService.PackageSet([.. all], all.Select(p => new WorkPackageScope { PackageId = p.Id }).ToLookup(s => s.PackageId),
                Array.Empty<WorkPackageDeliverable>().ToLookup(d => d.PackageId), Array.Empty<Guid>().ToLookup(d => d));
            var keys = new Dictionary<Guid, HashSet<string>> { [cables.Id] = ["electrical|Cable"], [sockets.Id] = ["|Socket"], [lamps.Id] = [] };
            var planned = flats.Select((f, i) => (f.Id, Keys: new HashSet<string>(i < withSockets ? ["electrical|Cable", "|Socket"] : ["electrical|Cable"]))).ToDictionary(x => x.Id, x => x.Keys);
            return new WorkInFlats(set, keys, planned).Has(package, flats[^1]);
        }
        Assert.False(Has(4, sockets, cables, sockets));
        Assert.True(Has(4, cables, cables, sockets));
        Assert.False(Has(4, sockets, lamps, sockets));   // the lamps list no items: they take the trade's rating
        Assert.True(Has(4, sockets, sockets));           // the trade's only package: judged by the trade
        Assert.True(Has(1, sockets, cables, sockets));   // drawn in one flat of eight: not a real plan
        Assert.True(Has(8, sockets, cables, sockets));
    }

    [Fact]
    public void Finished_work_stays_finished_when_the_room_is_not_checked_again()
    {
        Assert.Equal(ScheduleResult.OnTrack, ScheduleRules.Carried(ScheduleResult.NotChecked, SeenState.Done));
        Assert.Equal(ScheduleResult.NotChecked, ScheduleRules.Carried(ScheduleResult.NotChecked, SeenState.InProgress));
        Assert.Equal(ScheduleResult.NotChecked, ScheduleRules.Carried(ScheduleResult.NotChecked, null));
        Assert.Equal(ScheduleResult.Late, ScheduleRules.Carried(ScheduleResult.Late, SeenState.Done));
    }

    [Fact]
    public void An_unclear_pipe_is_not_noted_as_none_seen()
    {
        Assert.Equal("It is not clear which of the planned items are seen, stage in progress.", ScheduleRules.Seen(true, [Run("sewer", CheckStatus.Unclear)], StageStatus.InProgress).Note);
        Assert.Equal("None of the planned items seen, stage not started.", ScheduleRules.Seen(true, [Run("sewer", CheckStatus.Missing)], StageStatus.NotStarted).Note);
    }

    [Fact]
    public void Stray_cables_in_a_few_flats_are_not_an_electrical_plan()
    {
        var flats = Enumerable.Range(0, 44).Select(_ => Guid.NewGuid()).ToList();
        List<(Guid, string, string?)> Items(int withCable) =>
            [.. flats.Select(f => (f, "Radiator", (string?)"heating")), .. flats.Take(withCable).Select(f => (f, "Cable", (string?)"electrical"))];
        ElementChecks.Seen[] cable = [new(Guid.NewGuid(), Photo, "Cable", "electrical", 1, InstalledState.Installed, null)];
        StageStatus? Wiring(int withCable) => StageFromDrawing.Decide(["electrical"], StageStatus.InProgress, StageFromDrawing.Covered(Items(withCable)), [], [(Photo, null)], cable)?.Status;

        Assert.Null(Wiring(3));
        Assert.Equal(StageStatus.Done, Wiring(11));   // a quarter of the flats: a real plan
        Assert.Contains("heating", StageFromDrawing.Covered(Items(3)));
    }

    [Fact]
    public void Work_is_not_late_on_its_first_day()
    {
        Assert.Equal((ScheduleResult.OnTrack, (int?)null), ScheduleRules.Judge(ExpectedState.InProgress, SeenState.NotStarted, Start, Finish, Start));
        Assert.Equal((ScheduleResult.Late, 1), ScheduleRules.Judge(ExpectedState.InProgress, SeenState.NotStarted, Start, Finish, Start.AddDays(1)));
    }

    [Fact]
    public void A_room_nobody_checked_is_not_hidden()
    {
        Assert.Equal(ScheduleResult.NotChecked, ScheduleRules.Worst([ScheduleResult.OnTrack, ScheduleResult.NotChecked]));
        Assert.Equal(ScheduleResult.Late, ScheduleRules.Worst([ScheduleResult.NotChecked, ScheduleResult.Late]));
        Assert.Equal(SeenState.InProgress, ScheduleRules.Combine([SeenState.Done, SeenState.NotChecked]));
        Assert.Equal(SeenState.Done, ScheduleRules.Combine([SeenState.Done, SeenState.Done]));
        Assert.Equal(SeenState.NotStarted, ScheduleRules.Combine([SeenState.NotStarted, SeenState.NotChecked]));
        Assert.Equal(SeenState.NotChecked, ScheduleRules.Combine([SeenState.NotChecked]));
    }
}

/// <summary>The same through the app: two electrical packages in one flat, from the photo to the report.</summary>
[Collection(ApiCollection.Name)]
public sealed class SharedTradeReportTests(TestHost host)
{
    [Fact]
    public async Task Two_packages_of_one_trade_are_judged_by_their_own_items()
    {
        host.SetLocalTime(TestHost.Day1, 9);
        var nino = await host.SignInAsync("Nino");
        var project = await nino.CreateSiteAsync("Shared trade");
        await nino.AssignAsync(project.Id, "Alice");
        var drawing = await DrawingTests.UploadAndWait(nino, project.Id, TestHost.Fixture("test-building.dwg"));
        await DrawingTests.Publish(nino, project.Id, drawing.Id, withSchedule: false);
        var url = $"/api/v1/projects/{project.Id}";
        var floor2 = (await nino.GetAsync<BuildingDto>($"{url}/building")).Floors.Single(f => f.Name == "Floor 2");
        await nino.PostAsync<ScheduleDto>($"{url}/schedule/packages", ScheduleTests.Package("Sockets", "electrical", "2028", "2028-06-30", floor2.Id, ["Socket"]), HttpStatusCode.Created);
        await nino.PostAsync<ScheduleDto>($"{url}/schedule/packages", ScheduleTests.Package("Lamps", "electrical", "2028", "2028-12", floor2.Id), HttpStatusCode.Created);
        await nino.PostAsync<ScheduleDto>($"{url}/schedule/publish", null);

        host.SetLocalTime(new DateOnly(2028, 7, 15), 12);
        var alice = await host.SignInAsync("Alice");
        var photo = await alice.UploadRawAsync(project.Id, floor2.Flats.Single(f => f.Name == "2A").Id, TestHost.Fixture("sched-2028-flat2a.jpg"));
        await Api.Ensure(photo, HttpStatusCode.Created);
        var visit = (await System.Net.Http.Json.HttpContentJsonExtensions.ReadFromJsonAsync<PhotoDto>(photo.Content, Api.JsonOptions))!.VisitId;
        var report = (await alice.WaitForAnalysisAsync(project.Id, visit)).Report;

        // The model says electrical is in progress. No socket is seen, so the sockets have not started, whatever the lamps do.
        var sockets = Assert.Single(report.Schedule!.Items, i => i.Package == "Sockets");
        Assert.Equal((SeenState.NotStarted, ScheduleResult.Late, 15), (sockets.Seen, sockets.Result, sockets.DaysLate));
        Assert.Equal((SeenState.InProgress, ScheduleResult.OnTrack), report.Schedule.Items.Where(i => i.Package == "Lamps").Select(i => (i.Seen, i.Result)).Single());
    }
}
