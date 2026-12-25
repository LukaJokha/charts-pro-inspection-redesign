using Inspection.Api.Ai;
using Inspection.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace Inspection.Api.Reports;

/// <summary>
/// Builds a <see cref="ReportDocument"/> from the live rows of a draft visit. The same document is shown to the
/// employee during review and frozen as the snapshot at submission, so both see the same comparison.
/// </summary>
public sealed class ReportBuilder(AppDbContext db, IVisionAnalyzer analyzer, InstalledList installed, ScheduleService schedule)
{
    public const string FirstInspectionMessage = "First inspection of this flat";

    /// <summary>Comparison base: latest submitted visit of the same flat before this visit's date. Drafts never count.</summary>
    public Task<Visit?> FindBaseAsync(Visit visit, CancellationToken ct) =>
        db.Visits.AsNoTracking()
            .Where(v => v.FlatId == visit.FlatId && v.Status == ReportStatus.Submitted
                        && (v.VisitDate < visit.VisitDate || (v.VisitDate == visit.VisitDate && v.Number < visit.Number)))
            .OrderByDescending(v => v.VisitDate).ThenByDescending(v => v.Number)
            .FirstOrDefaultAsync(ct);

    public static ReportDocument? ParseSnapshot(string? json) => json is null ? null : Json.Deserialize<ReportDocument>(json);

    public static bool IsTerminal(PhotoStatus s) =>
        s is PhotoStatus.Done or PhotoStatus.NoIssuesFound or PhotoStatus.Failed or PhotoStatus.Dismissed;

