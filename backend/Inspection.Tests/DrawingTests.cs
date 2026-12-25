using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Inspection.Api.Data;
using Inspection.Api.DrawingImport;
using Inspection.Api.Endpoints;
using Inspection.Api.Reports;
using Inspection.Fixtures;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Inspection.Tests;

/// <summary>Drawings: upload, review, publish, revisions, and choosing flats and rooms from the published plan.</summary>
[Collection(ApiCollection.Name)]
public sealed class DrawingTests(TestHost host)
{
    private async Task<(Api Nino, Api Alice, Guid Project)> SiteAsync(string name)
    {
        host.SetLocalTime(TestHost.Day1, 9);
        var nino = await host.SignInAsync("Nino");
        var site = await nino.CreateSiteAsync(name);
        await nino.AssignAsync(site.Id, "Alice");
        return (nino, await host.SignInAsync("Alice"), site.Id);
    }

    private static Task<HttpResponseMessage> UploadRaw(Api who, Guid project, byte[] bytes, string fileName)
    {
        var form = new MultipartFormDataContent();
        var part = new ByteArrayContent(bytes);
        part.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        form.Add(part, "file", fileName);
        return who.Http.PostAsync($"/api/v1/projects/{project}/drawings", form);
    }

    internal static async Task<DrawingDto> UploadAndWait(Api who, Guid project, byte[] bytes, string fileName = "building.dwg")
    {
        var res = await UploadRaw(who, project, bytes, fileName);
        await Api.Ensure(res, HttpStatusCode.Created);
        var drawing = (await res.Content.ReadFromJsonAsync<DrawingDto>(Api.JsonOptions))!;
        Assert.Contains(drawing.Status, new[] { DrawingStatus.Waiting, DrawingStatus.Reading, DrawingStatus.ReadyForReview });
        return await Settle(who, project, drawing.Id);
    }

    private static async Task<DrawingDto> Settle(Api who, Guid project, Guid drawing)
    {
        for (var i = 0; i < 300; i++)
        {
            var d = await who.GetAsync<DrawingDto>($"/api/v1/projects/{project}/drawings/{drawing}");
            if (d.Status is not (DrawingStatus.Waiting or DrawingStatus.Reading)) return d;
            await Task.Delay(100);
        }
        throw new TimeoutException("The drawing was not read.");
    }

    private static Task<DrawingReviewDto> Review(Api who, Guid project, Guid drawing) =>
        who.GetAsync<DrawingReviewDto>($"/api/v1/projects/{project}/drawings/{drawing}/review");

    /// <param name="withSchedule">Also publish a schedule (if there is none yet), so that photos can be taken: one package
    /// that is not due before 2030, so it changes nothing in the reports of these tests.</param>
    internal static async Task Publish(Api who, Guid project, Guid drawing, bool withSchedule = true)
    {
        var review = await Review(who, project, drawing);
        Assert.Empty(review.Blockers);
        var done = await who.PostAsync<DrawingDto>($"/api/v1/projects/{project}/drawings/{drawing}/publish", new { version = review.Version });
        Assert.Equal(DrawingStatus.Published, done.Status);
        if (!withSchedule || (await who.GetAsync<ScheduleDto>($"/api/v1/projects/{project}/schedule")).PublishedRevision is not null) return;
        await who.PostAsync<ScheduleDto>($"/api/v1/projects/{project}/schedule/packages",
            new { name = "Painting", trade = "painting", start = "2030", finish = "2030", wholeBuilding = true }, HttpStatusCode.Created);
        await who.PostAsync<ScheduleDto>($"/api/v1/projects/{project}/schedule/publish", null);
    }

    private static Task<BuildingDto> Building(Api who, Guid project) => who.GetAsync<BuildingDto>($"/api/v1/projects/{project}/building");

    private static byte[] Committed => TestHost.Fixture("test-building.dwg");

    private static async Task<HttpResponseMessage> Put(Api who, string url, object body) => await who.Http.PutAsJsonAsync(url, body, Api.JsonOptions);

