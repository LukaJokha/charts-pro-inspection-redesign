using System.Text.Json;
using Inspection.Api.Ai;
using Inspection.Api.Data;
using Inspection.Drawings;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Inspection.Api.Reports;

/// <summary>
/// The work schedule: revisions, and for each visit what the schedule expects, what the photos show, and the result.
/// Late work becomes an Overdue finding that a person approves or rejects. Plain rules on the server, no AI call.
/// </summary>
public sealed class ScheduleService(AppDbContext db, IOptions<AiOptions> ai, TimeProvider time)
{
    public const string NotReady = "Schedule not ready yet. The supervisor has to publish the work schedule before photos can be taken.";

    public Task<ScheduleRevision?> PublishedAsync(Guid projectId, CancellationToken ct) =>
        db.ScheduleRevisions.Where(r => r.ProjectId == projectId && r.Status == ScheduleStatus.Published)
            .OrderByDescending(r => r.Number).FirstOrDefaultAsync(ct);

    public Task<ScheduleRevision?> DraftAsync(Guid projectId, CancellationToken ct) =>
        db.ScheduleRevisions.SingleOrDefaultAsync(r => r.ProjectId == projectId && r.Status == ScheduleStatus.Draft, ct);

    /// <summary>A project with a published drawing needs a published schedule before any photo.</summary>
    public async Task<bool> BlocksPhotosAsync(Guid projectId, CancellationToken ct) =>
        await db.Drawings.AnyAsync(d => d.ProjectId == projectId && d.Status == DrawingStatus.Published, ct)
        && !await db.ScheduleRevisions.AnyAsync(r => r.ProjectId == projectId && r.Status == ScheduleStatus.Published, ct);

    /// <summary>The revision to edit: the open draft, or a new one copied from the published schedule.</summary>
    public async Task<ScheduleRevision> EditableAsync(Guid projectId, Guid userId, CancellationToken ct)
    {
        if (await DraftAsync(projectId, ct) is { } draft) return draft;
        var published = await PublishedAsync(projectId, ct);
        var number = (await db.ScheduleRevisions.Where(r => r.ProjectId == projectId).MaxAsync(r => (int?)r.Number, ct) ?? 0) + 1;
        draft = new ScheduleRevision { Id = Guid.CreateVersion7(), ProjectId = projectId, Number = number, Status = ScheduleStatus.Draft, CreatedAt = time.GetUtcNow(), CreatedById = userId };
        db.ScheduleRevisions.Add(draft);
        if (published is null) return draft;

        var packages = await db.WorkPackages.AsNoTracking().Where(p => p.RevisionId == published.Id).ToListAsync(ct);
        var ids = packages.Select(p => p.Id).ToList();
        var newId = packages.ToDictionary(p => p.Id, _ => Guid.CreateVersion7());
        foreach (var p in packages) db.WorkPackages.Add(new WorkPackage
        {
            Id = newId[p.Id], RevisionId = draft.Id, Key = p.Key, Name = p.Name, Trade = p.Trade, StartOn = p.StartOn, StartPrecision = p.StartPrecision,
            FinishOn = p.FinishOn, FinishPrecision = p.FinishPrecision, SortOrder = p.SortOrder,
        });
        foreach (var s in await db.WorkPackageScopes.AsNoTracking().Where(s => ids.Contains(s.PackageId)).ToListAsync(ct))
            db.WorkPackageScopes.Add(new WorkPackageScope { Id = Guid.CreateVersion7(), PackageId = newId[s.PackageId], FloorId = s.FloorId, FlatId = s.FlatId });
        foreach (var d in await db.WorkPackageDeliverables.AsNoTracking().Where(d => ids.Contains(d.PackageId)).ToListAsync(ct))
            db.WorkPackageDeliverables.Add(new WorkPackageDeliverable { Id = Guid.CreateVersion7(), PackageId = newId[d.PackageId], ElementType = d.ElementType, LayerName = d.LayerName });
        foreach (var d in await db.WorkPackageDependencies.AsNoTracking().Where(d => ids.Contains(d.PackageId)).ToListAsync(ct))
            db.WorkPackageDependencies.Add(new WorkPackageDependency { PackageId = newId[d.PackageId], DependsOnPackageId = newId[d.DependsOnPackageId] });
        return draft;
    }

