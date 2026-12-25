using Inspection.Api.Ai;
using Inspection.Api.Data;
using Inspection.Api.DrawingImport;
using Inspection.Api.Photos;
using Inspection.Api.Reports;
using Microsoft.EntityFrameworkCore;

namespace Inspection.Api.Jobs;

/// <summary>A planned thing that was not found, marked on a photo where it should be. An AI estimate.</summary>
/// <param name="Key">The check's key ("|Radiator", "heating|Pipe"), with <paramref name="RoomId"/> it names the check.</param>
public sealed record PlacedMark(Guid PhotoId, Guid? RoomId, string Key, string Label, EllipseDto Ellipse, string Note, bool Likely = false);

/// <summary>One photo of a placement job: the room it was in, which missing things it was asked about, and whether that failed.</summary>
/// <param name="Asked">Target ids (<see cref="Placements.TargetId(ElementCheck)"/>) the model was asked about, or that had nothing to mark on the plan.</param>
/// <param name="Failed">No usable answer: asked again at the visit's next refresh, unless that was already paid for too often.</param>
/// <param name="Paid">Calls of this job that cost money and gave no usable answer.</param>
public sealed record PlacedPhoto(Guid PhotoId, Guid? RoomId, List<string> Asked, bool Failed = false, int Paid = 0);

/// <summary>
/// What a placement job stored: the marks of every photo it covers, including ones carried over from earlier jobs, so the
/// latest store is the whole answer. Photos are remembered one by one, so a new photo only costs a call for itself.
/// </summary>
public sealed record PlacementStore(List<PlacedMark> Marks, List<PlacedPhoto>? Photos = null, List<string>? Notes = null);

public static class Placements
{
    /// <summary>Per visit: at most this many photos are marked, with at most this many missing things on each.</summary>
    public const int MaxPhotos = 8, MaxTargets = 9;

    /// <summary>The same question (photo, room, missing things) is never paid for more often than this without a usable answer.</summary>
    public const int MaxPaid = 2;

    /// <summary>After this many jobs in a row that crashed without storing anything, the visit gets no more of them.</summary>
    public const int MaxCrashes = 2;

    /// <summary>The missing checks. Ones the employee said are there (Rejected) are skipped when marking.</summary>
    public static IQueryable<ElementCheck> Missing(AppDbContext db, Guid visitId) =>
        db.ElementChecks.Where(c => c.VisitId == visitId && c.Status == CheckStatus.Missing);

    public static IQueryable<Photo> Usable(AppDbContext db, Guid visitId) =>
        db.Photos.Where(p => p.VisitId == visitId && !p.Outside && (p.Status == PhotoStatus.Done || p.Status == PhotoStatus.NoIssuesFound));

    public static bool Fits(ElementCheck c, Photo p) => c.RoomId is null || p.RoomId is null || c.RoomId == p.RoomId;

    public static string TargetId(Guid? roomId, string key) => $"{roomId}|{key}";
    public static string TargetId(ElementCheck c) => TargetId(c.RoomId, CheckKeys.Of(c.System, c.Type, c.Unit));

    /// <summary>The photos to mark and what to mark on each, in a fixed order, so the queue and the job agree.</summary>
    public static List<(Photo Photo, List<ElementCheck> Targets)> Work(IEnumerable<ElementCheck> missing, IEnumerable<Photo> photos)
    {
        var open = missing.Where(c => c.Decision != FindingDecision.Rejected).OrderBy(TargetId, StringComparer.Ordinal).ToList();
        return photos.OrderBy(p => p.CapturedAt).ThenBy(p => p.Id)
            .Select(p => (Photo: p, Targets: open.Where(c => Fits(c, p)).Take(MaxTargets).ToList()))
            .Where(x => x.Targets.Count > 0).Take(MaxPhotos).ToList();
    }

    /// <summary>The visit's finished placement jobs that stored a result, newest first.</summary>
    private static IQueryable<string> Stored(AppDbContext db, Guid visitId) => db.AiJobs.AsNoTracking()
        .Where(j => j.VisitId == visitId && j.Kind == AiJobKind.Placement && j.ResultJson != null && (j.Status == AiJobStatus.Succeeded || j.Status == AiJobStatus.Failed))
        .OrderByDescending(j => j.Attempt).Select(j => j.ResultJson!);