    public async Task<ReportDocument> BuildAsync(Visit visit, CancellationToken ct)
    {
        var project = await db.Projects.AsNoTracking().SingleAsync(p => p.Id == visit.ProjectId, ct);
        var flat = await db.Flats.AsNoTracking().Include(f => f.Floor).SingleAsync(f => f.Id == visit.FlatId, ct);
        var photos = await db.Photos.AsNoTracking().Where(p => p.VisitId == visit.Id)
            .OrderBy(p => p.CapturedAt).ThenBy(p => p.UploadedAt).ToListAsync(ct);
        var findings = await db.Findings.AsNoTracking().Where(f => f.VisitId == visit.Id)
            .OrderBy(f => f.CreatedAt).ThenBy(f => f.SortOrder).ToListAsync(ct);
        var stages = await db.Stages.AsNoTracking().Where(s => s.ProjectId == visit.ProjectId)
            .OrderBy(s => s.SortOrder).ToListAsync(ct);
        var estimates = await db.StageEstimates.AsNoTracking().Where(e => e.VisitId == visit.Id).ToListAsync(ct);
        var providers = await db.AiJobs.AsNoTracking()
            .Where(j => j.VisitId == visit.Id && j.Status == AiJobStatus.Succeeded && j.Provider != null)
            .Select(j => j.Provider!).Distinct().ToListAsync(ct);

        var rooms = await db.Rooms.AsNoTracking().Where(r => r.FlatId == flat.Id).ToDictionaryAsync(r => r.Id, ct);
        NamedRef? Room(Guid? id) => id is { } r && rooms.TryGetValue(r, out var room) ? new(room.Id, room.Name) : null;
        var revision = await db.Drawings.AsNoTracking().Where(d => d.Id == visit.DrawingId).Select(d => (int?)d.Revision).SingleOrDefaultAsync(ct);

        var userIds = photos.Select(p => p.UploadedById)
            .Concat(findings.Where(f => f.DecidedById != null).Select(f => f.DecidedById!.Value))
            .Concat(visit.SubmittedById is { } s ? [s] : [])
            .Distinct().ToList();
        var names = await db.Users.AsNoTracking().Where(u => userIds.Contains(u.Id))
            .ToDictionaryAsync(u => u.Id, u => u.DisplayName, ct);
        PersonRef Person(Guid id) => new(id, names.GetValueOrDefault(id, "Unknown user"));

        var baseVisit = await FindBaseAsync(visit, ct);
        var baseDoc = ParseSnapshot(baseVisit?.SnapshotJson);
        var scheduleSection = await ScheduleAsync(visit, flat, baseVisit, baseDoc, findings, ct);
        var checkOf = (await db.ElementChecks.AsNoTracking().Where(c => c.VisitId == visit.Id && c.FindingId != null).ToListAsync(ct)).ToDictionary(c => c.FindingId!.Value);
        var spotsOf = (await db.Findings.IgnoreQueryFilters().AsNoTracking().Where(f => f.VisitId == visit.Id && f.MergedIntoId != null && !f.NoCircle).ToListAsync(ct))
            .OrderBy(f => photos.FindIndex(p => p.Id == f.PhotoId)).ThenBy(f => f.SortOrder)
            .ToLookup(f => f.MergedIntoId!.Value, f => new FindingSpot(f.PhotoId, new EllipseDto(f.Cx, f.Cy, f.Rx, f.Ry)));
        var lateOf = scheduleSection?.Report.Items.Where(i => i.FindingId is not null).ToDictionary(i => i.FindingId!.Value) ?? [];

        // ----- progress -----
        var ready = photos.Count > 0 && photos.All(p => IsTerminal(p.Status))
                    && photos.Any(p => p.Status is PhotoStatus.Done or PhotoStatus.NoIssuesFound);
        ProgressResult? progress = null;
        if (ready)
        {
            var carry = baseDoc is null
                ? null
                : new CarrySource(baseDoc.VisitDate, baseDoc.Progress.Stages.ToDictionary(s => s.StageId, s => s.Status));
            progress = scheduleSection is null
                ? ProgressService.Calculate(
                    stages.Select(s => new StageInput(s.Id, s.Name, s.SortOrder)).ToList(),
                    estimates.ToDictionary(e => e.StageId, e => new AiStage(e.Status, e.Reason, e.PhotoId)),
                    carry)
                // With a schedule, progress is counted over the work packages of the flat (key = the same package in every revision).
                : ProgressService.Calculate(
                    scheduleSection.Packages.Select((p, i) => new StageInput(p.Key, p.Name, i + 1)).ToList(),
                    scheduleSection.Packages.ToDictionary(p => p.Key, p => new AiStage(p.Seen, p.Note, null)),
                    carry);
        }
        var progressStages = scheduleSection is null ? stages.Select(s => (s.Id, s.Name, s.SortOrder)).ToList()
            : scheduleSection.Packages.Select((p, i) => (p.Key, p.Name, i + 1)).ToList();
        var reportProgress = progress is null
            ? new ReportProgress(false, null, progressStages.Count, 0, 0,
                progressStages.Select(s => new ReportStage(s.Item1, s.Item2, s.Item3, null, StageStatus.NotVisible, null, null, "Waiting for analysis", null)).ToList())
            : new ReportProgress(true, progress.Percent, progress.Stages.Count, progress.DoneCount, progress.InProgressCount,
                progress.Stages.Select(r => new ReportStage(r.StageId, r.Name, r.SortOrder, r.AiStatus, r.Status, r.Reason, r.PhotoId, r.Label, r.CarriedFromDate)).ToList());

        // ----- comparison -----
        var notices = await db.Visits.AsNoTracking()
            .Where(v => v.FlatId == visit.FlatId && v.Status == ReportStatus.Draft && v.VisitDate < visit.VisitDate
                        && (baseVisit == null || v.VisitDate > baseVisit.VisitDate))
            .OrderBy(v => v.VisitDate)
            .Select(v => v.VisitDate)
            .ToListAsync(ct);
        var noticeTexts = notices.Select(d => $"Visit of {d:yyyy-MM-dd} not submitted yet").ToList();

        ReportComparison comparison;
        if (baseVisit is null || baseDoc is null)
        {
            comparison = new ReportComparison("FirstInspection", FirstInspectionMessage, null, null, noticeTexts,
                null, progress?.Percent, null, [], [], []);
        }
        else
        {
            var baseStatuses = baseDoc.Progress.Stages.ToDictionary(s => s.StageId, s => s.Status);
            var doneSince = progress?.Stages
                .Where(r => r.Status == StageStatus.Done && baseStatuses.GetValueOrDefault(r.StageId, StageStatus.NotStarted) != StageStatus.Done)
                .Select(r => r.Name).ToList() ?? [];
            var remaining = progress?.Stages.Where(r => r.Status != StageStatus.Done).Select(r => r.Name).ToList() ?? [];

            var items = new List<ReportComparisonItem>();
            var current = visit.ComparisonState == ComparisonState.Done && visit.ComparisonBaseVisitId == baseVisit.Id;
            if (current)
            {
                var rows = await db.ComparisonItems.AsNoTracking().Where(c => c.VisitId == visit.Id).ToListAsync(ct);
                // Submitted findings never change, so they can be read from the rows of whichever visit saw them last.
                var prevIds = rows.Where(r => r.PreviousFindingId != null).Select(r => r.PreviousFindingId!.Value).ToList();
                var prevById = await db.Findings.AsNoTracking().Where(f => prevIds.Contains(f.Id))
                    .Join(db.Visits, f => f.VisitId, v => v.Id, (f, v) => new { f, v.VisitDate }).ToDictionaryAsync(x => x.f.Id, ct);
                var defectIds = prevById.Values.Where(x => x.f.DefectId != null).Select(x => x.f.DefectId!.Value).ToList();
                var defects = await db.Defects.AsNoTracking().Where(d => defectIds.Contains(d.Id)).ToDictionaryAsync(d => d.Id, ct);
                var curById = findings.ToDictionary(f => f.Id);
                foreach (var row in rows.OrderBy(r => ChangeOrder(r.Change)))
                {
                    var prev = row.PreviousFindingId is { } p && prevById.TryGetValue(p, out var pf)
                        ? new ComparedSide(pf.f.Id, pf.f.PhotoId, pf.f.Title, pf.f.Description, new EllipseDto(pf.f.Cx, pf.f.Cy, pf.f.Rx, pf.f.Ry), pf.f.Uncertain, pf.f.Decision, pf.VisitDate) : null;
                    var defect = row.PreviousFindingId is { } q && prevById.GetValueOrDefault(q)?.f.DefectId is { } did ? defects.GetValueOrDefault(did) : null;
                    var cur = row.CurrentFindingId is { } c && curById.TryGetValue(c, out var cf)
                        ? new ComparedSide(cf.Id, cf.PhotoId, cf.Title, cf.Description, new EllipseDto(cf.Cx, cf.Cy, cf.Rx, cf.Ry), cf.Uncertain, cf.Decision, visit.VisitDate) : null;
                    var group = cur is not null ? curById[cur.FindingId].Group : prev is not null ? prevById[prev.FindingId].f.Group : (FindingGroup?)null;
                    items.Add(new ReportComparisonItem(row.Change, prev, cur, row.Note, defect?.Id, defect?.OpenedOn, defect?.Status == DefectStatus.Closed, group));
                }
            }

            var (kind, message) = current
                ? ("Compared", (string?)$"Compared with the visit of {baseVisit.VisitDate:yyyy-MM-dd}")
                : visit.ComparisonState == ComparisonState.Failed
                    ? ("Failed", $"Comparison with the visit of {baseVisit.VisitDate:yyyy-MM-dd} failed; retry it.")
                    : ("Pending", $"Comparing with the visit of {baseVisit.VisitDate:yyyy-MM-dd}…");
            comparison = new ReportComparison(kind, message, baseVisit.Id, baseVisit.VisitDate, noticeTexts,
                baseVisit.ProgressPercent, progress?.Percent,
                progress is null || baseVisit.ProgressPercent is null ? null : progress.Percent - baseVisit.ProgressPercent.Value,
                doneSince, remaining, items, baseVisit.Number);
        }

        var demo = providers.Count == 0 ? analyzer.IsDemo : providers.Contains("demo");
        var ai = new ReportAi(
            providers.Count == 0 ? analyzer.Provider : string.Join(", ", providers),
            demo,
            demo ? "DEMO AI: fixed results for the test fixture photos. No AI model looked at these photos."
                 : "Drafted by AI from the photos; approved or rejected by the employee.");

        var drawingCheck = revision is null ? null : await DrawingCheckAsync(visit, flat, revision.Value, photos, findings, baseVisit, baseDoc, ct);
        var installedList = ready ? await installed.BuildAsync(visit, baseVisit, baseDoc, ct) : null;

        return new ReportDocument(
            SchemaVersion: 1,
            VisitId: visit.Id,
            Status: visit.Status,
            Project: new NamedRef(project.Id, project.Name),
            Floor: new NamedRef(flat.Floor!.Id, flat.Floor.Name),
            Flat: new NamedRef(flat.Id, flat.Name),
            VisitDate: visit.VisitDate,
            TimeZone: project.TimeZone,
            SubmittedBy: visit.SubmittedById is { } sb ? Person(sb) : null,
            SubmittedAt: visit.SubmittedAt,
            Photos: photos.Select(p => new ReportPhoto(p.Id, p.GoProFileName, p.CapturedAt, p.CaptureTimeSource, p.CameraModel,
                p.CameraSerial, p.Sha256, p.SizeBytes, p.Width, p.Height, p.PreviewWidth, p.PreviewHeight, p.Status,
                p.StatusReason, Person(p.UploadedById), p.UploadedAt, Room(p.RoomId))).ToList(),
            Findings: InGroups(findings.Select(f =>
            {
                var late = lateOf.GetValueOrDefault(f.Id);
                var check = checkOf.GetValueOrDefault(f.Id);
                var room = late is not null ? late.Room : check is not null ? Room(check.RoomId) : Room(photos.FirstOrDefault(p => p.Id == f.PhotoId)?.RoomId);
                return new ReportFinding(f.Id, f.PhotoId, f.Title, f.Description,
                    f.NoCircle ? null : new EllipseDto(f.Cx, f.Cy, f.Rx, f.Ry), f.Uncertain, f.Decision, f.DecisionComment,
                    f.DecidedById is { } d ? Person(d) : null, f.DecidedAt, f.DecidedInBulk, f.Urgency, f.Question, f.Kind,
                    f.WorkPackageId is { } wp ? scheduleSection?.NameOf.GetValueOrDefault(wp) : null,
                    f.Group, f.UncertainReason, room, late?.DueLabel, late?.DaysLate, check?.Id,
                    spotsOf[f.Id].ToList() is { Count: > 0 } spots ? spots : null);
            }), rooms, photos),
            Progress: reportProgress,
            Comparison: comparison,
            Ai: ai,
            VisitNumber: visit.Number,
            DrawingRevision: revision,
            DrawingCheck: drawingCheck,
            Installed: installedList,
            Schedule: scheduleSection?.Report);
    }

