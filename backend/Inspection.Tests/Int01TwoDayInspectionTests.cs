using System.Net;
using System.Text.Json;
using Inspection.Api;
using Inspection.Api.Data;
using Inspection.Api.Endpoints;
using Inspection.Api.Reports;

namespace Inspection.Tests;

/// <summary>INT-01 Two-day inspection (the main flow), through the public API only.</summary>
[Collection(ApiCollection.Name)]
public sealed class Int01TwoDayInspectionTests(TestHost host)
{
    [Fact]
    public async Task Two_day_inspection_of_flat_2B()
    {
        // 1. Seed created Nino, Alice and Giorgi (StartupTasks); signing in proves they exist.
        host.SetLocalTime(TestHost.Day1, 9);
        var nino = await host.SignInAsync("Nino");
        var alice = await host.SignInAsync("Alice");
        var giorgi = await host.SignInAsync("Giorgi");
        var giorgiProjectsBefore = await giorgi.GetAsync<List<ProjectSummary>>("/api/v1/projects");

        // 2. Nino creates Demo Site with Floor 1 (1A, 1B) and Floor 2 (2A, 2B) and assigns Alice.
        var site = await nino.CreateSiteAsync("Demo Site", ("Floor 1", ["1A", "1B"]), ("Floor 2", ["2A", "2B"]));
        await nino.AssignAsync(site.Id, "Alice");
        var aliceProjects = await alice.GetAsync<List<ProjectSummary>>("/api/v1/projects");
        var seen = Assert.Single(aliceProjects, p => p.Id == site.Id);
        Assert.Equal((2, 4, 8), (seen.FloorCount, seen.FlatCount, seen.StageCount));
        Assert.Equal(ProjectRole.Employee, seen.MyRole);
        var giorgiProjects = await giorgi.GetAsync<List<ProjectSummary>>("/api/v1/projects");
        Assert.DoesNotContain(giorgiProjects, p => p.Id == site.Id);
        Assert.Equal(giorgiProjectsBefore.Count, giorgiProjects.Count);

        var flat2B = site.Floors.Single(f => f.Name == "Floor 2").Flats.Single(f => f.Name == "2B");

        // 3. Day 1, 10:00. Alice takes day1-flat2b.jpg with the GoPro; the app uploads it.
        host.SetLocalTime(TestHost.Day1, 10);
        alice = await host.SignInAsync("Alice");
        nino = await host.SignInAsync("Nino");
        var photo1 = await alice.UploadAsync(site.Id, flat2B.Id, "day1-flat2b.jpg", "100GOPRO/GOPR0042.JPG");
        var drafts = await alice.GetAsync<List<DraftVisitDto>>($"/api/v1/projects/{site.Id}/visits/drafts");
        var draft1 = Assert.Single(drafts);
        Assert.Equal((flat2B.Id, TestHost.Day1), (draft1.FlatId, draft1.VisitDate));
        Assert.Equal(draft1.VisitId, photo1.VisitId);

        var original = await alice.Http.GetByteArrayAsync($"/api/v1/projects/{site.Id}/photos/{photo1.Id}/original");
        Assert.Equal(TestHost.Fixture("day1-flat2b.jpg"), original);
        Assert.Equal("HERO12 Black", photo1.CameraModel);
        Assert.Equal("C3501325471234", photo1.CameraSerial);
        Assert.Equal("100GOPRO/GOPR0042.JPG", photo1.GoProFileName);
        Assert.Equal(CaptureTimeSource.Exif, photo1.CaptureTimeSource);
        Assert.Equal(new DateTimeOffset(2026, 12, 14, 10, 0, 0, TimeSpan.FromHours(4)), photo1.CapturedAt);

        var review1 = await alice.WaitForAnalysisAsync(site.Id, draft1.VisitId);
        Assert.Equal(PhotoStatus.Done, Assert.Single(review1.Report.Photos).Status);

        // 4. The AI report: two findings with circles inside the photo, stage statuses, 37.5 %, first inspection.
        Assert.Equal(["Wall crack", "Debris pile"], review1.Report.Findings.Select(f => f.Title));
        Assert.All(review1.Report.Findings, f => AssertInside(f.Ellipse));
        AssertStages(review1.Report, ("Structure", StageStatus.Done), ("Walls and plaster", StageStatus.Done),
            ("Electrical", StageStatus.InProgress), ("Plumbing", StageStatus.InProgress), ("Windows", StageStatus.NotStarted),
            ("Flooring", StageStatus.NotStarted), ("Painting", StageStatus.NotStarted), ("Fixtures", StageStatus.NotStarted));
        Assert.Equal(37.5m, review1.Report.Progress.Percent);
        Assert.Equal("FirstInspection", review1.Report.Comparison.Kind);
        Assert.Equal("First inspection of this flat", review1.Report.Comparison.Message);
        Assert.True(review1.Report.Ai.Demo);

        var ninoView = await nino.Http.GetAsync($"/api/v1/projects/{site.Id}/visits/{draft1.VisitId}/review");
        Assert.Equal(HttpStatusCode.Forbidden, ninoView.StatusCode);
        var ninoList = await nino.GetAsync<ReportList>($"/api/v1/projects/{site.Id}/reports");
        Assert.Empty(ninoList.Reports);
        Assert.Equal(1, ninoList.DraftVisitsInProgress);
        Assert.Equal(HttpStatusCode.NotFound, (await nino.Http.GetAsync($"/api/v1/projects/{site.Id}/reports/{draft1.VisitId}")).StatusCode);

        // 5. Alice approves the crack, then Approve all for the rest, and submits.
        var crack = review1.Report.Findings.Single(f => f.Title == "Wall crack");
        var debris = review1.Report.Findings.Single(f => f.Title == "Debris pile");
        await alice.PostAsync<FindingDto>($"/api/v1/projects/{site.Id}/findings/{crack.Id}/approve", null);
        var preview = await alice.GetAsync<ApproveAllPreview>($"/api/v1/projects/{site.Id}/visits/{draft1.VisitId}/approve-all?group=Issue");
        Assert.Equal((1, 1), (preview.ToApprove, preview.AlreadyApproved));
        var bulk = await alice.PostAsync<ApproveAllResult>($"/api/v1/projects/{site.Id}/visits/{draft1.VisitId}/approve-all", new { group = "Issue", expectedCount = 1 });
        Assert.Equal(1, bulk.Approved);
        var submitted1 = await alice.PostAsync<ReportDocument>($"/api/v1/projects/{site.Id}/visits/{draft1.VisitId}/submit", null);
        Assert.Equal(ReportStatus.Submitted, submitted1.Status);
        Assert.All(submitted1.Findings, f => Assert.Equal(FindingDecision.Approved, f.Decision));
        Assert.False(submitted1.Findings.Single(f => f.Id == crack.Id).DecidedInBulk);
        Assert.True(submitted1.Findings.Single(f => f.Id == debris.Id).DecidedInBulk);

        var audit = await nino.GetAsync<List<AuditDto>>($"/api/v1/projects/{site.Id}/audit");
        var debrisHistory = Assert.Single(audit, a => a.EntityId == debris.Id && a.Action == "finding.approved");
        Assert.Contains("\"bulk\":true", debrisHistory.After);
        Assert.Equal("Approve all", debrisHistory.Reason);

        var day1Snapshot = await nino.Http.GetStringAsync($"/api/v1/projects/{site.Id}/reports/{draft1.VisitId}");
        var day1Hash = Hashing.Sha256Hex(day1Snapshot);
        Assert.Equal(HttpStatusCode.Conflict, (await alice.PostRawAsync($"/api/v1/projects/{site.Id}/findings/{crack.Id}/reject", new { comment = "changed my mind" })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await alice.PostRawAsync($"/api/v1/projects/{site.Id}/visits/{draft1.VisitId}/submit")).StatusCode);

        // 6. Nino sees the day 1 report for Floor 2 / Flat 2B with 37.5 %, Alice, both findings and circles.
        var list1 = await nino.GetAsync<ReportList>($"/api/v1/projects/{site.Id}/reports");
        var item1 = Assert.Single(list1.Reports);
        Assert.Equal(("Floor 2", "2B", TestHost.Day1, 37.5m, "Alice"), (item1.FloorName, item1.FlatName, item1.VisitDate, item1.Progress, item1.Employee!.Name));
        var ninoReport1 = await nino.GetAsync<ReportDocument>($"/api/v1/projects/{site.Id}/reports/{draft1.VisitId}");
        Assert.Equal(2, ninoReport1.Findings.Count);
        Assert.All(ninoReport1.Findings, f => AssertInside(f.Ellipse));
        Assert.Equal(review1.Report.Findings.Select(f => f.Ellipse), ninoReport1.Findings.Select(f => f.Ellipse));

        // 7. Day 2, 10:00. Same floor and flat, day2-flat2b.jpg.
        host.SetLocalTime(TestHost.Day2, 10);
        alice = await host.SignInAsync("Alice");
        nino = await host.SignInAsync("Nino");
        var photo2 = await alice.UploadAsync(site.Id, flat2B.Id, "day2-flat2b.jpg", "100GOPRO/GOPR0057.JPG");
        Assert.NotEqual(draft1.VisitId, photo2.VisitId);
        Assert.Equal(TestHost.Day2, photo2.VisitDate);
        Assert.Equal(day1Snapshot, await nino.Http.GetStringAsync($"/api/v1/projects/{site.Id}/reports/{draft1.VisitId}"));

        // 8. The comparison with day 1 as Alice sees it in review.
        var review2 = await alice.WaitForAnalysisAsync(site.Id, photo2.VisitId);
        var cmp = review2.Report.Comparison;
        Assert.Equal("Compared", cmp.Kind);
        Assert.Equal(TestHost.Day1, cmp.BaseVisitDate);
        Assert.Equal((37.5m, 62.5m, 25.0m), (cmp.PreviousPercent, cmp.CurrentPercent, cmp.ChangePoints));
        Assert.Equal(["Electrical", "Plumbing", "Windows"], cmp.StagesDoneSince);
        Assert.Equal(["Flooring", "Painting", "Fixtures"], cmp.StagesRemaining);
        AssertChanges(cmp, ("Wall crack", ComparisonChange.Worse), ("Debris pile", ComparisonChange.Gone), ("Exposed cable", ComparisonChange.New));
        var crackItem = cmp.Findings.Single(i => i.Change == ComparisonChange.Worse);
        Assert.NotEqual(crackItem.Previous!.PhotoId, crackItem.Current!.PhotoId); // both days' photos side by side

        // 9. Alice approves all and submits.
        await alice.ApproveEverythingAsync(site.Id, photo2.VisitId);
        await alice.PostAsync<ReportDocument>($"/api/v1/projects/{site.Id}/visits/{photo2.VisitId}/submit", null);

        // 10. Nino: same comparison as in step 8; flat page 37.5 → 62.5; day 1 unchanged; audit in order.
        var ninoReport2 = await nino.GetAsync<ReportDocument>($"/api/v1/projects/{site.Id}/reports/{photo2.VisitId}");
        Assert.Equal(Essentials(cmp), Essentials(ninoReport2.Comparison));

        var history = await nino.GetAsync<FlatHistory>($"/api/v1/projects/{site.Id}/flats/{flat2B.Id}/history");
        Assert.Equal([(TestHost.Day1, 37.5m), (TestHost.Day2, 62.5m)], history.Visits.Select(v => (v.VisitDate, v.Progress)));
        Assert.Equal(25.0m, history.Visits[1].ChangePoints);
        Assert.Equal(["Electrical", "Plumbing", "Windows"], history.Visits[1].StagesDoneSince);
        Assert.Equal(1, history.Visits[1].FindingChanges["Worse"]);

        var day1Again = await nino.Http.GetStringAsync($"/api/v1/projects/{site.Id}/reports/{draft1.VisitId}");
        Assert.Equal(day1Snapshot, day1Again);
        Assert.Equal(day1Hash, (await nino.GetAsync<ReportList>($"/api/v1/projects/{site.Id}/reports")).Reports.Single(r => r.VisitId == draft1.VisitId).SnapshotSha256);

        audit = await nino.GetAsync<List<AuditDto>>($"/api/v1/projects/{site.Id}/audit");
        var expectedOrder = new[]
        {
            ("project.created", "Nino", "Supervisor"), ("floor.created", "Nino", "Supervisor"), ("flat.created", "Nino", "Supervisor"),
            ("member.assigned", "Nino", "Supervisor"),
            ("visit.created", "Alice", "Employee"), ("photo.uploaded", "Alice", "Employee"),
            ("ai.photo_analyzed", "AI", "AI"), ("ai.progress_estimated", "AI", "AI"),
            ("finding.approved", "Alice", "Employee"), ("report.submitted", "Alice", "Employee"),
            ("visit.created", "Alice", "Employee"), ("photo.uploaded", "Alice", "Employee"),
            ("ai.photo_analyzed", "AI", "AI"), ("ai.progress_estimated", "AI", "AI"), ("ai.comparison_made", "AI", "AI"),
            ("finding.approved", "Alice", "Employee"), ("report.submitted", "Alice", "Employee"),
        };
        var i = 0;
        foreach (var a in audit)
            if (i < expectedOrder.Length && a.Action == expectedOrder[i].Item1)
            {
                Assert.Equal((expectedOrder[i].Item2, expectedOrder[i].Item3), (a.UserName, a.Role));
                Assert.Equal(a.Role == "AI", a.IsAi);
                i++;
            }
        Assert.True(i == expectedOrder.Length, $"Audit order broken at step {i}: {string.Join(", ", audit.Select(a => a.Action))}");
        Assert.True(audit.Zip(audit.Skip(1)).All(p => p.First.At <= p.Second.At), "Audit times are not in order.");
        Assert.All(audit, a => Assert.Equal(TimeSpan.Zero, a.At.Offset));
        Assert.Equal(4, audit.Count(a => a.Action == "finding.approved"));
    }