    public static async Task<List<PlacementStore>> StoresAsync(AppDbContext db, Guid visitId, CancellationToken ct) =>
        [.. (await Stored(db, visitId).ToListAsync(ct)).Select(j => Json.Deserialize<PlacementStore>(j)!)];

    /// <summary>The newest store: it carries every mark still known (see <see cref="PlacementStore"/>).</summary>
    public static async Task<PlacementStore?> LatestAsync(AppDbContext db, Guid visitId, CancellationToken ct) =>
        await Stored(db, visitId).FirstOrDefaultAsync(ct) is { } json ? Json.Deserialize<PlacementStore>(json) : null;

    public static Task<bool> PendingAsync(AppDbContext db, Guid visitId, CancellationToken ct) =>
        db.AiJobs.AnyAsync(j => j.VisitId == visitId && j.Kind == AiJobKind.Placement && (j.Status == AiJobStatus.Queued || j.Status == AiJobStatus.Running), ct);

    /// <summary>The newest placement jobs all crashed without storing anything: something is broken, stop asking.</summary>
    public static async Task<bool> KeepsCrashingAsync(AppDbContext db, Guid visitId, CancellationToken ct)
    {
        var newest = await db.AiJobs.AsNoTracking().Where(j => j.VisitId == visitId && j.Kind == AiJobKind.Placement)
            .OrderByDescending(j => j.Attempt).Take(MaxCrashes).Select(j => j.Status == AiJobStatus.Failed && j.ResultJson == null).ToListAsync(ct);
        return newest.Count == MaxCrashes && newest.All(crashed => crashed);
    }
}

/// <summary>What earlier placement jobs of a visit answered, photo by photo. Pure, for the queue and the job.</summary>
public sealed class PlacementMemory
{
    private readonly Dictionary<(Guid, Guid?), (PlacedPhoto Photo, List<PlacedMark> Marks)> _answered = [];
    private readonly Dictionary<(Guid, Guid?, string), int> _paid = [];

    /// <param name="stores">Newest first.</param>
    public PlacementMemory(IEnumerable<PlacementStore> stores)
    {
        foreach (var store in stores)
            foreach (var photo in store.Photos ?? [])
            {
                var (at, question) = ((photo.PhotoId, photo.RoomId), (photo.PhotoId, photo.RoomId, Question(photo.Asked)));
                if (photo.Failed) _paid[question] = _paid.GetValueOrDefault(question) + photo.Paid;
                else if (!_answered.ContainsKey(at))
                    _answered[at] = (photo, store.Marks.Where(m => m.PhotoId == photo.PhotoId && photo.Asked.Contains(Placements.TargetId(m.RoomId, m.Key))).ToList());
            }
    }

    private static string Question(IEnumerable<string> targets) => string.Join(";", targets.Order(StringComparer.Ordinal));

    /// <summary>An earlier answer for this photo in this room that covers every target: its marks, else null.</summary>
    public (PlacedPhoto Photo, List<PlacedMark> Marks)? Answer(Photo photo, IReadOnlyList<string> targets) =>
        _answered.TryGetValue((photo.Id, photo.RoomId), out var a) && targets.All(a.Photo.Asked.Contains) ? a : null;

    /// <summary>Marks an earlier answer gave for this photo in this room, even if it did not cover every target now.</summary>
    public List<PlacedMark> Known(Photo photo) => _answered.TryGetValue((photo.Id, photo.RoomId), out var a) ? a.Marks : [];

    /// <summary>How often this question was paid for without a usable answer. A call that cost nothing (the AI was down) does not count.</summary>
    public int Paid(Photo photo, IReadOnlyList<string> targets) => _paid.GetValueOrDefault((photo.Id, photo.RoomId, Question(targets)));

    /// <summary>Paid for too often without a usable answer: leave it until the question changes.</summary>
    public bool GaveUp(Photo photo, IReadOnlyList<string> targets) => Paid(photo, targets) >= Placements.MaxPaid;

    /// <summary>A photo that needs a call: no earlier answer covers it, and it was not given up.</summary>
    public bool Needs(Photo photo, IReadOnlyList<string> targets) => Answer(photo, targets) is null && !GaveUp(photo, targets);
}