    /// <summary>Everything about the packages of one revision, loaded once.</summary>
    public sealed record PackageSet(List<WorkPackage> Packages, ILookup<Guid, WorkPackageScope> Scopes, ILookup<Guid, WorkPackageDeliverable> Deliverables, ILookup<Guid, Guid> DependsOn)
    {
        public bool Covers(WorkPackage p, Flat flat) =>
            Scopes[p.Id].Any(s => (s.FloorId is null && s.FlatId is null) || s.FloorId == flat.FloorId || s.FlatId == flat.Id);
    }

    public async Task<PackageSet> LoadAsync(Guid revisionId, CancellationToken ct)
    {
        var packages = await db.WorkPackages.AsNoTracking().Where(p => p.RevisionId == revisionId).OrderBy(p => p.SortOrder).ThenBy(p => p.FinishOn).ToListAsync(ct);
        var ids = packages.Select(p => p.Id).ToList();
        var scopes = await db.WorkPackageScopes.AsNoTracking().Where(s => ids.Contains(s.PackageId)).ToListAsync(ct);
        var deliverables = await db.WorkPackageDeliverables.AsNoTracking().Where(d => ids.Contains(d.PackageId)).ToListAsync(ct);
        var deps = await db.WorkPackageDependencies.AsNoTracking().Where(d => ids.Contains(d.PackageId)).ToListAsync(ct);
        return new(packages, scopes.ToLookup(s => s.PackageId), deliverables.ToLookup(d => d.PackageId), deps.ToLookup(d => d.PackageId, d => d.DependsOnPackageId));
    }

    /// <summary>The check keys a package delivers, for the drawing the visit uses.</summary>
    public async Task<Dictionary<Guid, HashSet<string>>> KeysAsync(PackageSet set, Guid? drawingId, IEnumerable<string> plannedKeys, CancellationToken ct)
    {
        var layers = drawingId is null ? new Dictionary<string, DrawingLayer>()
            : await db.DrawingLayers.AsNoTracking().Where(l => l.DrawingId == drawingId).ToDictionaryAsync(l => l.LayerName, ct);
        var planned = plannedKeys.ToList();
        return set.Packages.ToDictionary(p => p.Id, p => ScheduleRules.KeysOf(
            set.Deliverables[p.Id].Where(d => d.ElementType != null).Select(d => d.ElementType!),
            set.Deliverables[p.Id].Where(d => d.LayerName != null && layers.ContainsKey(d.LayerName)).Select(d => (layers[d.LayerName!].Category, layers[d.LayerName!].System)),
            planned));
    }

    /// <summary>Check keys of the packages that are started or due by the visit date: they are compared with the drawing.</summary>
    public async Task<HashSet<string>> DueKeysAsync(Visit visit, CancellationToken ct)
    {
        if (visit.ScheduleRevisionId is null) return [];
        var flat = await db.Flats.AsNoTracking().SingleAsync(f => f.Id == visit.FlatId, ct);
        var set = await LoadAsync(visit.ScheduleRevisionId.Value, ct);
        var planned = await db.ExpectedElements.AsNoTracking().Where(e => e.DrawingId == visit.DrawingId && e.FlatId == visit.FlatId)
            .Select(e => new { e.System, e.Type, e.Unit }).Distinct().ToListAsync(ct);
        var keys = await KeysAsync(set, visit.DrawingId, planned.Select(p => CheckKeys.Of(p.System, p.Type, p.Unit)), ct);
        return [.. set.Packages.Where(p => set.Covers(p, flat) && ScheduleRules.Expected(p.StartOn, p.FinishOn, visit.VisitDate) != ExpectedState.NotDue)
            .SelectMany(p => keys[p.Id])];
    }