    [Fact]
    public async Task Import_finds_the_floors_flats_rooms_and_planned_work_and_changes_nothing_until_published()
    {
        var (nino, alice, project) = await SiteAsync("Drawing import");
        var drawing = await UploadAndWait(nino, project, Committed, "test-building.dwg");
        Assert.Equal((DrawingStatus.ReadyForReview, 1, (string?)null), (drawing.Status, drawing.Revision, drawing.StatusReason));
        // The original is stored unchanged.
        Assert.Equal(Committed, await nino.Http.GetByteArrayAsync($"/api/v1/projects/{project}/drawings/{drawing.Id}/file"));
        Assert.Equal(Inspection.Api.Hashing.Sha256Hex(Committed), drawing.Sha256);

        var review = await Review(nino, project, drawing.Id);
        Assert.Equal([("Floor 1", 0.0, 3.2, 2, 0), ("Floor 2", 3.2, 3.0, 2, 2)],
            review.Floors.Select(f => (f.Name, f.Elevation!.Value, f.Height!.Value, f.FlatCount, f.RoomCount)));
        Assert.Equal(6.2, review.BuildingHeight);
        Assert.Equal(("Walls", "Flats", "Rooms", "Ignore"), (Category("WALLS"), Category("FLATS"), Category("ROOMS"), Category("DIMENSIONS")));
        Assert.Equal(("Pipes", "Cables"), (Category("HEATING PIPE DN32"), Category("ELECTRIC CABLE")));
        string Category(string layer) => review.Layers.Single(l => l.Name == layer).Category;
        // A block whose name says nothing is listed, not guessed.
        var unmapped = Assert.Single(review.Blocks, b => b.Type is null && !b.Ignored);
        Assert.Equal(("kk04k4", 2), (unmapped.Name, unmapped.Count));
        Assert.Contains(review.Flags, f => f.Contains("1 block name"));

        // Nothing is in the project yet.
        var before = await Building(nino, project);
        Assert.Null(before.DrawingRevision);
        Assert.Empty(before.Floors);

        await Publish(nino, project, drawing.Id);
        var building = await Building(alice, project);
        Assert.Equal((1, 6.2), (building.DrawingRevision, building.HeightM));
        Assert.Equal(["1A", "1B", "2A", "2B"], building.Floors.SelectMany(f => f.Flats).Select(f => f.Name));
        Assert.All(building.Floors.SelectMany(f => f.Flats), f => Assert.InRange(f.AreaM2!.Value, 99, 101));

        var plan = await alice.GetAsync<FloorPlan>($"/api/v1/projects/{project}/floors/{building.Floors[1].Id}/plan");
        Assert.All(plan.Walls.SelectMany(w => w.P).Concat(plan.Flats.SelectMany(f => f.Outline).SelectMany(r => r)).Concat(plan.Elements.SelectMany(e => e.Lines).SelectMany(l => l)),
            v => Assert.InRange(v, 0, 1));
        var flat2B = plan.Flats.Single(f => f.Name == "2B");
        Assert.Equal(["Bathroom", "Bedroom"], plan.Rooms.Where(r => r.FlatId == flat2B.Id).Select(r => r.Name).Order());
        // Drawn top-down on the sheet means the plan is not upside down: flat 2A's label is near the top edge (y = 8 of 10 m).
        Assert.True(plan.Flats.Single(f => f.Name == "2A").LabelY < 0.35);

        string Room(string? id) => plan.Rooms.SingleOrDefault(r => r.Id == id)?.Name ?? "-";
        string Flat(string? id) => plan.Flats.SingleOrDefault(f => f.Id == id)?.Name ?? "Common";
        Assert.Equal([
            "2A|-|Cable|8 m", "2A|-|Pipe|9 m", "2A|-|Socket|1 pcs",
            "2B|Bathroom|Pipe|2.5 m", "2B|Bathroom|Pipe|3 m", "2B|Bathroom|Socket|1 pcs", "2B|Bedroom|AcUnit|2 pcs", "2B|Bedroom|Pipe|6 m", "2B|Bedroom|Socket|2 pcs",
            "Common|-|Pipe|4 m", "Common|-|Sprinkler|3 pcs",
        ], plan.Elements.Select(e => FormattableString.Invariant($"{Flat(e.FlatId)}|{Room(e.RoomId)}|{e.Type}|{e.Quantity:0.#} {e.Unit}")).Order(StringComparer.Ordinal));
        Assert.Equal("Heating pipe Ø32", plan.Elements.First(e => e.System == "heating").Name);
    }