public sealed partial class AiJobProcessor
{
    /// <summary>
    /// For each photo of a room with planned things that were not found: where on the photo they should be. Photos an earlier
    /// job already answered for the same things keep that answer; only new or changed photos cost a call.
    /// </summary>
    private async Task PlacementAsync(AiJob job, CancellationToken ct)
    {
        var visit = await db.Visits.AsNoTracking().SingleAsync(v => v.Id == job.VisitId, ct);
        if (visit.Status != ReportStatus.Draft || visit.DrawingId is not { } drawingId)
        {
            await FinishAsync(job, AiJobStatus.Failed, "The report was submitted, or has no drawing.", ct);
            return;
        }
        var missing = await Placements.Missing(db, visit.Id).AsNoTracking().ToListAsync(ct);
        var photos = await Placements.Usable(db, visit.Id).AsNoTracking().ToListAsync(ct);
        var stores = await Placements.StoresAsync(db, visit.Id, ct);
        // Interrupted earlier (the server restarted): the photos this job already has an answer for are not paid for again.
        if (job.ResultJson is { } started) stores.Insert(0, Json.Deserialize<PlacementStore>(started)!);
        var memory = new PlacementMemory(stores);
        var store = new PlacementStore([], [], []);
        job.Provider = analyzer.Provider; job.Model = options.Value.Model; job.PromptVersion = Prompts.PlacementVersion;

        var work = Placements.Work(missing, photos);
        var ask = new List<(Photo Photo, List<ElementCheck> Targets)>();
        var reused = 0;
        foreach (var (photo, targets) in work)
        {
            var ids = targets.Select(Placements.TargetId).ToList();
            if (memory.Answer(photo, ids) is { } earlier)
            {
                store.Photos!.Add(earlier.Photo);
                store.Marks.AddRange(earlier.Marks);
                reused++;
            }
            else if (!memory.GaveUp(photo, ids)) ask.Add((photo, targets));
            else store.Marks.AddRange(memory.Known(photo));
        }
        if (ask.Count == 0 || !analyzer.HasPlacement)
        {
            job.ResultJson = Json.Serialize(store);
            await FinishAsync(job, AiJobStatus.Succeeded, null, ct);
            return;
        }

        var flat = await db.Flats.AsNoTracking().Include(f => f.Floor).SingleAsync(f => f.Id == visit.FlatId, ct);
        var rooms = await db.Rooms.AsNoTracking().Where(r => r.FlatId == flat.Id && r.ArchivedAt == null).ToListAsync(ct);
        var elements = await db.ExpectedElements.AsNoTracking().Where(e => e.DrawingId == drawingId && e.FlatId == flat.Id).ToListAsync(ct);
        var plan = Plans.OfFlat(flat.Floor!, flat, rooms, elements.Where(e => CheckKeys.IsCompared(e.Type)));
        var roomName = rooms.ToDictionary(r => r.Id, r => r.Name);

        var failures = 0;
        foreach (var (photo, targets) in ask)
        {
            var asked = targets.Select(Placements.TargetId).ToList();
            var numbered = targets.Select((c, i) => (Ref: $"M{i + 1}", Number: i + 1, Check: c,
                Elements: (IReadOnlyList<PlanElement>)plan.Elements.Where(e => e.Type == c.Type && (c.Unit != "m" || e.System == c.System)
                    && (c.RoomId is null || e.RoomId == c.RoomId.ToString())).ToList())).Where(t => t.Elements.Count > 0).ToList();
            // Nothing of it on the plan: nothing to show the model. Remembered, so it is not asked again.
            if (numbered.Count == 0) { store.Photos!.Add(new(photo.Id, photo.RoomId, asked)); continue; }

            var original = await storage.ReadAsync(photo.Id, PhotoContentKind.Original, ct);
            if (original is null)
            {
                store.Notes!.Add($"Photo {photo.Id}: the bytes are missing.");
                store.Photos!.Add(new(photo.Id, photo.RoomId, asked));
                continue;
            }
            var size = PhotoInspector.ModelSize(photo.Width, photo.Height);
            var picture = PhotoInspector.Render(original.Bytes, [(0, 0, 1, 1)], (_, _) => size)[0];
            var planPng = PlanPicture.Render(plan, photo.RoomId?.ToString(), numbered.Select(t => (t.Number, t.Elements)).ToList());
            if (options.Value.PlacementDebugDir is { Length: > 0 } dir) { Directory.CreateDirectory(dir); await File.WriteAllBytesAsync(Path.Combine(dir, $"{photo.Id}.png"), planPng, ct); }
            var input = new PlacementInput(picture, size.Width, size.Height, planPng, photo.RoomId is { } rid ? roomName.GetValueOrDefault(rid) : null,
                numbered.Select(t => new PlacementTarget(t.Ref, CheckKeys.Label(t.Check.System, t.Check.Type, t.Check.Unit), t.Check.Unit == "m")).ToList(), job.ProjectId);

            // Submitted meanwhile: the marks would reach nobody, so no more calls.
            if (!await db.Visits.AnyAsync(v => v.Id == visit.Id && v.Status == ReportStatus.Draft, ct)) break;
            var (validated, paid) = await AskPlacementAsync(job, input, memory.Paid(photo, asked), ct);
            if (!validated.Ok)
            {
                failures++;
                store.Photos!.Add(new(photo.Id, photo.RoomId, asked, Failed: true, paid));
                store.Marks.AddRange(memory.Known(photo)); // older marks of this photo stay shown
                store.Notes!.Add($"Photo {photo.Id}: " + string.Join(" ", validated.Errors.Take(3)));
                log.LogWarning("Placement on photo {Photo} failed: {Errors}", photo.Id, string.Join(" ", validated.Errors.Take(3)));
                await SaveSoFarAsync();
                continue;
            }
            store.Photos!.Add(new(photo.Id, photo.RoomId, asked));
            foreach (var m in validated.Value!.Marks)
            {
                var t = numbered.First(x => x.Ref == m.Ref);
                if (m.Ellipse is { } e)
                    store.Marks.Add(new(photo.Id, t.Check.RoomId, CheckKeys.Of(t.Check.System, t.Check.Type, t.Check.Unit), CheckKeys.Label(t.Check.System, t.Check.Type, t.Check.Unit), e, m.Note, m.Likely));
            }
            await SaveSoFarAsync();
        }

        job.ResultJson = Json.Serialize(store);
        audit.Record(job.ProjectId, Actor.Ai, "ai.placement", "visit", visit.Id, after: new { job = job.Id, marks = store.Marks.Count, photos = ask.Count, reused, failures });
        var allFailed = failures > 0 && failures == ask.Count;
        await FinishAsync(job, allFailed ? AiJobStatus.Failed : AiJobStatus.Succeeded,
            allFailed ? "Marking on the photos failed: " + string.Join(" ", store.Notes!.Take(2)) : null, ct);

        // After every photo: a crash or a restart loses neither the answer nor its cost, and a long job keeps its lease.
        async Task SaveSoFarAsync()
        {
            job.ResultJson = Json.Serialize(store);
            job.LockedUntil = time.GetUtcNow() + options.Value.JobLease;
            await db.SaveChangesAsync(ct);
        }
    }

    /// <summary>
    /// Asks about one photo. An answer that does not add up is usually right the second time, so it is asked again at once; after
    /// an error (the AI is down, no credit) the visit's next refresh asks again. Never paid for more than
    /// <see cref="Placements.MaxPaid"/> times, counting <paramref name="paidBefore"/>.
    /// </summary>
    private async Task<(Validated<PlacementResult> Answer, int Paid)> AskPlacementAsync(AiJob job, PlacementInput input, int paidBefore, CancellationToken ct)
    {
        var refs = input.Targets.Select(t => t.Ref).ToList();
        for (var paid = 0; ;)
        {
            var output = await analyzer.PlacePlannedAsync(input, ct);
            Stamp(job, output);
            var answer = output.Error is null
                ? AnalysisValidator.ValidatePlacement(output.RawJson, refs, (input.Width, input.Height))
                : new Validated<PlacementResult>(null, [output.Error]);
            if (answer.Ok) return (answer, paid);
            if (output.Error is null || output.CostUsd is not null) paid++;
            if (output.Error is not null || paidBefore + paid >= Placements.MaxPaid) return (answer, paid);
        }
    }
}
