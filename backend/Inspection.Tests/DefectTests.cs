using System.Net;
using Inspection.Api.Data;
using Inspection.Api.Endpoints;
using Inspection.Api.Reports;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Inspection.Tests;

/// <summary>A defect stays open over any number of visits until a person closes it.</summary>
[Collection(ApiCollection.Name)]
public sealed class DefectTests(TestHost host)
{
    private async Task<(Api Nino, Api Alice, Guid Project, Guid Flat)> SiteAsync(string name)
    {
        host.SetLocalTime(TestHost.Day1, 10);
        var nino = await host.SignInAsync("Nino");
        var site = await nino.CreateSiteAsync(name, ("Floor 2", ["2B"]));
        await nino.AssignAsync(site.Id, "Alice");
        return (nino, await host.SignInAsync("Alice"), site.Id, site.Floors[0].Flats[0].Id);
    }

    private static async Task<(Guid Visit, ReportDocument Draft)> VisitAsync(Api alice, Guid project, Guid flat, string fixture)
    {
        var photo = await alice.UploadAsync(project, flat, fixture);
        return (photo.VisitId, (await alice.WaitForAnalysisAsync(project, photo.VisitId)).Report);
    }

    private static async Task<ReportDocument> SubmitAsync(Api alice, Guid project, Guid visit)
    {
        await alice.ApproveEverythingAsync(project, visit);
        return await alice.PostAsync<ReportDocument>($"/api/v1/projects/{project}/visits/{visit}/submit", null);
    }

    private static Task<List<DefectDto>> Defects(Api who, Guid project, Guid flat) => who.GetAsync<List<DefectDto>>($"/api/v1/projects/{project}/flats/{flat}/defects");

    [Fact]
    public async Task Backdated_submission_keeps_the_newer_defect_picture_and_last_seen_date()
    {
        var (_, _, project, flat) = await SiteAsync("Out of order photos");
        host.SetLocalTime(TestHost.Day3, 10);
        var alice = await host.SignInAsync("Alice");
        var nino = await host.SignInAsync("Nino");
        // A comparison base exists even for the late upload from day one.
        var (baseline, _) = await VisitAsync(alice, project, flat, "corridor.jpg");
        await SubmitAsync(alice, project, baseline);
        var (newer, _) = await VisitAsync(alice, project, flat, "day2-flat2b.jpg");
        await SubmitAsync(alice, project, newer);
        var before = (await Defects(nino, project, flat)).Single(d => d.Title == "Wall crack");

        var (older, _) = await VisitAsync(alice, project, flat, "day1-flat2b.jpg");
        await SubmitAsync(alice, project, older);
        var after = (await Defects(nino, project, flat)).Single(d => d.Title == "Wall crack");
        Assert.Equal((before.Id, TestHost.Day2, before.PhotoId), (after.Id, after.LastSeenOn, after.PhotoId));
    }

    [Fact]
    public async Task A_defect_nobody_photographed_on_the_second_visit_is_still_there_on_the_third()
    {
        var (nino, alice, project, flat) = await SiteAsync("Defects");
        var (v1, _) = await VisitAsync(alice, project, flat, "day1-flat2b.jpg");
        Assert.Empty(await Defects(nino, project, flat));   // a draft changes nothing
        await SubmitAsync(alice, project, v1);
        Assert.Equal(["Debris pile", "Wall crack"], (await Defects(nino, project, flat)).Select(d => d.Title).Order());

        // Visit 2: only the corridor. Both old ones are "not photographed".
        var (v2, draft2) = await VisitAsync(alice, project, flat, "corridor.jpg");
        Assert.Equal(2, draft2.Comparison.Findings.Count(i => i.Change == ComparisonChange.NotPhotographed));
        await SubmitAsync(alice, project, v2);
        Assert.Equal(5, (await Defects(nino, project, flat)).Count(d => d.Status == DefectStatus.Open));

        // Visit 3: the crack is back in the picture, compared with the photo of visit 1.
        host.SetLocalTime(TestHost.Day2, 10);
        alice = await host.SignInAsync("Alice");
        nino = await host.SignInAsync("Nino");
        var (v3, draft3) = await VisitAsync(alice, project, flat, "day2-flat2b.jpg");
        var crack = draft3.Comparison.Findings.Single(i => i.Previous?.Title == "Wall crack");
        Assert.Equal((ComparisonChange.Worse, (DateOnly?)TestHost.Day1, (DateOnly?)TestHost.Day1), (crack.Change, crack.OpenSince, crack.Previous!.SeenOn));
        var debris = draft3.Comparison.Findings.Single(i => i.Previous?.Title == "Debris pile");
        Assert.Equal((ComparisonChange.Gone, false), (debris.Change, debris.Closed));

        // "Gone" is what the AI thinks. Alice closes it; this report still shows it, as closed.
        var close = $"/api/v1/projects/{project}/defects/{debris.DefectId}/close";
        Assert.Equal(HttpStatusCode.Conflict, (await alice.PostRawAsync(close, new { visitId = v1 })).StatusCode);   // a submitted report is final
        Assert.Equal(HttpStatusCode.NoContent, (await alice.PostRawAsync(close, new { comment = "swept", visitId = v3 })).StatusCode);
        var report3 = await SubmitAsync(alice, project, v3);
        Assert.True(report3.Comparison.Findings.Single(i => i.Previous?.Title == "Debris pile").Closed);

        var all = await Defects(nino, project, flat);
        var closed = Assert.Single(all, d => d.Status == DefectStatus.Closed);
        Assert.Equal(("Debris pile", "Alice", "swept"), (closed.Title, closed.ClosedBy, closed.ClosedComment));
        var open = all.Where(d => d.Status == DefectStatus.Open).ToList();
        // The crack is one defect over three visits; the corridor's "gone" ones stay open, nobody closed them.
        Assert.Equal(["Debris", "Exposed cable", "Hanging cables", "Loose tubing", "Wall crack"], open.Select(d => d.Title).Order());
        Assert.Equal((TestHost.Day1, TestHost.Day2), open.Where(d => d.Title == "Wall crack").Select(d => (d.OpenedOn, d.LastSeenOn)).Single());
        Assert.Equal(5, (await nino.GetAsync<BuildingDto>($"/api/v1/projects/{project}/building")).Floors[0].Flats[0].OpenDefects);

        // Visit 4 no longer asks about the closed one, and reports already submitted did not change.
        host.SetLocalTime(TestHost.Day3, 10);
        alice = await host.SignInAsync("Alice");
        var (_, draft4) = await VisitAsync(alice, project, flat, "day3-windows-only.jpg");
        Assert.DoesNotContain(draft4.Comparison.Findings, i => i.Previous?.Title == "Debris pile");
        Assert.Equal(5, draft4.Comparison.Findings.Count);
    }