    /// <summary>
    /// The order every list shows: Issues, Deadlines, Uncertain. Issues room by room and photo by photo, what is missing in a
    /// room after its photos; Deadlines the latest work first.
    /// </summary>
    private static List<ReportFinding> InGroups(IEnumerable<ReportFinding> findings, Dictionary<Guid, Room> rooms, List<Photo> photos) => findings
        .OrderBy(f => f.Group)
        .ThenByDescending(f => f.Group == FindingGroup.Deadline ? f.DaysLate ?? 0 : 0)
        .ThenBy(f => f.Room is { } r ? rooms[r.Id].SortOrder : int.MaxValue)
        .ThenBy(f => f.Kind switch { FindingKind.Ai => 0, FindingKind.Missing => 1, _ => 2 })
        .ThenBy(f => f.Kind == FindingKind.Missing ? 0 : photos.FindIndex(p => p.Id == f.PhotoId))
        .ThenBy(f => f.Kind == FindingKind.Missing ? f.Title : "", StringComparer.Ordinal).ToList();   // equal ones stay in the order they were made

    private async Task<ReportDrawingCheck?> DrawingCheckAsync(Visit visit, Flat flat, int revision, List<Photo> photos, List<Finding> findings,
        Visit? baseVisit, ReportDocument? baseDoc, CancellationToken ct)
    {
        var rows = await db.ElementChecks.AsNoTracking().Where(c => c.VisitId == visit.Id).ToListAsync(ct);
        if (rows.Count == 0) return null;
        var rooms = await db.Rooms.AsNoTracking().Where(r => r.FlatId == flat.Id).ToListAsync(ct);
        var roomName = rooms.ToDictionary(r => r.Id, r => r.Name);
        var before = baseDoc?.DrawingCheck?.Items.ToDictionary(i => (i.Room?.Id, i.Key)) ?? [];
        var groupOf = findings.ToDictionary(f => f.Id, f => f.Group);
        var items = rows.Select(c =>
        {
            var key = CheckKeys.Of(c.System, c.Type, c.Unit);
            var present = c.Status == CheckStatus.Present || (c.Status == CheckStatus.Missing && c.Decision == FindingDecision.Rejected);
            var missing = c.Status == CheckStatus.Missing && !present;
            string? change = null;
            FindingGroup? group = c.FindingId is { } fid && groupOf.TryGetValue(fid, out var g) ? g : null;
            if (before.GetValueOrDefault((c.RoomId, key)) is { Status: CheckStatus.Missing, Present: false } old)
            {
                change = present ? "InstalledSince" : missing ? "StillMissing" : c.Status is CheckStatus.NotChecked or CheckStatus.Unclear ? "NotCheckedNow" : null;
                // Without a finding in this report it keeps the group it had. Reports from before Missing items were findings only say whether there were few photos.
                if (change is not null) group ??= old.Group ?? (old.FewPhotos ? FindingGroup.Uncertain : FindingGroup.Issue);
            }
            else if (missing && baseDoc?.DrawingCheck is not null) change = "NewlyMissing";
            return new ReportCheck(c.Id, key, c.RoomId is { } r ? new NamedRef(r, roomName.GetValueOrDefault(r, "Room")) : null, c.System, c.Type,
                CheckKeys.Label(c.System, c.Type, c.Unit), c.Unit, c.Planned, c.Seen, c.Status, c.Source, c.Decision, present, c.Comment, c.FewPhotos, c.PhotoId, change, c.FindingId, group);
        }).OrderBy(i => i.Room?.Name ?? "").ThenBy(i => i.Status switch { CheckStatus.Missing => 0, CheckStatus.Unclear => 1, CheckStatus.Present => 2, CheckStatus.NotChecked => 3, _ => 4 })
            .ThenBy(i => i.Label).ToList();

        // Seen but not planned anywhere in this flat.
        var planned = rows.Select(c => CheckKeys.Of(c.System, c.Type, c.Unit)).ToHashSet();
        var usable = photos.Where(p => p.Status is PhotoStatus.Done or PhotoStatus.NoIssuesFound).Select(p => p.Id).ToHashSet();
        var extra = (await db.SeenElements.AsNoTracking().Where(s => s.VisitId == visit.Id && s.Installed == InstalledState.Installed).ToListAsync(ct))
            .Where(s => usable.Contains(s.PhotoId) && CheckKeys.IsCompared(s.Type))
            .Select(s => (Seen: s, Run: s.Type is "Pipe" or "Duct" or "Cable"))
            // A pipe of an unknown system may well be a planned one.
            .Where(x => x.Run ? x.Seen.System is { } sys && !planned.Contains($"{sys}|{x.Seen.Type}") : !planned.Contains($"|{x.Seen.Type}"))
            .GroupBy(x => CheckKeys.Label(x.Seen.System ?? "", x.Seen.Type, x.Run ? "m" : "pcs"))
            .Select(g => new SeenNotPlanned(g.Key, g.First().Run ? 1 : g.GroupBy(x => x.Seen.SameAsId ?? x.Seen.Id).Sum(d => d.Max(x => x.Seen.Count)), g.First().Seen.PhotoId))
            .OrderBy(x => x.Label).ToList();

        var elements = await db.ExpectedElements.AsNoTracking().Where(e => e.DrawingId == visit.DrawingId && e.FlatId == flat.Id).ToListAsync(ct);
        var plan = DrawingImport.Plans.OfFlat(flat.Floor!, flat, rooms.Where(r => r.ArchivedAt is null), elements.Where(e => CheckKeys.IsCompared(e.Type)));

        // Where missing things should be, on the photos: only for what is still missing, on photos still in the report.
        var placed = new List<ReportPlacedMark>();
        if (await Jobs.Placements.LatestAsync(db, visit.Id, ct) is { } store)
        {
            var open = items.Where(i => i.Status == CheckStatus.Missing && !i.Present).ToDictionary(i => (i.Room?.Id, i.Key), i => i.Id);
            var shown = photos.Where(p => p.Status != PhotoStatus.Dismissed).Select(p => p.Id).ToHashSet();
            placed.AddRange(store.Marks.Where(m => shown.Contains(m.PhotoId) && open.ContainsKey((m.RoomId, m.Key)))
                .Select(m => new ReportPlacedMark(open[(m.RoomId, m.Key)], m.PhotoId, m.Label, m.Ellipse, m.Note, m.Likely)));
        }
        var placing = await Jobs.Placements.PendingAsync(db, visit.Id, ct);
        return new(revision, items, extra, plan, baseDoc?.DrawingCheck is null ? null : baseVisit!.VisitDate, placed, placing);
    }

