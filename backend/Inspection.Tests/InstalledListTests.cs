using Inspection.Api.Data;
using Inspection.Api.Endpoints;
using Inspection.Api.Reports;

namespace Inspection.Tests;

/// <summary>"What's there": the rules, without a database.</summary>
public sealed class InstalledListRuleTests
{
    private static readonly Guid P1 = Guid.NewGuid(), P2 = Guid.NewGuid();
    private static InstalledList.Seen See(string type, string? system, int n, Guid photo, InstalledState state = InstalledState.Installed, Guid? id = null, Guid? same = null, string what = "") =>
        new(id ?? Guid.NewGuid(), photo, type, system, n, state, what, same);
    private static ReportSeenItem One(List<ReportSeenItem> l, string label) => Assert.Single(l, x => x.Label == label);

    [Fact]
    public void Pipes_are_listed_by_kind_with_their_states_and_devices_are_counted_once()
    {
        var a = Guid.NewGuid();
        var l = InstalledList.Summarize([
            See("Pipe", "heating", 3, P1, what: "fixed along the wall"), See("Pipe", "heating", 1, P2, InstalledState.Loose, what: "leaning, not in its brackets"),
            See("Pipe", null, 1, P2, InstalledState.Loose),
            See("Radiator", "heating", 1, P1, id: a, same: a), See("Radiator", null, 1, P2, same: a), See("Radiator", null, 1, P2),
            See("Radiator", null, 2, P1, InstalledState.Loose), See("Radiator", null, 1, P2, InstalledState.Loose),
            See("Fittings", "heating", 4, P1), See("Other", null, 2, P2),
        ]);
        Assert.Equal(["Heating pipe", "Pipe, kind not visible", "Radiator"], l.Select(x => x.Label));
        var pipe = One(l, "Heating pipe");
        Assert.Equal((new ReportSeenState(1, 0, 1), P1, "fixed along the wall"), (pipe.State, pipe.PhotoId, pipe.What));
        Assert.Equal(new ReportSeenOther(InstalledState.Loose, "leaning, not in its brackets", P2), pipe.Unfinished);   // the loose one is named too
        Assert.Null(One(l, "Pipe, kind not visible").Unfinished);
        // The same radiator on two photos counts once; loose ones were not matched, so the photo with the most counts.
        Assert.Equal(new ReportSeenState(2, 0, 2), One(l, "Radiator").State);
    }

    [Fact]
    public void Changes_since_the_last_visit()
    {
        var before = InstalledList.Summarize([
            See("Pipe", "water", 1, P1, InstalledState.Loose), See("Cable", "electrical", 1, P1, InstalledState.Started),
            See("AcUnit", "cooling", 1, P1), See("Radiator", "heating", 2, P1), See("Duct", "ventilation", 1, P1)]);
        var now = InstalledList.Summarize([
            See("Pipe", "water", 1, P2), See("Cable", "electrical", 1, P2, InstalledState.Started),
            See("AcUnit", "cooling", 2, P2), See("Radiator", "heating", 1, P2), See("Window", null, 3, P2)]);
        var l = InstalledList.Compare(now, before);
        Assert.Equal((SeenChange.Progress, new ReportSeenState(0, 0, 1)), (One(l, "Water supply pipe").Change, One(l, "Water supply pipe").Before));   // loose → installed
        Assert.Equal(SeenChange.Same, One(l, "Electrical cable").Change);
        Assert.Equal(SeenChange.Progress, One(l, "AC unit").Change);   // 1 → 2
        Assert.Equal(SeenChange.Less, One(l, "Radiator").Change);      // 2 → 1: maybe not photographed
        Assert.Equal((SeenChange.New, null), (One(l, "Window").Change, One(l, "Window").Before));
        var gone = One(l, "Ventilation duct");
        Assert.Equal((SeenChange.NotSeenNow, new ReportSeenState(0, 0, 0), new ReportSeenState(1, 0, 0)), (gone.Change, gone.State, gone.Before));
        Assert.Equal("Ventilation duct", l[^1].Label);
    }

    [Fact]
    public void A_pipe_of_unknown_kind_is_the_one_kind_seen_last_time()
    {
        var before = InstalledList.Summarize([See("Pipe", "heating", 1, P1, InstalledState.Loose)]);
        var l = InstalledList.Compare(InstalledList.Summarize([See("Pipe", null, 1, P2)]), before);
        var pipe = Assert.Single(l);
        Assert.Equal(("Heating pipe", SeenChange.Progress), (pipe.Label, pipe.Change));
        // Two kinds last time: nobody can tell which one it is.
        before = InstalledList.Summarize([See("Pipe", "heating", 1, P1), See("Pipe", "water", 1, P1)]);
        l = InstalledList.Compare(InstalledList.Summarize([See("Pipe", null, 1, P2)]), before);
        Assert.Equal((SeenChange.New, 3), (One(l, "Pipe, kind not visible").Change, l.Count));
    }
}

/// <summary>"What's there" in real reports: a flat without a drawing, over two visits.</summary>
[Collection(ApiCollection.Name)]
public sealed class InstalledListTests(TestHost host)
{
    [Fact]
    public async Task Every_report_lists_what_is_there_and_the_next_one_what_changed()
    {
        host.SetLocalTime(TestHost.Day1, 10);
        var nino = await host.SignInAsync("Nino");
        var site = await nino.CreateSiteAsync("Installed list", ("Floor 2", ["2B"]));
        await nino.AssignAsync(site.Id, "Alice");
        var alice = await host.SignInAsync("Alice");
        var (project, flat) = (site.Id, site.Floors[0].Flats[0].Id);

        var photo = await alice.UploadAsync(project, flat, "day1-flat2b.jpg");
        var first = (await alice.WaitForAnalysisAsync(project, photo.VisitId)).Report;
        Assert.Null(first.DrawingCheck);   // no drawing in this project, and still a list
        var list = first.Installed!;
        Assert.Null(list.ComparedWith);
        Assert.Equal(["Heating pipe", "AC unit", "Radiator"], list.Items.Select(i => i.Label));   // the unknown "Chandelier" was refused
        Assert.All(list.Items, i => Assert.Equal((photo.Id, (SeenChange?)null), (i.PhotoId, i.Change)));

        await alice.ApproveEverythingAsync(project, photo.VisitId);
        var submitted = await alice.PostAsync<ReportDocument>($"/api/v1/projects/{project}/visits/{photo.VisitId}/submit", null);
        Assert.Equal(3, submitted.Installed!.Items.Count);   // frozen with the report

        host.SetLocalTime(TestHost.Day2, 10);
        alice = await host.SignInAsync("Alice");
        var photo2 = await alice.UploadAsync(project, flat, "day2-flat2b.jpg");
        var second = (await alice.WaitForAnalysisAsync(project, photo2.VisitId)).Report.Installed!;
        Assert.Equal(TestHost.Day1, second.ComparedWith);
        var byLabel = second.Items.ToDictionary(i => i.Label);
        Assert.Equal((SeenChange.Progress, 1, 2), (byLabel["AC unit"].Change, byLabel["AC unit"].Before!.Installed, byLabel["AC unit"].State.Installed));
        // Today's pipe of unknown kind is the heating pipe of last time.
        Assert.Equal(SeenChange.Same, byLabel["Heating pipe"].Change);
        Assert.Equal(SeenChange.NotSeenNow, byLabel["Radiator"].Change);
    }
}
