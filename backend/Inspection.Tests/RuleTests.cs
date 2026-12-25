using System.Net;
using System.Net.Http.Json;
using Inspection.Api;
using Inspection.Api.Data;
using Inspection.Api.Endpoints;
using Inspection.Api.Reports;
using SkiaSharp;

namespace Inspection.Tests;

[Collection(ApiCollection.Name)]
public sealed class RuleTests(TestHost host)
{
    private async Task<(Api Nino, Api Alice, ProjectDetail Site)> NewSiteAsync(string name)
    {
        host.SetLocalTime(TestHost.Day1, 10);
        var nino = await host.SignInAsync("Nino");
        var site = await nino.CreateSiteAsync(name, ("Floor 1", ["1A", "1B"]), ("Floor 2", ["2A", "2B"]));
        await nino.AssignAsync(site.Id, "Alice");
        return (nino, await host.SignInAsync("Alice"), site);
    }

    private static Guid Flat(ProjectDetail site, string name) => site.Floors.SelectMany(f => f.Flats).Single(f => f.Name == name).Id;

    private static async Task<ReportDocument> SubmitAllAsync(Api alice, Guid projectId, Guid visitId)
    {
        await alice.ApproveEverythingAsync(projectId, visitId);
        return await alice.PostAsync<ReportDocument>($"/api/v1/projects/{projectId}/visits/{visitId}/submit", null);
    }

    [Fact]
    public async Task Future_exif_is_trusted_only_for_an_exact_demo_fixture()
    {
        var (_, alice, site) = await NewSiteAsync("Scenario clock");
        const string file = "sched-2027-bedroom.jpg";
        var fixture = await alice.UploadAsync(site.Id, Flat(site, "1A"), file);
        Assert.Equal((new DateOnly(2027, 5, 1), CaptureTimeSource.Exif), (fixture.VisitDate, fixture.CaptureTimeSource));

        // Add a JPEG comment after SOI. Same filename, pixels and EXIF, different file hash.
        var bytes = TestHost.Fixture(file);
        byte[] changed = [.. bytes[..2], 0xff, 0xfe, 0, 3, 65, .. bytes[2..]];
        var response = await alice.UploadRawAsync(site.Id, Flat(site, "1B"), changed, fileName: file);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var other = (await response.Content.ReadFromJsonAsync<PhotoDto>(Api.JsonOptions))!;
        Assert.Equal((TestHost.Day1, CaptureTimeSource.Upload), (other.VisitDate, other.CaptureTimeSource));
    }