    internal static void AssertInside(Inspection.Api.Ai.EllipseDto e)
    {
        Assert.InRange(e.Cx - e.Rx, 0, 1);
        Assert.InRange(e.Cx + e.Rx, 0, 1);
        Assert.InRange(e.Cy - e.Ry, 0, 1);
        Assert.InRange(e.Cy + e.Ry, 0, 1);
        Assert.True(e.Rx > 0 && e.Ry > 0);
    }

    internal static void AssertStages(ReportDocument doc, params (string Name, StageStatus Status)[] expected) =>
        Assert.Equal(expected, doc.Progress.Stages.Select(s => (s.Name, s.Status)));

    internal static void AssertChanges(ReportComparison cmp, params (string Title, ComparisonChange Change)[] expected) =>
        Assert.Equal(
            expected.OrderBy(x => x.Title),
            cmp.Findings.Select(i => ((i.Current ?? i.Previous)!.Title, i.Change)).OrderBy(x => x.Title));

    private static string Essentials(ReportComparison c) => JsonSerializer.Serialize(new
    {
        c.Kind, c.BaseVisitId, c.PreviousPercent, c.CurrentPercent, c.ChangePoints, c.StagesDoneSince, c.StagesRemaining,
        items = c.Findings.Select(i => new { i.Change, prev = i.Previous?.FindingId, prevPhoto = i.Previous?.PhotoId, cur = i.Current?.FindingId, curPhoto = i.Current?.PhotoId, i.Note }),
    }, Api.JsonOptions);
}