    /// <summary>
    /// Recomputes a draft visit's package checks and Overdue findings. Call after the comparison with the drawing was
    /// recomputed and saved. What the employee decided about an Overdue finding stays while the package is still late.
    /// </summary>
    public async Task RecomputeAsync(Visit visit, CancellationToken ct)
    {
        var rows = await db.PackageChecks.Where(c => c.VisitId == visit.Id).ToListAsync(ct);
        var findingIds = rows.Where(r => r.FindingId != null).Select(r => r.FindingId!.Value).ToList();
        var findings = await db.Findings.Where(f => findingIds.Contains(f.Id)).ToDictionaryAsync(f => f.Id, ct);
        var now = time.GetUtcNow();
        void Drop(PackageCheck row, string why)
        {
            if (row.FindingId is { } id && findings.TryGetValue(id, out var f)) f.DroppedReason = why;
            row.FindingId = null;
        }
        if (visit.ScheduleRevisionId is null)
        {
            foreach (var r in rows) Drop(r, "The visit has no schedule.");
            db.PackageChecks.RemoveRange(rows);
            return;
        }

        var flat = await db.Flats.AsNoTracking().Include(f => f.Floor).SingleAsync(f => f.Id == visit.FlatId, ct);
        var rooms = await db.Rooms.AsNoTracking().Where(r => r.FlatId == flat.Id && r.ArchivedAt == null).OrderBy(r => r.SortOrder).ToListAsync(ct);
        var set = await LoadAsync(visit.ScheduleRevisionId.Value, ct);
        var photos = await db.Photos.AsNoTracking().Where(p => p.VisitId == visit.Id && !p.Outside && (p.Status == PhotoStatus.Done || p.Status == PhotoStatus.NoIssuesFound))
            .OrderBy(p => p.CapturedAt).Select(p => new { p.Id, p.RoomId }).ToListAsync(ct);
        var planned = visit.DrawingId is null ? []
            : await db.ExpectedElements.AsNoTracking().Where(e => e.DrawingId == visit.DrawingId && e.FlatId == flat.Id).ToListAsync(ct);
        var seen = await db.SeenElements.AsNoTracking().Where(s => s.VisitId == visit.Id)
            .Select(s => new ElementChecks.Seen(s.Id, s.PhotoId, s.Type, s.System, s.Count, s.Installed, s.SameAsId)).ToListAsync(ct);
        var located = await db.SeenElements.AsNoTracking().Where(s => s.VisitId == visit.Id && s.Installed == InstalledState.Started).ToListAsync(ct);
        var plannedRows = planned.Select(e => new ElementChecks.Planned(e.RoomId, e.System, e.Type, e.Unit, e.Quantity)).ToList();
        var covered = visit.DrawingId is { } drawingId ? await StageFromDrawing.CoveredAsync(db, drawingId, ct) : [];
        var photoPlaces = photos.Select(p => (p.Id, p.RoomId)).ToList();
        // Every planned kind, due or not: whether a package is done does not depend on what is switched on for the drawing check.
        var lines = ElementChecks.Compare(plannedRows, photoPlaces, seen, plannedRows.Select(p => CheckKeys.Of(p.System, p.Type, p.Unit)).ToHashSet());
        var there = (await db.ElementChecks.AsNoTracking().Where(c => c.VisitId == visit.Id && c.Status == CheckStatus.Missing && c.Decision == FindingDecision.Rejected).ToListAsync(ct))
            .Select(c => (c.RoomId, CheckKeys.Of(c.System, c.Type, c.Unit))).ToHashSet();
        var keys = await KeysAsync(set, visit.DrawingId, plannedRows.Select(p => CheckKeys.Of(p.System, p.Type, p.Unit)), ct);
        var stagesByPhoto = await StagesByPhotoAsync(visit.Id, photos.Select(p => p.Id).ToList(), ct);
        var jobOf = await db.AnalysisJobsAsync(visit.Id, ct);
        var mapping = ai.Value.StageMapping;

        var byRoom = photos.Any(p => p.RoomId != null) && rooms.Count > 0;
        var places = byRoom ? rooms.Select(r => (Guid?)r.Id).ToList() : [null];
        var rowPackages = rows.Select(r => r.PackageId).Distinct().ToList();
        var packageKeyOf = await db.WorkPackages.AsNoTracking().Where(p => rowPackages.Contains(p.Id)).ToDictionaryAsync(p => p.Id, p => p.Key, ct);
        var free = rows.ToList();
        var order = 1000;
        var work = await WorkInFlats.LoadAsync(db, this, set, visit.DrawingId, ct);
        var mineHere = set.Packages.Where(p => work.Has(p, flat)).ToList();
        foreach (var p in mineHere)
        {
            var expected = ScheduleRules.Expected(p.StartOn, p.FinishOn, visit.VisitDate);
            var stageNames = Trades.StagesOf(p.Trade, mapping);
            var deliveredTypes = set.Deliverables[p.Id].Where(d => d.ElementType != null).Select(d => d.ElementType!).ToHashSet();
            // Packages of the same trade in this flat: the trade's one rating cannot tell them apart.
            var sameTrade = mineHere.Where(q => q.Id != p.Id && string.Equals(q.Trade, p.Trade, StringComparison.OrdinalIgnoreCase)).ToList();
            var othersMayBeOpen = sameTrade.Any(q => ScheduleRules.Expected(q.StartOn, q.FinishOn, visit.VisitDate) != ExpectedState.Done);
            // The drawing puts the package's items in certain rooms: only those rooms have this work.
            var itsRooms = byRoom ? lines.Where(l => l.RoomId != null && keys[p.Id].Contains(CheckKeys.Of(l.System, l.Type, l.Unit))).Select(l => l.RoomId).ToHashSet() : [];
            foreach (var place in places.Where(r => itsRooms.Count == 0 || itsRooms.Contains(r)))
            {
                var here = photos.Where(x => !byRoom || x.RoomId == place).Select(x => x.Id).ToList();
                var mine = lines.Where(l => l.RoomId == place && keys[p.Id].Contains(CheckKeys.Of(l.System, l.Type, l.Unit))).ToList();
                var deliverables = mine.Select(l =>
                {
                    var key = CheckKeys.Of(l.System, l.Type, l.Unit);
                    return new ScheduleRules.Deliverable(key, l.Status, l.Seen, l.Planned, l.Unit == "m", there.Contains((l.RoomId, key)));
                }).ToList();
                StageStatus? stage = null;
                Guid? stagePhoto = null;
                if (stageNames.Count > 0)
                {
                    // Several photos: the most advanced one counts. Several stages for one trade: the least advanced one.
                    var placePlanned = plannedRows.Where(e => !byRoom || e.RoomId == place).ToList();
                    var placePhotos = photoPlaces.Where(x => here.Contains(x.Id)).ToList();
                    var perStage = here.Count == 0 ? [] : stageNames.Select(n =>
                    {
                        // The trade's own rating when the model gave one (a stage shared with another trade), else the stage's.
                        var best = here.Select(ph => (Photo: ph, Status: stagesByPhoto.TryGetValue((ph, TradeKey(p.Trade)), out var own) ? own
                                : stagesByPhoto.GetValueOrDefault((ph, n.ToLowerInvariant()), StageStatus.NotVisible)))
                            .OrderByDescending(x => ProgressService.Rank(x.Status)).First();
                        // The drawing settles it, as for the visit's stages, but judged by this package's trade only: a plumbing
                        // package is not done because the radiators of the same stage are all there.
                        return StageFromDrawing.Decide([p.Trade], best.Status, covered, placePlanned, placePhotos, seen) is { Status: StageStatus.Done } ? (best.Photo, Status: StageStatus.Done) : best;
                    }).Where(x => x.Status != StageStatus.NotVisible).ToList();
                    if (perStage.Count > 0)
                    {
                        var least = perStage.OrderBy(x => ProgressService.Rank(x.Status)).First();
                        (stage, stagePhoto) = (least.Status, least.Photo);
                    }
                    else stage = StageStatus.NotVisible;
                }
                // As in the drawing check, cables with loose ends are first fix done; other runs must be fixed.
                // A pipe of unknown kind is the planned one when only one kind is planned here, as in the drawing check.
                string? KindOf(string type, string? system) => system ?? (lines.Where(l => l.RoomId == place && l.Unit == "m" && l.Type == type).Select(l => l.System).Distinct().ToList() is [var only] ? only : null);
                var unfinished = seen.Any(x => here.Contains(x.PhotoId) && InstalledList.IsRun(x.Type) && keys[p.Id].Contains(InstalledList.KeyOf(x.Type, KindOf(x.Type, x.System)))
                    && (x.Installed == InstalledState.Loose || (x.Installed == InstalledState.Started && x.Type != ElementTypes.Cable)));
                var (seenState, note) = sameTrade.Count == 0 ? ScheduleRules.Seen(here.Count > 0, deliverables, stage)
                    : ScheduleRules.SeenSharingTrade(here.Count > 0, deliverables, stage, expected, unfinished, othersMayBeOpen);
                var (result, days) = ScheduleRules.Judge(expected, seenState, p.StartOn, p.FinishOn, visit.VisitDate);

                var row = free.FirstOrDefault(r => r.RoomId == place && (r.PackageId == p.Id || packageKeyOf.GetValueOrDefault(r.PackageId) == p.Key));
                if (row is null)
                    db.PackageChecks.Add(row = new PackageCheck { Id = Guid.CreateVersion7(), ProjectId = visit.ProjectId, VisitId = visit.Id, FlatId = flat.Id, RoomId = place });
                else free.Remove(row);
                (row.PackageId, row.Expected, row.Seen, row.Result, row.DaysLate, row.Note) = (p.Id, expected, seenState, result, days, note);
                row.MarkersJson = Json.Serialize(Markers(planned.Where(e => (!byRoom || e.RoomId == place) && keys[p.Id].Contains(CheckKeys.Of(e.System, e.Type, e.Unit))),
                    place is { } rid ? rooms.Single(r => r.Id == rid) : null, flat));

                if (result != ScheduleResult.Late) { Drop(row, "No longer late."); continue; }

                // A circle on the photo only where the model itself located unfinished work of this package. Never from the plan.
                var spot = located.Where(s => here.Contains(s.PhotoId) && (deliveredTypes.Contains(s.Type) || keys[p.Id].Contains(InstalledList.KeyOf(s.Type, s.System))))
                    .OrderByDescending(s => s.Certain).FirstOrDefault();
                var photoId = spot?.PhotoId ?? stagePhoto ?? here[0];
                var placeName = place is { } r2 ? rooms.Single(r => r.Id == r2).Name : null;
                var onePhotoOf = here.Count > 1 ? null : place is null ? "flat" : "room";
                var due = ScheduleDates.Format(expected == ExpectedState.Done ? p.FinishOn : p.StartOn, expected == ExpectedState.Done ? p.FinishPrecision : p.StartPrecision);
                var title = $"Late: {p.Name}";
                var description = (expected == ExpectedState.Done
                        ? $"{p.Name} should be done by {due}: {days} days late."
                        : $"{p.Name} should have started by {due}: {days} days late.")
                    + $" Seen{(placeName is null ? "" : " in " + placeName)}: {ScheduleRules.Words(seenState)}. {note}"
                    + (spot is null ? "" : $" Unfinished on the photo: {spot.What}.");
                if (row.FindingId is { } fid && findings.TryGetValue(fid, out var f) && f.DroppedReason is null)
                {
                    (f.Title, f.Description, f.WorkPackageId) = (title, Cut(description, 2000), p.Id);
                    if (f.Decision == FindingDecision.Pending) Place(f, photoId, spot, jobOf, onePhotoOf);
                    continue;
                }
                f = new Finding
                {
                    Id = Guid.CreateVersion7(), ProjectId = visit.ProjectId, VisitId = visit.Id, Kind = FindingKind.Overdue, WorkPackageId = p.Id,
                    SortOrder = order++, Title = title, Description = Cut(description, 2000), Urgency = Urgency.Soon, CreatedAt = now, SecondReviewedAt = now,
                    Question = expected == ExpectedState.Done ? $"Is {p.Name.ToLowerInvariant()} really unfinished here, or was it not visible on the photos?" : null,
                };
                Place(f, photoId, spot, jobOf, onePhotoOf);
                db.Findings.Add(f);
                row.FindingId = f.Id;
            }
        }
        foreach (var r in free) Drop(r, "The package is not checked here any more.");
        db.PackageChecks.RemoveRange(free);
    }