    [Fact]
    public async Task Stage_names_match_analysis_and_report_dates_are_ordered()
    {
        var (nino, _, site) = await NewSiteAsync("Stage validation");
        var url = $"/api/v1/projects/{site.Id}";
        Assert.Equal(HttpStatusCode.Conflict, (await nino.PostRawAsync($"{url}/stages", new { name = "windows" })).StatusCode);
        var other = site.Stages.First(s => s.Name != "Windows");
        Assert.Equal(HttpStatusCode.Conflict, (await nino.Http.PatchAsJsonAsync($"{url}/stages/{other.Id}", new { name = "WINDOWS" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await nino.Http.GetAsync($"{url}/reports?from=2027-01-01&to=2026-01-01")).StatusCode);
    }

    // ---------------- INT-02 ----------------

    [Fact]
    public async Task INT02_approve_one_by_one_and_approve_all()
    {
        var (_, alice, site) = await NewSiteAsync("INT-02 site");
        var photo = await alice.UploadAsync(site.Id, Flat(site, "1A"), "corridor.jpg");
        var review = await alice.WaitForAnalysisAsync(site.Id, photo.VisitId);
        Assert.Equal(3, review.Report.Findings.Count);
        Assert.Single(review.Report.Findings, f => f.Uncertain);
        Assert.False(review.Review.CanSubmit);

        // Submit is refused while any finding is waiting.
        var submit = await alice.PostRawAsync($"/api/v1/projects/{site.Id}/visits/{photo.VisitId}/submit");
        Assert.Equal(HttpStatusCode.Conflict, submit.StatusCode);
        Assert.Contains("waiting for approval", await submit.Content.ReadAsStringAsync());

        var tubing = review.Report.Findings.Single(f => f.Title == "Loose tubing");
        await alice.PostAsync<FindingDto>($"/api/v1/projects/{site.Id}/findings/{tubing.Id}/reject", new { comment = "It's a hose for the cleaners, not an issue." });
        Assert.Equal(HttpStatusCode.Conflict, (await alice.PostRawAsync($"/api/v1/projects/{site.Id}/visits/{photo.VisitId}/submit")).StatusCode);

        var approveAll = $"/api/v1/projects/{site.Id}/visits/{photo.VisitId}/approve-all";
        var preview = await alice.GetAsync<ApproveAllPreview>($"{approveAll}?group=Issue");
        Assert.Equal((FindingGroup.Issue, 1, 1), (preview.Group, preview.ToApprove, preview.AlreadyRejected));
        // A confirmation that no longer matches is refused.
        Assert.Equal(HttpStatusCode.Conflict, (await alice.PostRawAsync(approveAll, new { group = "Issue", expectedCount = 3 })).StatusCode);
        Assert.Equal(1, (await alice.PostAsync<ApproveAllResult>(approveAll, new { group = "Issue", expectedCount = 1 })).Approved);

        // The rejected one stays rejected; the uncertain one still waits for its own answer.
        review = await alice.ReviewAsync(site.Id, photo.VisitId);
        Assert.Equal([("Debris", FindingDecision.Pending, false), ("Hanging cables", FindingDecision.Approved, true), ("Loose tubing", FindingDecision.Rejected, false)],
            review.Report.Findings.Select(f => (f.Title, f.Decision, f.DecidedInBulk)).Order());
        await alice.PostAsync<FindingDto>($"/api/v1/projects/{site.Id}/findings/{review.Report.Findings.Single(f => f.Uncertain).Id}/approve", null);
        review = await alice.ReviewAsync(site.Id, photo.VisitId);
        Assert.True(review.Review.CanSubmit);
        var audit = await alice.GetAsync<List<AuditDto>>($"/api/v1/projects/{site.Id}/audit");
        Assert.Single(audit, a => a.Action == "finding.approved" && a.After!.Contains("\"bulk\":true"));
        Assert.Single(audit, a => a.Action == "finding.rejected" && a.EntityId == tubing.Id);

        // No way to change a finding's text or circle, or to add one: 405/404 and nothing changes.
        var crack = review.Report.Findings[0];
        var url = $"/api/v1/projects/{site.Id}/findings/{crack.Id}";
        var edit = new { title = "Edited", description = "Edited", ellipse = new { cx = 0.5, cy = 0.5, rx = 0.4, ry = 0.4 } };
        Assert.Equal(HttpStatusCode.MethodNotAllowed, (await alice.Http.PutAsJsonAsync(url, edit)).StatusCode);
        Assert.Equal(HttpStatusCode.MethodNotAllowed, (await alice.Http.PatchAsJsonAsync(url, edit)).StatusCode);
        Assert.Equal(HttpStatusCode.MethodNotAllowed, (await alice.Http.DeleteAsync(url)).StatusCode);
        Assert.Contains((await alice.Http.PutAsJsonAsync(url + "/ellipse", edit.ellipse)).StatusCode, new[] { HttpStatusCode.NotFound, HttpStatusCode.MethodNotAllowed });
        Assert.Contains((await alice.Http.PostAsJsonAsync($"/api/v1/projects/{site.Id}/visits/{photo.VisitId}/findings", edit)).StatusCode, new[] { HttpStatusCode.NotFound, HttpStatusCode.MethodNotAllowed });
        Assert.Contains((await alice.Http.PostAsJsonAsync($"/api/v1/projects/{site.Id}/findings", edit)).StatusCode, new[] { HttpStatusCode.NotFound, HttpStatusCode.MethodNotAllowed });
        var after = await alice.ReviewAsync(site.Id, photo.VisitId);
        Assert.Equal(review.Report.Findings, after.Report.Findings);
    }

    // ---------------- INT-03 ----------------

    [Fact]
    public async Task INT03_read_only_progress_and_locked_reports()
    {
        var (nino, alice, site) = await NewSiteAsync("INT-03 site");
        var flat = Flat(site, "2B");
        var photo = await alice.UploadAsync(site.Id, flat, "day1-flat2b.jpg");
        var review = await alice.WaitForAnalysisAsync(site.Id, photo.VisitId);
        Assert.Equal(37.5m, review.Report.Progress.Percent);
        Assert.All(review.Report.Progress.Stages, s => Assert.Equal(s.AiStatus, s.Status));

        var structure = review.Report.Progress.Stages.First();
        var body = new { status = "Done" };
        foreach (var res in new[]
                 {
                     await alice.Http.PutAsJsonAsync($"/api/v1/projects/{site.Id}/visits/{photo.VisitId}/stages/{structure.StageId}", body),
                     await alice.Http.PatchAsJsonAsync($"/api/v1/projects/{site.Id}/visits/{photo.VisitId}/progress", new { percent = 90 }),
                     await alice.Http.PostAsJsonAsync($"/api/v1/projects/{site.Id}/visits/{photo.VisitId}/stages", body),
                 })
            Assert.Contains(res.StatusCode, new[] { HttpStatusCode.NotFound, HttpStatusCode.MethodNotAllowed });
        Assert.Equal(37.5m, (await alice.ReviewAsync(site.Id, photo.VisitId)).Report.Progress.Percent);

        var submitted = await SubmitAllAsync(alice, site.Id, photo.VisitId);
        var ninoReport = await nino.GetAsync<ReportDocument>($"/api/v1/projects/{site.Id}/reports/{photo.VisitId}");
        Assert.Equal(37.5m, ninoReport.Progress.Percent);
        Assert.Equal(review.Report.Progress.Stages.Select(s => (s.Name, s.Status, s.Reason)), ninoReport.Progress.Stages.Select(s => (s.Name, s.Status, s.Reason)));
        var snapshot = await nino.Http.GetStringAsync($"/api/v1/projects/{site.Id}/reports/{photo.VisitId}");

        // After submission every change is 409 for Alice and for Nino, and nothing changes.
        var finding = submitted.Findings[0];
        foreach (var who in new[] { alice, nino })
        {
            Assert.Equal(HttpStatusCode.Conflict, (await who.PostRawAsync($"/api/v1/projects/{site.Id}/findings/{finding.Id}/reject", new { comment = "x" })).StatusCode);
            Assert.Equal(HttpStatusCode.Conflict, (await who.PostRawAsync($"/api/v1/projects/{site.Id}/findings/{finding.Id}/approve")).StatusCode);
            Assert.Equal(HttpStatusCode.Conflict, (await who.PostRawAsync($"/api/v1/projects/{site.Id}/visits/{photo.VisitId}/approve-all", new { })).StatusCode);
            Assert.Equal(HttpStatusCode.Conflict, (await who.PostRawAsync($"/api/v1/projects/{site.Id}/visits/{photo.VisitId}/submit")).StatusCode);
            Assert.Equal(HttpStatusCode.Conflict, (await who.PostRawAsync($"/api/v1/projects/{site.Id}/photos/{photo.Id}/retry")).StatusCode);
        }
        // A photo taken after submission goes into a new visit; the submitted report does not change.
        var late = await alice.UploadAsync(site.Id, flat, "broken.jpg");
        Assert.NotEqual(photo.VisitId, late.VisitId);
        Assert.Equal(snapshot, await nino.Http.GetStringAsync($"/api/v1/projects/{site.Id}/reports/{photo.VisitId}"));
        Assert.Single((await nino.GetAsync<FlatHistory>($"/api/v1/projects/{site.Id}/flats/{flat}/history")).Visits);
    }

    // ---------------- INT-04 ----------------

    [Fact]
    public async Task INT04_roles_and_access()
    {
        var (nino, alice, site) = await NewSiteAsync("INT-04 site");
        var giorgi = await host.SignInAsync("Giorgi");
        var floor1 = site.Floors[0];
        var before = await nino.GetAsync<ProjectDetail>($"/api/v1/projects/{site.Id}");
        var users = await nino.GetAsync<List<UserDto>>("/api/v1/users");
        var giorgiId = users.Single(u => u.DisplayName == "Giorgi").Id;

        // Alice cannot create projects, floors, flats or stages, or assign members.
        Assert.Equal(HttpStatusCode.Forbidden, (await alice.PostRawAsync("/api/v1/projects", new { name = "Alice's project" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await alice.PostRawAsync($"/api/v1/projects/{site.Id}/floors", new { name = "Floor 9" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await alice.PostRawAsync($"/api/v1/projects/{site.Id}/floors/{floor1.Id}/flats", new { name = "1Z" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await alice.PostRawAsync($"/api/v1/projects/{site.Id}/stages", new { name = "Roofing" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await alice.Http.PatchAsJsonAsync($"/api/v1/projects/{site.Id}/stages/{site.Stages[0].Id}", new { name = "Frame" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await alice.PostRawAsync($"/api/v1/projects/{site.Id}/members", new { userId = giorgiId })).StatusCode);
        Assert.DoesNotContain(await alice.GetAsync<List<ProjectSummary>>("/api/v1/projects"), p => p.Name == "Alice's project");
        var unchanged = await nino.GetAsync<ProjectDetail>($"/api/v1/projects/{site.Id}");
        Assert.Equal(System.Text.Json.JsonSerializer.Serialize(before), System.Text.Json.JsonSerializer.Serialize(unchanged));

        // Nino cannot upload, approve, reject or submit.
        var flat = Flat(site, "1B");
        Assert.Equal(HttpStatusCode.Forbidden, (await nino.UploadRawAsync(site.Id, flat, TestHost.Fixture("day1-flat2b.jpg"))).StatusCode);
        var photo = await alice.UploadAsync(site.Id, flat, "day1-flat2b.jpg");
        var review = await alice.WaitForAnalysisAsync(site.Id, photo.VisitId);
        var f = review.Report.Findings[0];
        Assert.Equal(HttpStatusCode.Forbidden, (await nino.PostRawAsync($"/api/v1/projects/{site.Id}/findings/{f.Id}/approve")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await nino.PostRawAsync($"/api/v1/projects/{site.Id}/findings/{f.Id}/reject", new { comment = "no" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await nino.PostRawAsync($"/api/v1/projects/{site.Id}/visits/{photo.VisitId}/approve-all", new { })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await nino.PostRawAsync($"/api/v1/projects/{site.Id}/visits/{photo.VisitId}/submit")).StatusCode);
        var stillPending = await alice.ReviewAsync(site.Id, photo.VisitId);
        Assert.All(stillPending.Report.Findings, x => Assert.Equal(FindingDecision.Pending, x.Decision));
        Assert.Single(stillPending.Report.Photos);

        // Nino does not see Alice's drafts.
        Assert.Empty((await nino.GetAsync<ReportList>($"/api/v1/projects/{site.Id}/reports")).Reports);
        Assert.Equal(HttpStatusCode.Forbidden, (await nino.Http.GetAsync($"/api/v1/projects/{site.Id}/visits/drafts")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await nino.Http.GetAsync($"/api/v1/projects/{site.Id}/visits/{photo.VisitId}/review")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await nino.Http.GetAsync($"/api/v1/projects/{site.Id}/photos/{photo.Id}/original")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await nino.Http.GetAsync($"/api/v1/projects/{site.Id}/photos/{photo.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await nino.Http.GetAsync($"/api/v1/projects/{site.Id}/findings/{f.Id}")).StatusCode);

        // Requests that are not valid are refused, not stored and not a server error.
        Assert.Equal(HttpStatusCode.BadRequest, (await nino.PostRawAsync($"/api/v1/projects/{site.Id}/members", new { userId = Guid.NewGuid(), role = 7 })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await nino.Http.PutAsJsonAsync($"/api/v1/projects/{site.Id}/stages/order", new { })).StatusCode);

        // Giorgi (not assigned) gets nothing.
        await SubmitAllAsync(alice, site.Id, photo.VisitId);
        Assert.DoesNotContain(await giorgi.GetAsync<List<ProjectSummary>>("/api/v1/projects"), p => p.Id == site.Id);
        foreach (var url in new[]
                 {
                     $"/api/v1/projects/{site.Id}", $"/api/v1/projects/{site.Id}/reports", $"/api/v1/projects/{site.Id}/reports/{photo.VisitId}",
                     $"/api/v1/projects/{site.Id}/photos/{photo.Id}/original", $"/api/v1/projects/{site.Id}/photos/{photo.Id}/preview",
                     $"/api/v1/projects/{site.Id}/audit",
                 })
        {
            var res = await giorgi.Http.GetAsync(url);
            Assert.Contains(res.StatusCode, new[] { HttpStatusCode.NotFound, HttpStatusCode.Forbidden });
            Assert.DoesNotContain("image/jpeg", res.Content.Headers.ContentType?.MediaType ?? "");
        }

        // A photo id from another project can be neither attached nor downloaded.
        var (_, alice2, other) = await NewSiteAsync("INT-04 other site");
        var otherPhoto = await alice2.UploadAsync(other.Id, Flat(other, "2A"), "broken.jpg");
        await alice2.WaitForAnalysisAsync(other.Id, otherPhoto.VisitId);
        Assert.Equal(HttpStatusCode.NotFound, (await alice2.Http.GetAsync($"/api/v1/projects/{site.Id}/photos/{otherPhoto.Id}/original")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await alice2.Http.GetAsync($"/api/v1/projects/{site.Id}/photos/{otherPhoto.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await alice2.PostRawAsync($"/api/v1/projects/{site.Id}/photos/{otherPhoto.Id}/retry")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await alice2.PostRawAsync($"/api/v1/projects/{site.Id}/photos/{otherPhoto.Id}/dismiss")).StatusCode);
        // ...and a flat of the other project cannot receive this project's upload.
        Assert.Equal(HttpStatusCode.NotFound, (await alice2.UploadRawAsync(site.Id, Flat(other, "2A"), TestHost.Fixture("corridor.jpg"))).StatusCode);
    }

    // ---------------- INT-05 ----------------

    [Fact]
    public async Task INT05_photo_storage_and_upload_rules()
    {
        var (_, alice, site) = await NewSiteAsync("INT-05 site");
        var flat = Flat(site, "2B");
        var fixture = TestHost.Fixture("day1-flat2b.jpg");

        var first = await alice.UploadAsync(site.Id, flat, "day1-flat2b.jpg");
        var second = await alice.UploadAsync(site.Id, flat, "day1-flat2b.jpg", expected: HttpStatusCode.OK);
        Assert.Equal(first.Id, second.Id);
        Assert.True(second.Duplicate);
        await alice.WaitForAnalysisAsync(site.Id, first.VisitId);
        var draft = Assert.Single(await alice.GetAsync<List<DraftVisitDto>>($"/api/v1/projects/{site.Id}/visits/drafts"));
        Assert.Equal(1, draft.PhotoCount);
        Assert.Single(await alice.GetAsync<List<AiJobDto>>($"/api/v1/projects/{site.Id}/photos/{first.Id}/jobs"));

        // Wrong types and sizes, with clear messages.
        var pdf = await alice.UploadRawAsync(site.Id, flat, TestHost.Fixture("notes.pdf"), contentType: "application/pdf");
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, pdf.StatusCode);
        Assert.Contains("PDF", await pdf.Content.ReadAsStringAsync());
        var png = await alice.UploadRawAsync(site.Id, flat, TestHost.Fixture("sample.png"), contentType: "image/png");
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, png.StatusCode);
        Assert.Contains("PNG", await png.Content.ReadAsStringAsync());
        var big = new byte[30 * 1024 * 1024];
        fixture.CopyTo(big, 0);
        var tooBig = await alice.UploadRawAsync(site.Id, flat, big);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, tooBig.StatusCode);
        Assert.Contains("25 MB", await tooBig.Content.ReadAsStringAsync());

        // Checksum mismatch: refused and nothing stored (no visit for Flat 1A).
        var mismatch = await alice.UploadRawAsync(site.Id, Flat(site, "1A"), TestHost.Fixture("corridor.jpg"), sha256: Hashing.Sha256Hex(fixture));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, mismatch.StatusCode);
        Assert.Contains("SHA-256", await mismatch.Content.ReadAsStringAsync());
        Assert.Single(await alice.GetAsync<List<DraftVisitDto>>($"/api/v1/projects/{site.Id}/visits/drafts"));

        // Original is byte-identical; preview is a JPEG no wider than 1600 px.
        var original = await alice.Http.GetByteArrayAsync($"/api/v1/projects/{site.Id}/photos/{first.Id}/original");
        Assert.Equal(Hashing.Sha256Hex(fixture), Hashing.Sha256Hex(original));
        var preview = await alice.Http.GetByteArrayAsync($"/api/v1/projects/{site.Id}/photos/{first.Id}/preview");
        Assert.Equal(new byte[] { 0xFF, 0xD8, 0xFF }, preview[..3]);
        using (var codec = SKCodec.Create(new SKMemoryStream(preview)))
        {
            Assert.Equal(SKEncodedImageFormat.Jpeg, codec.EncodedFormat);
            Assert.InRange(codec.Info.Width, 1, 1600);
            Assert.Equal(first.PreviewWidth, codec.Info.Width);
        }
        Assert.Equal((4000, 3000), (first.Width, first.Height));

        // Metadata stored with the photo.
        var stored = await alice.GetAsync<PhotoDto>($"/api/v1/projects/{site.Id}/photos/{first.Id}");
        Assert.Equal(("HERO12 Black", "C3501325471234", "100GOPRO/GOPR0042.JPG", CaptureTimeSource.Exif),
            (stored.CameraModel, stored.CameraSerial, stored.GoProFileName, stored.CaptureTimeSource));
        Assert.Equal(new DateTimeOffset(2026, 12, 14, 10, 0, 0, TimeSpan.FromHours(4)), stored.CapturedAt);

        // A photo uploaded after the visit is submitted starts the next visit of that day; the submitted one keeps its photos.
        var report = await SubmitAllAsync(alice, site.Id, first.VisitId);
        var late = await alice.UploadAsync(site.Id, flat, "broken.jpg");
        Assert.NotEqual(first.VisitId, late.VisitId);
        Assert.Equal(report.Photos.Select(p => p.Id),
            (await alice.GetAsync<ReportDocument>($"/api/v1/projects/{site.Id}/reports/{first.VisitId}")).Photos.Select(p => p.Id));
    }

    // ---------------- INT-06 ----------------

    [Fact]
    public async Task INT06_comparison_rules()
    {
        var (_, alice, site) = await NewSiteAsync("INT-06 site");
        var flat2B = Flat(site, "2B");
        var day1 = await alice.UploadAsync(site.Id, flat2B, "day1-flat2b.jpg");
        await alice.WaitForAnalysisAsync(site.Id, day1.VisitId);
        await SubmitAllAsync(alice, site.Id, day1.VisitId);

        host.SetLocalTime(TestHost.Day2, 10);
        alice = await host.SignInAsync("Alice");
        var day2 = await alice.UploadAsync(site.Id, flat2B, "day2-flat2b.jpg");
        await alice.WaitForAnalysisAsync(site.Id, day2.VisitId);
        await SubmitAllAsync(alice, site.Id, day2.VisitId);

        // Flat 2A gets the day 2 photo: never compared with Flat 2B.
        var flat2A = await alice.UploadAsync(site.Id, Flat(site, "2A"), "day2-flat2b.jpg");
        var r2A = await alice.WaitForAnalysisAsync(site.Id, flat2A.VisitId);
        Assert.Equal("FirstInspection", r2A.Report.Comparison.Kind);
        Assert.Equal("First inspection of this flat", r2A.Report.Comparison.Message);

        // Day 3: only the windows are visible; the rest is carried from day 2.
        host.SetLocalTime(TestHost.Day3, 10);
        alice = await host.SignInAsync("Alice");
        var day3 = await alice.UploadAsync(site.Id, flat2B, "day3-windows-only.jpg");
        var r3 = await alice.WaitForAnalysisAsync(site.Id, day3.VisitId);
        foreach (var s in r3.Report.Progress.Stages)
        {
            if (s.Name == "Windows") { Assert.Equal((StageStatus.Done, StageStatus.Done, (string?)null), (s.AiStatus, s.Status, s.Label)); continue; }
            Assert.Equal(StageStatus.NotVisible, s.AiStatus);
            Assert.Equal("Carried from 2026-12-15", s.Label);
            Assert.Equal(TestHost.Day2, s.CarriedFromDate);
        }
        Assert.Equal(62.5m, r3.Report.Progress.Percent);
        Assert.Equal(TestHost.Day2, r3.Report.Comparison.BaseVisitDate);
        Assert.Equal(0.0m, r3.Report.Comparison.ChangePoints);
        Assert.Empty(r3.Report.Comparison.NotSubmittedNotices);
    }

    [Fact]
    public async Task INT06_draft_visit_is_never_the_comparison_base()
    {
        var (_, alice, site) = await NewSiteAsync("INT-06 draft site");
        var flat2B = Flat(site, "2B");
        var day1 = await alice.UploadAsync(site.Id, flat2B, "day1-flat2b.jpg");
        await alice.WaitForAnalysisAsync(site.Id, day1.VisitId);
        await SubmitAllAsync(alice, site.Id, day1.VisitId);

        host.SetLocalTime(TestHost.Day2, 10);
        alice = await host.SignInAsync("Alice");
        var day2 = await alice.UploadAsync(site.Id, flat2B, "day2-flat2b.jpg");
        await alice.WaitForAnalysisAsync(site.Id, day2.VisitId); // stays a draft

        host.SetLocalTime(TestHost.Day3, 10);
        alice = await host.SignInAsync("Alice");
        var day3 = await alice.UploadAsync(site.Id, flat2B, "day3-windows-only.jpg");
        var r3 = await alice.WaitForAnalysisAsync(site.Id, day3.VisitId);
        Assert.Equal(TestHost.Day1, r3.Report.Comparison.BaseVisitDate);
        Assert.Equal(["Visit of 2026-12-15 not submitted yet"], r3.Report.Comparison.NotSubmittedNotices);
        Assert.All(r3.Report.Progress.Stages.Where(s => s.Name != "Windows"), s => Assert.Equal("Carried from 2026-12-14", s.Label));
        Int01TwoDayInspectionTests.AssertStages(r3.Report, ("Structure", StageStatus.Done), ("Walls and plaster", StageStatus.Done),
            ("Electrical", StageStatus.InProgress), ("Plumbing", StageStatus.InProgress), ("Windows", StageStatus.Done),
            ("Flooring", StageStatus.NotStarted), ("Painting", StageStatus.NotStarted), ("Fixtures", StageStatus.NotStarted));
        Assert.Equal(50.0m, r3.Report.Progress.Percent);
        // Day 1's findings are not in the day 3 photo, so the comparison says Gone for both.
        Assert.All(r3.Report.Comparison.Findings, i => Assert.Equal(ComparisonChange.Gone, i.Change));
    }

    // ---------------- INT-07 ----------------

    [Fact]
    public async Task INT07_ai_failure_and_retry()
    {
        var (_, alice, site) = await NewSiteAsync("INT-07 site");
        var photo = await alice.UploadAsync(site.Id, Flat(site, "1A"), "broken.jpg");
        var review = await alice.WaitForAnalysisAsync(site.Id, photo.VisitId);
        var failed = Assert.Single(review.Report.Photos);
        Assert.Equal(PhotoStatus.Failed, failed.Status);
        Assert.Contains("validation", failed.StatusReason);
        Assert.Empty(review.Report.Findings);
        Assert.False(review.Review.CanSubmit);

        await alice.PostAsync<PhotoDto>($"/api/v1/projects/{site.Id}/photos/{photo.Id}/retry", null);
        review = await alice.WaitForAnalysisAsync(site.Id, photo.VisitId);
        Assert.Equal(PhotoStatus.Done, review.Report.Photos.Single().Status);
        var finding = Assert.Single(review.Report.Findings);
        Assert.Equal("Damaged door frame", finding.Title);

        var jobs = await alice.GetAsync<List<AiJobDto>>($"/api/v1/projects/{site.Id}/photos/{photo.Id}/jobs");
        Assert.Equal([(1, AiJobStatus.Failed), (2, AiJobStatus.Succeeded)], jobs.Select(j => (j.Attempt, j.Status)));
        Assert.All(jobs, j => Assert.Equal("demo", j.Provider));

        // A retry of a successful photo is refused, so a third run cannot add another set.
        Assert.Equal(HttpStatusCode.Conflict, (await alice.PostRawAsync($"/api/v1/projects/{site.Id}/photos/{photo.Id}/retry")).StatusCode);
        Assert.Single((await alice.ReviewAsync(site.Id, photo.VisitId)).Report.Findings);
    }

    [Fact]
    public async Task Uploading_a_failed_photo_again_retries_it_but_a_dismissed_one_stays_dismissed()
    {
        var (_, alice, site) = await NewSiteAsync("Upload again site");
        var photo = await alice.UploadAsync(site.Id, Flat(site, "1A"), "broken.jpg");
        Assert.Equal(PhotoStatus.Failed, (await alice.WaitForAnalysisAsync(site.Id, photo.VisitId)).Report.Photos.Single().Status);

        // Failed: the same file again means "try it again".
        var again = await alice.UploadAsync(site.Id, Flat(site, "1A"), "broken.jpg", expected: HttpStatusCode.OK);
        Assert.Equal((photo.Id, true), (again.Id, again.Duplicate));
        Assert.Equal(PhotoStatus.Done, (await alice.WaitForAnalysisAsync(site.Id, photo.VisitId)).Report.Photos.Single().Status);

        // Dismissed by a person: uploading the folder again must not bring it back, nor pay for another analysis.
        var (_, bob, other) = await NewSiteAsync("Upload again after dismiss");
        var second = await bob.UploadAsync(other.Id, Flat(other, "1A"), "broken.jpg");
        await bob.WaitForAnalysisAsync(other.Id, second.VisitId);
        await bob.PostAsync<PhotoDto>($"/api/v1/projects/{other.Id}/photos/{second.Id}/dismiss", null);
        await bob.UploadAsync(other.Id, Flat(other, "1A"), "broken.jpg", expected: HttpStatusCode.OK);
        var after = await bob.WaitForAnalysisAsync(other.Id, second.VisitId);
        Assert.Equal(PhotoStatus.Dismissed, after.Report.Photos.Single().Status);
        Assert.Single(await bob.GetAsync<List<AiJobDto>>($"/api/v1/projects/{other.Id}/photos/{second.Id}/jobs"));
    }

    // ---------------- Same-day progress ----------------

    [Fact]
    public async Task Photos_after_a_submitted_report_start_the_next_visit_of_the_day_and_compare_with_it()
    {
        var (nino, alice, site) = await NewSiteAsync("Same-day site");
        var flat = Flat(site, "2B");

        // Morning visit: submitted.
        var first = await alice.UploadAsync(site.Id, flat, "day1-flat2b.jpg");
        await alice.WaitForAnalysisAsync(site.Id, first.VisitId);
        var report1 = await SubmitAllAsync(alice, site.Id, first.VisitId);
        Assert.Equal(1, report1.VisitNumber);

        // The same photo uploaded again stays in the submitted visit; it does not open a new one.
        var again = await alice.UploadAsync(site.Id, flat, "day1-flat2b.jpg", expected: HttpStatusCode.OK);
        Assert.Equal((first.VisitId, first.Id, true), (again.VisitId, again.Id, again.Duplicate));
        Assert.Empty(await alice.GetAsync<List<DraftVisitDto>>($"/api/v1/projects/{site.Id}/visits/drafts"));

        // A new photo taken later the same day starts visit 2 of that day.
        var later = await alice.UploadAsync(site.Id, flat, "corridor.jpg");
        Assert.NotEqual(first.VisitId, later.VisitId);
        Assert.Equal(TestHost.Day1, later.VisitDate);
        var draft = Assert.Single(await alice.GetAsync<List<DraftVisitDto>>($"/api/v1/projects/{site.Id}/visits/drafts"));
        Assert.Equal((later.VisitId, 2), (draft.VisitId, draft.VisitNumber));

        // It is compared with the morning visit, not reported as a first inspection.
        var review = await alice.WaitForAnalysisAsync(site.Id, later.VisitId);
        Assert.NotEqual("FirstInspection", review.Report.Comparison.Kind);
        Assert.Equal((first.VisitId, TestHost.Day1, 1), (review.Report.Comparison.BaseVisitId, review.Report.Comparison.BaseVisitDate, review.Report.Comparison.BaseVisitNumber));

        var report2 = await SubmitAllAsync(alice, site.Id, later.VisitId);
        Assert.Equal(2, report2.VisitNumber);
        var list = await nino.GetAsync<ReportList>($"/api/v1/projects/{site.Id}/reports");
        Assert.Equal([2, 1], list.Reports.Select(r => r.VisitNumber));
        var history = await nino.GetAsync<FlatHistory>($"/api/v1/projects/{site.Id}/flats/{flat}/history");
        Assert.Equal([(1, (int?)null), (2, 1)], history.Visits.Select(v => (v.VisitNumber, v.ComparedWithNumber)));
    }
}