    private sealed record PackageProgress(Guid Key, string Name, StageStatus Seen, string Note);
    private sealed record ScheduleParts(ReportSchedule Report, List<PackageProgress> Packages, Dictionary<Guid, string> NameOf);

    /// <summary>The visit's package checks with what changed since the base visit, and each package's state for the whole flat.</summary>
    private async Task<ScheduleParts?> ScheduleAsync(Visit visit, Flat flat, Visit? baseVisit, ReportDocument? baseDoc, List<Finding> findings, CancellationToken ct)
    {
        if (visit.ScheduleRevisionId is not { } revisionId) return null;
        var revision = await db.ScheduleRevisions.AsNoTracking().SingleAsync(r => r.Id == revisionId, ct);
        var set = await schedule.LoadAsync(revisionId, ct);
        var work = await WorkInFlats.LoadAsync(db, schedule, set, visit.DrawingId, ct);
        var mine = set.Packages.Where(p => work.Has(p, flat)).ToList();
        var rows = await db.PackageChecks.AsNoTracking().Where(c => c.VisitId == visit.Id).ToListAsync(ct);
        var rooms = await db.Rooms.AsNoTracking().Where(r => r.FlatId == flat.Id).ToDictionaryAsync(r => r.Id, ct);

        // The base visit's checks, by package key and room. Submitted rows never change.
        var before = new Dictionary<(Guid, Guid?), (PackageCheck Row, WorkPackage Package)>();
        if (baseVisit?.ScheduleRevisionId is not null)
            foreach (var x in await db.PackageChecks.AsNoTracking().Where(c => c.VisitId == baseVisit.Id)
                         .Join(db.WorkPackages, c => c.PackageId, p => p.Id, (c, p) => new { c, p }).ToListAsync(ct))
                before[(x.p.Key, x.c.RoomId)] = (x.c, x.p);

        var groupOf = findings.ToDictionary(f => f.Id, f => f.Group);
        var findingBefore = baseDoc?.Findings.ToDictionary(f => f.Id) ?? [];
        var byId = set.Packages.ToDictionary(p => p.Id);
        var items = new List<ReportPackageCheck>();
        foreach (var r in rows.Where(r => byId.ContainsKey(r.PackageId)).OrderBy(r => byId[r.PackageId].SortOrder).ThenBy(r => r.RoomId is { } x && rooms.TryGetValue(x, out var room) ? room.SortOrder : 0))
        {
            var p = byId[r.PackageId];
            string? change = null;
            int? doneLate = null;
            FindingGroup? group = r.FindingId is { } fid && groupOf.TryGetValue(fid, out var g) ? g : null;
            var hadOne = before.TryGetValue((p.Key, r.RoomId), out var old);
            var found = hadOne && old.Row.FindingId is { } was ? findingBefore.GetValueOrDefault(was) : null;
            // What a person rejected then was not late then.
            if (hadOne && old.Row.Result == ScheduleResult.Late && found?.Decision != FindingDecision.Rejected)
            {
                var finishing = old.Row.Expected == ExpectedState.Done;
                if (r.Result == ScheduleResult.Late) change = "StillLate";
                else if (r.Result == ScheduleResult.NotChecked) change = "NotCheckedNow";
                else if (r.Seen == SeenState.Done || (!finishing && r.Seen == SeenState.InProgress))
                {
                    change = finishing ? "DoneLate" : "StartedLate";
                    doneLate = visit.VisitDate.DayNumber - (finishing ? old.Package.FinishOn : old.Package.StartOn).DayNumber;
                }
                else change = "DateMoved";   // no further than it was, but the schedule gives it more time now
                group ??= found is null ? FindingGroup.Deadline : FindingGroups.Of(found);
            }
            else if (baseVisit?.ScheduleRevisionId is not null && r.Result == ScheduleResult.Late) change = "NewlyLate";
            var dueDone = r.Expected != ExpectedState.InProgress;
            items.Add(new ReportPackageCheck(r.Id, p.Key, p.Name, p.Trade, r.RoomId is { } rid && rooms.TryGetValue(rid, out var rm) ? new NamedRef(rm.Id, rm.Name) : null,
                ScheduleDates.Format(p.StartOn, p.StartPrecision), ScheduleDates.Format(p.FinishOn, p.FinishPrecision),
                dueDone ? ScheduleDates.Format(p.FinishOn, p.FinishPrecision) : ScheduleDates.Format(p.StartOn, p.StartPrecision),
                r.Expected, r.Seen, r.Result, r.DaysLate, r.Note, r.FindingId, Json.Deserialize<List<double[]>>(r.MarkersJson) ?? [], change, doneLate, group));
        }

        var plan = visit.DrawingId is null || flat.Floor is null ? null
            : DrawingImport.Plans.OfFlat(flat.Floor, flat, rooms.Values.Where(r => r.ArchivedAt is null),
                (await db.ExpectedElements.AsNoTracking().Where(e => e.DrawingId == visit.DrawingId && e.FlatId == flat.Id).ToListAsync(ct)).Where(e => CheckKeys.IsCompared(e.Type)));
        var last = await LastSeen.LoadAsync(db, [flat.Id], visit, ct);
        var packages = mine.Select(p =>
        {
            var places = rows.Where(r => r.PackageId == p.Id).ToList();
            // A room nobody checked now is as it was last seen. When none was checked, the package's last progress is carried instead.
            var carried = places.All(r => r.Seen == SeenState.NotChecked) ? []
                : places.Where(r => r.Seen == SeenState.NotChecked).Select(r => (Row: r, Last: last.Of(flat.Id, p.Key, r.RoomId))).Where(x => x.Last is not null).ToDictionary(x => x.Row.Id, x => x.Last!);
            var seen = ScheduleRules.Combine(places.Select(r => carried.TryGetValue(r.Id, out var was) ? was.Seen : r.Seen));
            var status = seen switch { SeenState.Done => StageStatus.Done, SeenState.InProgress => StageStatus.InProgress, SeenState.NotStarted => StageStatus.NotStarted, _ => StageStatus.NotVisible };
            var notes = places.Select(r => carried.TryGetValue(r.Id, out var was)
                ? $"{(r.RoomId is { } id && rooms.TryGetValue(id, out var room) ? room.Name : "The rest")} was not checked now: {ScheduleRules.Words(was.Seen)} on {was.VisitDate:yyyy-MM-dd}." : r.Note);
            return new PackageProgress(p.Key, p.Name, status, string.Join(" ", notes.Distinct()));
        }).ToList();
        return new(new ReportSchedule(revision.Number, items, plan, baseVisit?.ScheduleRevisionId is null ? null : baseVisit.VisitDate), packages,
            set.Packages.ToDictionary(p => p.Id, p => p.Name));
    }

    private static int ChangeOrder(ComparisonChange c) => c switch
    {
        ComparisonChange.New => 0,
        ComparisonChange.Worse => 1,
        ComparisonChange.Unchanged => 2,
        ComparisonChange.Better => 3,
        ComparisonChange.StillVisible => 3,
        ComparisonChange.Gone => 4,
        _ => 5,
    };
}