    private static void Place(Finding f, Guid photoId, SeenElement? spot, Dictionary<Guid, Guid> jobOf, string? onePhotoOf)
    {
        f.PhotoId = photoId;
        f.AiJobId = jobOf.GetValueOrDefault(photoId);
        f.NoCircle = spot is null;
        (f.Cx, f.Cy, f.Rx, f.Ry) = spot is null ? (0, 0, 0, 0) : (spot.Cx, spot.Cy, spot.Rx, spot.Ry);
        f.CircleCut = spot is { CircleCut: true };
        // With a circle, the finding points at something the AI may not be sure about itself.
        FindingGroups.Set(f, spot is { Certain: false } ? FindingGroups.AiNotSure : null, onePhotoOf);
    }

    private static string Cut(string s, int max) => s.Length <= max ? s : s[..max];

    /// <summary>Where the expected work is: each planned device, the middle of each planned run; without any, the room's or flat's label.</summary>
    public static List<double[]> Markers(IEnumerable<ExpectedElement> elements, Room? room, Flat flat)
    {
        var points = new List<double[]>();
        foreach (var e in elements)
        {
            using var g = JsonDocument.Parse(e.GeometryJson);
            if (g.RootElement.TryGetProperty("points", out var pts))
            {
                var xs = pts.EnumerateArray().Select(x => x.GetDouble()).ToList();
                for (var i = 0; i + 1 < xs.Count; i += 2) points.Add([Math.Round(xs[i], 4), Math.Round(xs[i + 1], 4)]);
            }
            if (g.RootElement.TryGetProperty("lines", out var ls))
                foreach (var line in ls.EnumerateArray())
                {
                    var xs = line.EnumerateArray().Select(x => x.GetDouble()).ToList();
                    if (xs.Count < 4) continue;
                    var mid = xs.Count / 4 * 2;   // a vertex in the middle of the run
                    points.Add([Math.Round(xs[mid], 4), Math.Round(xs[mid + 1], 4)]);
                }
        }
        if (points.Count > 0) return [.. points.Take(50)];
        if (room is not null) return [[room.LabelX, room.LabelY]];
        return flat.LabelX is { } x && flat.LabelY is { } y ? [[x, y]] : [];
    }