    [Fact]
    public async Task Closing_is_recorded_can_be_undone_and_is_undone_when_the_report_says_it_is_still_there()
    {
        var (nino, alice, project, flat) = await SiteAsync("Defects closed");
        var (v1, _) = await VisitAsync(alice, project, flat, "day1-flat2b.jpg");
        await SubmitAsync(alice, project, v1);
        var crack = (await Defects(nino, project, flat)).Single(d => d.Title == "Wall crack");
        var url = $"/api/v1/projects/{project}/defects/{crack.Id}";
        var giorgi = await host.SignInAsync("Giorgi");
        Assert.Equal(HttpStatusCode.NotFound, (await giorgi.PostRawAsync($"{url}/close")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await nino.PostRawAsync($"{url}/close", new { comment = "repaired" })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await nino.PostRawAsync($"{url}/close")).StatusCode);   // twice is once
        Assert.Equal("repaired", (await Defects(nino, project, flat)).Single(d => d.Id == crack.Id).ClosedComment);
        Assert.Equal(HttpStatusCode.NoContent, (await nino.PostRawAsync($"{url}/reopen")).StatusCode);
        Assert.Equal(["defect.closed", "defect.reopened"], (await nino.GetAsync<List<AuditDto>>($"/api/v1/projects/{project}/audit")).Where(a => a.EntityId == crack.Id).Select(a => a.Action));

        // Closed during visit 2, but the same report approves a finding that shows it.
        host.SetLocalTime(TestHost.Day2, 10);
        alice = await host.SignInAsync("Alice");
        var (v2, _) = await VisitAsync(alice, project, flat, "day2-flat2b.jpg");
        Assert.Equal(HttpStatusCode.NoContent, (await alice.PostRawAsync($"{url}/close", new { visitId = v2 })).StatusCode);
        await SubmitAsync(alice, project, v2);
        Assert.Equal(DefectStatus.Open, (await Defects(alice, project, flat)).Single(d => d.Id == crack.Id).Status);
    }

    [Fact]
    public async Task Reports_from_before_the_list_existed_are_added_once()
    {
        var (nino, alice, project, flat) = await SiteAsync("Defects before");
        var (v1, _) = await VisitAsync(alice, project, flat, "day1-flat2b.jpg");
        await SubmitAsync(alice, project, v1);
        host.SetLocalTime(TestHost.Day2, 10);
        alice = await host.SignInAsync("Alice");
        var (v2, _) = await VisitAsync(alice, project, flat, "day2-flat2b.jpg");
        await SubmitAsync(alice, project, v2);

        await using var scope = host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        // As the database looked before this version.
        await db.Findings.Where(f => f.ProjectId == project).ExecuteUpdateAsync(u => u.SetProperty(f => f.DefectId, (Guid?)null));
        await db.Defects.Where(d => d.ProjectId == project).ExecuteDeleteAsync();
        await db.Visits.Where(v => v.ProjectId == project).ExecuteUpdateAsync(u => u.SetProperty(v => v.DefectsAppliedAt, (DateTimeOffset?)null));

        var register = scope.ServiceProvider.GetRequiredService<DefectRegister>();
        Assert.Equal(2, await register.BackfillAsync(default));
        Assert.Equal(0, await register.BackfillAsync(default));
        nino = await host.SignInAsync("Nino");
        var list = await Defects(nino, project, flat);
        Assert.Equal([("Debris pile", DefectStatus.Closed), ("Exposed cable", DefectStatus.Open), ("Wall crack", DefectStatus.Open)], list.Select(d => (d.Title, d.Status)).OrderBy(d => d.Title));
        Assert.Equal(TestHost.Day1, list.Single(d => d.Title == "Wall crack").OpenedOn);
    }
}