    [Fact]
    public async Task Only_the_supervisor_can_upload_or_see_drawings()
    {
        var (nino, alice, project) = await SiteAsync("Drawing roles");
        Assert.Equal(HttpStatusCode.Forbidden, (await UploadRaw(alice, project, Committed, "a.dwg")).StatusCode);
        Assert.Empty(await nino.GetAsync<List<DrawingDto>>($"/api/v1/projects/{project}/drawings"));
        await using (var scope = host.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            Assert.False(await db.Drawings.AnyAsync(d => d.ProjectId == project));
        }
        var drawing = await UploadAndWait(nino, project, Committed);
        foreach (var path in new[] { "", $"/{drawing.Id}", $"/{drawing.Id}/review", $"/{drawing.Id}/file", $"/{drawing.Id}/floors/f1/plan" })
            Assert.Equal(HttpStatusCode.Forbidden, (await alice.Http.GetAsync($"/api/v1/projects/{project}/drawings{path}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await alice.PostRawAsync($"/api/v1/projects/{project}/drawings/{drawing.Id}/publish", new { version = 1 })).StatusCode);
        var giorgi = await host.SignInAsync("Giorgi");
        Assert.Equal(HttpStatusCode.NotFound, (await UploadRaw(giorgi, project, Committed, "a.dwg")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await giorgi.Http.GetAsync($"/api/v1/projects/{project}/building")).StatusCode);
    }

    [Fact]
    public async Task Wrong_files_are_refused_with_a_clear_message()
    {
        var (nino, _, project) = await SiteAsync("Drawing files");
        async Task Refused(byte[] bytes, string name, HttpStatusCode status, string text)
        {
            var res = await UploadRaw(nino, project, bytes, name);
            var detail = (await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("detail").GetString();
            Assert.Equal(status, res.StatusCode);
            Assert.Contains(text, detail);
        }
        var old = Committed.ToArray();
        "AC1009"u8.CopyTo(old);   // AutoCAD R12
        await Refused(old, "old.dwg", HttpStatusCode.UnsupportedMediaType, "AC1009");
        await Refused(TestHost.Fixture("notes.pdf"), "plan.dwg", HttpStatusCode.UnsupportedMediaType, "not a DWG or DXF");
        await Refused(TestHost.Fixture("sample.png"), "plan.dwg", HttpStatusCode.UnsupportedMediaType, "not a DWG or DXF");
        var huge = new byte[100 * 1024 * 1024 + 1];
        "AC1032"u8.CopyTo(huge);
        await Refused(huge, "huge.dwg", HttpStatusCode.RequestEntityTooLarge, "100 MB");
        Assert.Empty(await nino.GetAsync<List<DrawingDto>>($"/api/v1/projects/{project}/drawings"));

        // The right first bytes but damaged inside: stored, and Failed with a reason.
        var broken = Committed[..4000];
        var drawing = await UploadAndWait(nino, project, broken, "broken.dwg");
        Assert.Equal(DrawingStatus.Failed, drawing.Status);
        Assert.Contains("AutoCAD", drawing.StatusReason);
    }

    [Fact]
    public async Task Missing_labels_and_heights_are_flagged_and_stop_publishing_until_fixed()
    {
        var (nino, _, project) = await SiteAsync("Drawing labels");
        var drawing = await UploadAndWait(nino, project, TestBuilding.Dwg(new(Unlabelled: true)));
        var url = $"/api/v1/projects/{project}/drawings/{drawing.Id}";
        var review = await Review(nino, project, drawing.Id);
        Assert.Contains(review.Blockers, b => b.Contains("Floor 1: 1 flat(s) have no name"));
        Assert.Contains(review.Blockers, b => b.Contains("Floor 2 / 2B: 1 room(s) have no name"));
        Assert.Contains(review.Blockers, b => b.Contains("Floor 2: fill in the floor height"));
        Assert.Null(review.Floors[1].Height);
        Assert.Null(review.BuildingHeight);
        Assert.Equal(HttpStatusCode.Conflict, (await nino.PostRawAsync($"{url}/publish", new { version = review.Version })).StatusCode);

        var plan1 = await nino.GetAsync<FloorPlan>($"{url}/floors/{review.Floors[0].Key}/plan");
        await nino.PostAsync<DrawingDto>($"{url}/flats", new { version = review.Version, kind = "Rename", floor = review.Floors[0].Key, places = new[] { plan1.Flats.Single(f => f.Name == "").Id }, name = "1A" });
        // A second window with the old version cannot overwrite it.
        Assert.Equal(HttpStatusCode.Conflict, (await nino.PostRawAsync($"{url}/flats", new { version = review.Version, kind = "Rename", floor = review.Floors[0].Key, places = new[] { plan1.Flats[0].Id }, name = "X" })).StatusCode);
        var plan2 = await nino.GetAsync<FloorPlan>($"{url}/floors/{review.Floors[1].Key}/plan");
        await nino.PostAsync<DrawingDto>($"{url}/rooms", new { version = review.Version + 1, kind = "Rename", floor = review.Floors[1].Key, places = new[] { plan2.Rooms.Single(f => f.Name == "").Id }, name = "Bathroom" });
        var res = await Put(nino, $"{url}/floors", new
        {
            version = review.Version + 2,
            floors = new object[]
            {
                new { key = review.Floors[0].Key, name = "Ground", elevation = 0.0, height = 3.2, skip = false },
                new { key = review.Floors[1].Key, name = "First", elevation = 3.2, height = 2.8, skip = false },
            },
        });
        await Api.Ensure(res, HttpStatusCode.OK);
        await Publish(nino, project, drawing.Id);
        var building = await Building(nino, project);
        Assert.Equal([("Ground", 3.2), ("First", 2.8)], building.Floors.Select(f => (f.Name, f.Height!.Value)));
        Assert.Equal(["1A", "1B"], building.Floors[0].Flats.Select(f => f.Name));
        Assert.Equal(6.0, building.HeightM);
    }

    [Fact]
    public async Task Flats_can_be_split_and_merged_and_their_planned_work_follows()
    {
        var (nino, _, project) = await SiteAsync("Drawing outlines");
        var drawing = await UploadAndWait(nino, project, Committed);
        var url = $"/api/v1/projects/{project}/drawings/{drawing.Id}";
        var review = await Review(nino, project, drawing.Id);
        var floor = review.Floors[0].Key;
        var plan = await nino.GetAsync<FloorPlan>($"{url}/floors/{floor}/plan");
        var a = plan.Flats.Single(f => f.Name == "1A");
        double left = a.Outline[0].Where((_, i) => i % 2 == 0).Min(), right = a.Outline[0].Where((_, i) => i % 2 == 0).Max();
        double cut = left + (right - left) * 0.6;   // 6 m and 4 m

        Assert.Equal(HttpStatusCode.BadRequest, (await nino.PostRawAsync($"{url}/flats", new { version = review.Version, kind = "Split", floor, places = new[] { a.Id }, line = new[] { right + .1, 0.0, right + .1, 1.0 } })).StatusCode);
        await nino.PostAsync<DrawingDto>($"{url}/flats", new { version = review.Version, kind = "Split", floor, places = new[] { a.Id }, line = new[] { cut, 0.0, cut, 1.0 } });
        plan = await nino.GetAsync<FloorPlan>($"{url}/floors/{floor}/plan");
        Assert.Equal(3, plan.Flats.Count);
        var part = plan.Flats.Single(f => f.Name == "");
        Assert.Equal(60, plan.Flats.Single(f => f.Name == "1A").AreaM2!.Value, 0.5);
        Assert.Equal(40, part.AreaM2!.Value, 0.5);
        double Heating(string id) => plan.Elements.Where(e => e.FlatId == id && e.System == "heating").Sum(e => e.Quantity);
        Assert.Equal((5.0, 4.0), (Heating(a.Id), Heating(part.Id)));   // of the 9 m that ran through the whole flat

        await nino.PostAsync<DrawingDto>($"{url}/flats", new { version = review.Version + 1, kind = "Merge", floor, places = new[] { a.Id, part.Id } });
        plan = await nino.GetAsync<FloorPlan>($"{url}/floors/{floor}/plan");
        Assert.Equal(["1A", "1B"], plan.Flats.Select(f => f.Name).Order());
        Assert.Equal(9.0, Heating(a.Id), 0.1);
    }

    [Fact]
    public async Task Layer_and_block_choices_are_applied_and_remembered_for_the_next_upload()
    {
        var (nino, _, project) = await SiteAsync("Drawing mapping");
        var drawing = await UploadAndWait(nino, project, Committed);
        var url = $"/api/v1/projects/{project}/drawings/{drawing.Id}";
        var review = await Review(nino, project, drawing.Id);
        var res = await Put(nino, $"{url}/mapping", new
        {
            version = review.Version,
            unitToMetres = review.UnitToMetres,
            layers = review.Layers.Select(l => new { l.Name, category = l.Name == "ELECTRIC CABLE" ? "Ignore" : l.Category, l.System, l.Lines }),
            blocks = review.Blocks.Select(b => new { b.Name, type = b.Name == "kk04k4" ? "FloorDrain" : b.Type, b.Ignored }),
        });
        await Api.Ensure(res, HttpStatusCode.OK);
        Assert.Equal(DrawingStatus.ReadyForReview, (await Settle(nino, project, drawing.Id)).Status);
        var after = await Review(nino, project, drawing.Id);
        Assert.DoesNotContain(after.Counts, c => c.System == "electrical");
        Assert.Contains(after.Counts, c => c is { Where: "Floor 1 / 1A", Type: "FloorDrain", Quantity: 1 });
        Assert.DoesNotContain(after.Flags, f => f.Contains("have no type"));

        var bad = await Put(nino, $"{url}/mapping", new { version = after.Version, unitToMetres = 0.001, layers = new[] { new { name = "WALLS", category = "Pipes", system = "nonsense", lines = "Single" } }, blocks = Array.Empty<object>() });
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);

        var second = await UploadAndWait(nino, project, Committed);
        var next = await Review(nino, project, second.Id);
        Assert.Equal(2, next.Drawing.Revision);
        Assert.Equal("Ignore", next.Layers.Single(l => l.Name == "ELECTRIC CABLE").Category);
        Assert.Equal("FloorDrain", next.Blocks.Single(b => b.Name == "kk04k4").Type);
    }

    [Fact]
    public async Task A_new_revision_keeps_visits_on_their_flats_archives_removed_ones_and_leaves_old_reports_unchanged()
    {
        var (nino, alice, project) = await SiteAsync("Drawing revision");
        var first = await UploadAndWait(nino, project, Committed);
        await Publish(nino, project, first.Id);
        var building = await Building(alice, project);
        var flats = building.Floors.SelectMany(f => f.Flats).ToDictionary(f => f.Name);

        // Reports on 2A (renamed later) and 1B (removed later), made with revision 1.
        async Task<(Guid Visit, string Report)> Submit(Guid flat, string fixture)
        {
            var photo = await alice.UploadAsync(project, flat, fixture);
            await alice.WaitForAnalysisAsync(project, photo.VisitId);
            await alice.ApproveEverythingAsync(project, photo.VisitId);
            var doc = await alice.PostAsync<ReportDocument>($"/api/v1/projects/{project}/visits/{photo.VisitId}/submit", null);
            Assert.Equal(1, doc.DrawingRevision);
            return (photo.VisitId, await nino.Http.GetStringAsync($"/api/v1/projects/{project}/reports/{photo.VisitId}"));
        }
        var on2A = await Submit(flats["2A"].Id, "day1-flat2b.jpg");
        var on1B = await Submit(flats["1B"].Id, "day1-flat2b.jpg");

        var second = await UploadAndWait(nino, project, TestHost.Fixture("test-building-rev2.dwg"));
        var review = await Review(nino, project, second.Id);
        Assert.Contains(review.Changes, c => c is { Kind: "Renamed", What: "Flat", Before: "2A", After: "2C" });
        Assert.Contains(review.Changes, c => c is { Kind: "Removed", What: "Flat", Before: "1B" });
        Assert.Contains(review.Changes, c => c is { Kind: "Added", What: "Element", Where: "Floor 2 / 2C" } && c.After!.StartsWith("AC unit (Wall Mounted Air Conditioner): 1 pcs"));
        Assert.Equal(1, (await Building(alice, project)).DrawingRevision);   // still the old one
        await Publish(nino, project, second.Id);

        building = await Building(alice, project);
        Assert.Equal(2, building.DrawingRevision);
        Assert.Equal(["1A", "2B", "2C"], building.Floors.SelectMany(f => f.Flats).Select(f => f.Name).Order());
        var renamed = building.Floors.SelectMany(f => f.Flats).Single(f => f.Name == "2C");
        Assert.Equal((flats["2A"].Id, 1, true), (renamed.Id, renamed.SubmittedReports, renamed.VisitToday));
        Assert.Equal(flats["1A"].Id, building.Floors[0].Flats.Single().Id);

        var history = await nino.GetAsync<FlatHistory>($"/api/v1/projects/{project}/flats/{flats["2A"].Id}/history");
        Assert.Equal((1, "2C"), (history.Visits.Count, history.FlatName));
        Assert.Single((await nino.GetAsync<FlatHistory>($"/api/v1/projects/{project}/flats/{flats["1B"].Id}/history")).Visits);
        Assert.Equal(on2A.Report, await nino.Http.GetStringAsync($"/api/v1/projects/{project}/reports/{on2A.Visit}"));
        Assert.Equal(on1B.Report, await nino.Http.GetStringAsync($"/api/v1/projects/{project}/reports/{on1B.Visit}"));
        Assert.Equal(2, (await nino.GetAsync<ReportList>($"/api/v1/projects/{project}/reports")).Reports.Count);

        // The planned work of revision 1 is still there for the old reports.
        await using var scope = host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.True(await db.ExpectedElements.AnyAsync(e => e.DrawingId == first.Id));
        Assert.Equal(DrawingStatus.Superseded, (await db.Drawings.SingleAsync(d => d.Id == first.Id)).Status);

        // A removed flat takes no new photos; floors and flats cannot be typed in by hand any more.
        Assert.Equal(HttpStatusCode.Conflict, (await alice.UploadRawAsync(project, flats["1B"].Id, TestHost.Fixture("day2-flat2b.jpg"))).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await nino.PostRawAsync($"/api/v1/projects/{project}/floors", new { name = "Floor 9" })).StatusCode);
        // An older revision cannot replace a newer one.
        Assert.Equal(HttpStatusCode.Conflict, (await nino.PostRawAsync($"/api/v1/projects/{project}/drawings/{first.Id}/publish", new { version = 1 })).StatusCode);

        // Back to the first drawing: the removed flat comes back with its history.
        var third = await UploadAndWait(nino, project, Committed);
        await Publish(nino, project, third.Id);
        Assert.Contains((await Building(alice, project)).Floors[0].Flats, f => f.Id == flats["1B"].Id && f.SubmittedReports == 1);
    }

    [Fact]
    public async Task The_supervisor_can_say_that_a_renamed_flat_is_a_new_one()
    {
        var (nino, alice, project) = await SiteAsync("Drawing link");
        await Publish(nino, project, (await UploadAndWait(nino, project, Committed)).Id);
        var old2A = (await Building(alice, project)).Floors[1].Flats.Single(f => f.Name == "2A").Id;
        var second = await UploadAndWait(nino, project, TestBuilding.Dwg(new(Rename2A: "2C")));
        var review = await Review(nino, project, second.Id);
        var floor = review.Floors[1].Key;
        var url = $"/api/v1/projects/{project}/drawings/{second.Id}";
        var plan = await nino.GetAsync<FloorPlan>($"{url}/floors/{floor}/plan");
        var flat = plan.Flats.Single(f => f.Name == "2C").Id;
        Assert.Equal(old2A, review.Matches.Single(m => m.Place == flat).Existing);
        await nino.PostAsync<DrawingDto>($"{url}/flats", new { version = review.Version, kind = "Link", floor, places = new[] { flat }, existing = (Guid?)null });
        review = await Review(nino, project, second.Id);
        Assert.Contains(review.Changes, c => c is { Kind: "Removed", What: "Flat", Before: "2A" });
        Assert.Contains(review.Changes, c => c is { Kind: "Added", What: "Flat", After: "2C" });
        await Publish(nino, project, second.Id);
        Assert.NotEqual(old2A, (await Building(alice, project)).Floors[1].Flats.Single(f => f.Name == "2C").Id);
    }

    [Fact]
    public async Task Photos_remember_the_room_and_only_take_rooms_of_the_chosen_flat()
    {
        var (nino, alice, project) = await SiteAsync("Drawing rooms");
        await Publish(nino, project, (await UploadAndWait(nino, project, Committed)).Id);
        var building = await Building(alice, project);
        var plan = await alice.GetAsync<FloorPlan>($"/api/v1/projects/{project}/floors/{building.Floors[1].Id}/plan");
        Guid bedroom = Guid.Parse(plan.Rooms.Single(r => r.Name == "Bedroom").Id), flat2A = Guid.Parse(plan.Flats.Single(f => f.Name == "2A").Id), flat2B = Guid.Parse(plan.Flats.Single(f => f.Name == "2B").Id);

        Assert.Equal(HttpStatusCode.NotFound, (await alice.UploadRawAsync(project, flat2A, TestHost.Fixture("day1-flat2b.jpg"), roomId: bedroom)).StatusCode);
        // A flat of another project is not found here.
        var other = await SiteAsync("Drawing rooms, other project");
        await Publish(other.Nino, other.Project, (await UploadAndWait(other.Nino, other.Project, Committed)).Id);
        var foreign = (await Building(other.Alice, other.Project)).Floors[1].Flats[0].Id;
        Assert.Equal(HttpStatusCode.NotFound, (await alice.UploadRawAsync(project, foreign, TestHost.Fixture("day1-flat2b.jpg"))).StatusCode);

        var res = await alice.UploadRawAsync(project, flat2B, TestHost.Fixture("day1-flat2b.jpg"), roomId: bedroom);
        await Api.Ensure(res, HttpStatusCode.Created);
        var photo = (await res.Content.ReadFromJsonAsync<PhotoDto>(Api.JsonOptions))!;
        Assert.Equal((bedroom, "Bedroom"), (photo.RoomId, photo.RoomName));
        var whole = await alice.UploadAsync(project, flat2B, "day2-flat2b.jpg");
        Assert.Null(whole.RoomId);
        var report = (await alice.WaitForAnalysisAsync(project, photo.VisitId)).Report;
        Assert.Equal("Bedroom", report.Photos.Single(p => p.Id == photo.Id).Room!.Name);
        Assert.True((await Building(alice, project)).Floors[1].Flats.Single(f => f.Id == flat2B).VisitToday);
        // The supervisor does not see that a draft exists.
        Assert.False((await Building(nino, project)).Floors[1].Flats.Single(f => f.Id == flat2B).VisitToday);
    }

    [Fact]
    public async Task Publishing_over_typed_in_floors_keeps_the_flats_that_match_by_name()
    {
        host.SetLocalTime(TestHost.Day1, 9);
        var nino = await host.SignInAsync("Nino");
        var site = await nino.CreateSiteAsync("Drawing over typed", ("Floor 2", ["2B", "2Z"]));
        var old2B = site.Floors[0].Flats.Single(f => f.Name == "2B").Id;
        var drawing = await UploadAndWait(nino, site.Id, Committed);
        await Publish(nino, site.Id, drawing.Id);
        var building = await Building(nino, site.Id);
        Assert.Equal(old2B, building.Floors[1].Flats.Single(f => f.Name == "2B").Id);
        Assert.DoesNotContain(building.Floors.SelectMany(f => f.Flats), f => f.Name == "2Z");
    }
}