    /// <summary>Trade → the project's stages whose status tells about it, by the configured Ai:StageMapping, as the checks use it.</summary>
    public async Task<Dictionary<string, List<string>>> StagesByTradeAsync(Guid projectId, CancellationToken ct)
    {
        var names = (await db.Stages.AsNoTracking().Where(s => s.ProjectId == projectId).OrderBy(s => s.SortOrder).Select(s => s.Name).ToListAsync(ct));
        return Trades.All.ToDictionary(t => t.Code, t =>
        {
            var mapped = Trades.StagesOf(t.Code, ai.Value.StageMapping);
            return names.Where(n => mapped.Contains(n, StringComparer.OrdinalIgnoreCase)).ToList();
        });
    }

    private static string TradeKey(string trade) => "trade:" + trade.ToLowerInvariant();

    /// <summary>Each photo's stage statuses, from its latest successful analysis: (photo, lower-case stage name) → status,
    /// and (photo, "trade:" + trade) → status for trades the model rated one by one.</summary>
    private async Task<Dictionary<(Guid, string), StageStatus>> StagesByPhotoAsync(Guid visitId, List<Guid> photoIds, CancellationToken ct)
    {
        var jobs = await db.AiJobs.AsNoTracking()
            .Where(j => j.VisitId == visitId && j.Kind == AiJobKind.PhotoAnalysis && j.Status == AiJobStatus.Succeeded && j.PhotoId != null && photoIds.Contains(j.PhotoId.Value))
            .OrderByDescending(j => j.Attempt).ToListAsync(ct);
        var result = new Dictionary<(Guid, string), StageStatus>();
        foreach (var job in jobs.GroupBy(j => j.PhotoId!.Value).Select(g => g.First()))
        {
            var r = Json.Deserialize<PhotoAnalysisResult>(job.ResultJson!)!;
            foreach (var s in r.Stages) result[(job.PhotoId!.Value, s.Stage.ToLowerInvariant())] = s.Status;
            foreach (var (trade, status) in r.Trades ?? new Dictionary<string, StageStatus>()) result[(job.PhotoId!.Value, TradeKey(trade))] = status;
        }
        return result;
    }
}
