using Inspection.Api.Data;
using Inspection.Drawings;
using Microsoft.EntityFrameworkCore;

namespace Inspection.Api.Reports;

/// <summary>How planned work is grouped for the comparison: pipes and cables per system, devices by type alone.</summary>
public static class CheckKeys
{
    /// <summary>"heating|Pipe" or "|Radiator". A photo shows that a thing is a radiator, not always what it hangs on.</summary>
    public static string Of(string system, string type, string unit) => unit == "m" ? $"{system}|{type}" : $"|{type}";

    public static bool IsCompared(string type) => type is not (ElementTypes.Fittings or ElementTypes.Other);

    public static string Label(string system, string type, string unit) => unit == "m"
        ? $"{BuildingSystems.Find(system)?.Name ?? system} {ElementTypes.Label(type).ToLowerInvariant()}"
        : ElementTypes.Label(type);
}

/// <summary>
/// Compares the published drawing with what the AI saw. Plain rules on the server; the AI is never told what is planned.
/// Every Missing becomes a finding that a person approves (really missing) or rejects (it is there, the AI missed it).
/// </summary>
public sealed class ElementChecks(AppDbContext db, ScheduleService schedule, TimeProvider time)
{
    public static HashSet<string> Due(Project project) => [.. Json.Deserialize<List<string>>(project.ChecksDueJson)!];

    public sealed record Planned(Guid? RoomId, string System, string Type, string Unit, double Quantity);
    public sealed record Seen(Guid Id, Guid PhotoId, string Type, string? System, int Count, InstalledState Installed, Guid? SameAsId);
    public sealed record Line(Guid? RoomId, string System, string Type, string Unit, double Planned, int Seen, CheckStatus Status, bool FewPhotos, Guid? PhotoId);

    /// <summary>The rules, without a database.</summary>
    /// <param name="photos">The visit's analysed photos, each with the room it was taken in (null = whole flat).</param>
    public static List<Line> Compare(IReadOnlyList<Planned> planned, IReadOnlyList<(Guid Id, Guid? RoomId)> photos, IReadOnlyList<Seen> seen, IReadOnlySet<string> due)
    {
        // Rooms are compared one by one only when the employee said which room the photos show.
        var byRoom = photos.Any(p => p.RoomId is not null);
        var lines = new List<Line>();
        foreach (var group in planned.Where(p => CheckKeys.IsCompared(p.Type)).GroupBy(p => (Room: byRoom ? p.RoomId : null, Key: CheckKeys.Of(p.System, p.Type, p.Unit))))
        {
            var first = group.First();
            double quantity = Math.Round(group.Sum(p => p.Quantity), 1);
            var here = photos.Where(p => !byRoom || group.Key.Room is null || p.RoomId == group.Key.Room).Select(p => p.Id).ToHashSet();
            var things = seen.Where(s => here.Contains(s.PhotoId) && s.Type == first.Type && s.Installed != InstalledState.Loose).ToList();
            var run = first.Unit == "m";
            int count;
            bool unclear = false;
            if (run)
            {
                // Cables and pipes cannot be counted from photos: seen or not seen. Started ones count, that is first fix.
                var mine = things.Where(s => s.System == first.System).ToList();
                count = mine.Count > 0 ? 1 : 0;
                if (count == 0 && things.Any(s => s.System is null))
                {
                    // "A pipe" when only one kind of pipe is planned here is that pipe; otherwise nobody can tell from the photo.
                    var kinds = planned.Where(p => p.Unit == "m" && p.Type == first.Type && (!byRoom || p.RoomId == group.Key.Room)).Select(p => p.System).Distinct().Count();
                    if (kinds == 1) count = 1; else unclear = true;
                }
                things = mine.Count > 0 ? mine : things;
            }
            else
            {
                things = things.Where(s => s.Installed == InstalledState.Installed).ToList();
                count = things.GroupBy(s => s.SameAsId ?? s.Id).Sum(g => g.Max(s => s.Count));
            }
            var status = !due.Contains(group.Key.Key) ? CheckStatus.NotDue
                : here.Count == 0 ? CheckStatus.NotChecked
                : unclear ? CheckStatus.Unclear
                : count >= (run ? 1 : quantity) ? CheckStatus.Present : CheckStatus.Missing;
            lines.Add(new(group.Key.Room, run ? first.System : "", first.Type, first.Unit, quantity, count, status, here.Count < 2, things.FirstOrDefault()?.PhotoId));
        }
        return lines;
    }

    /// <summary>
    /// Recomputes a draft visit's comparison and its Missing findings. What the employee decided stays, as long as the result
    /// it was about is the same.
    /// </summary>
    public async Task RecomputeAsync(Visit visit, CancellationToken ct)
    {
        var rows = await db.ElementChecks.Where(c => c.VisitId == visit.Id).ToListAsync(ct);
        var findingIds = rows.Where(r => r.FindingId != null).Select(r => r.FindingId!.Value).ToList();
        var findings = await db.Findings.Where(f => findingIds.Contains(f.Id)).ToDictionaryAsync(f => f.Id, ct);
        void Drop(ElementCheck row, string why)
        {
            if (row.FindingId is { } id && findings.TryGetValue(id, out var f)) f.DroppedReason = why;
            row.FindingId = null;
        }
        if (visit.DrawingId is null)
        {
            foreach (var r in rows) Drop(r, "The visit has no drawing.");
            db.ElementChecks.RemoveRange(rows);
            return;
        }
        var project = await db.Projects.AsNoTracking().SingleAsync(p => p.Id == visit.ProjectId, ct);
        var planned = await PlannedAsync(visit.DrawingId.Value, visit.FlatId, ct);
        var photos = (await db.Photos.Where(p => p.VisitId == visit.Id && !p.Outside && (p.Status == PhotoStatus.Done || p.Status == PhotoStatus.NoIssuesFound))
            .OrderBy(p => p.CapturedAt).Select(p => new { p.Id, p.RoomId }).ToListAsync(ct)).Select(p => (p.Id, p.RoomId)).ToList();
        var seen = await db.SeenElements.Where(s => s.VisitId == visit.Id)
            .Select(s => new Seen(s.Id, s.PhotoId, s.Type, s.System, s.Count, s.Installed, s.SameAsId)).ToListAsync(ct);
        var roomName = await db.Rooms.AsNoTracking().Where(r => r.FlatId == visit.FlatId).ToDictionaryAsync(r => r.Id, r => r.Name, ct);
        var jobOf = await db.AnalysisJobsAsync(visit.Id, ct);
        var (now, order) = (time.GetUtcNow(), 2000);

        var free = rows.ToList();
        // Due: what the supervisor switched on, and what the schedule says should be started by the visit date.
        var due = Due(project);
        due.UnionWith(await schedule.DueKeysAsync(visit, ct));
        foreach (var line in Compare(planned, photos, seen, due))
        {
            var row = free.FirstOrDefault(r => r.RoomId == line.RoomId && r.System == line.System && r.Type == line.Type && r.Unit == line.Unit);
            if (row is null) db.ElementChecks.Add(row = new ElementCheck { Id = Guid.CreateVersion7(), ProjectId = visit.ProjectId, VisitId = visit.Id, RoomId = line.RoomId, System = line.System, Type = line.Type, Unit = line.Unit });
            else free.Remove(row);
            if (row.Status != line.Status || row.Seen != line.Seen || Math.Abs(row.Planned - line.Planned) > 0.05)
            {
                // Decided about something else: a new finding asks again. One nobody decided about is only brought up to date.
                if (row.Decision != FindingDecision.Pending) Drop(row, "The comparison with the drawing changed.");
                (row.Decision, row.DecidedById, row.DecidedAt, row.Comment, row.Source) = (FindingDecision.Pending, null, null, null, CheckSource.Ai);
            }
            (row.Planned, row.Seen, row.Status, row.FewPhotos, row.PhotoId) = (line.Planned, line.Seen, line.Status, line.FewPhotos, line.PhotoId);

            if (row.Status != CheckStatus.Missing) { Drop(row, "Not missing any more."); continue; }
            var f = row.FindingId is { } id ? findings.GetValueOrDefault(id) : null;
            if (f is null)
            {
                // A check decided before Missing items were findings brings its decision along.
                f = new Finding
                {
                    Id = Guid.CreateVersion7(), ProjectId = visit.ProjectId, VisitId = visit.Id, Kind = FindingKind.Missing, NoCircle = true,
                    SortOrder = order++, CreatedAt = now, SecondReviewedAt = now, Question = "Is it really missing, or was it not visible on the photos?",
                    Decision = row.Decision, DecidedById = row.DecidedById, DecidedAt = row.DecidedAt, DecisionComment = row.Comment,
                };
                db.Findings.Add(f);
                row.FindingId = f.Id;
                Describe(f, row);
            }
            else if (f.Decision == FindingDecision.Pending) Describe(f, row);
        }
        foreach (var r in free) Drop(r, "Not planned here any more.");
        db.ElementChecks.RemoveRange(free);

        void Describe(Finding f, ElementCheck row)
        {
            var place = row.RoomId is { } room ? roomName.GetValueOrDefault(room, "this room") : "this flat";
            f.Title = $"Missing: {CheckKeys.Label(row.System, row.Type, row.Unit)}";
            f.Description = row.Unit == "m"
                ? FormattableString.Invariant($"The drawing plans {row.Planned:0.#} m in {place}. The photos do not show it.")
                : FormattableString.Invariant($"The drawing plans {row.Planned:0.#} in {place}. The photos show {row.Seen}.");
            f.PhotoId = row.PhotoId ?? photos.First(p => row.RoomId is null || p.RoomId == row.RoomId).Id;
            f.AiJobId = jobOf.GetValueOrDefault(f.PhotoId);
            FindingGroups.Set(f, onePhotoOf: !row.FewPhotos ? null : row.RoomId is null ? "flat" : "room");
        }
    }

    /// <summary>The check says what its finding says. Call after a person decided about a Missing finding.</summary>
    public static void Follow(ElementCheck check, Finding finding) =>
        (check.Decision, check.DecidedById, check.DecidedAt, check.Comment, check.Source) =
        (finding.Decision, finding.DecidedById, finding.DecidedAt, finding.DecisionComment, CheckSource.Employee);

    public Task<List<Planned>> PlannedAsync(Guid drawingId, Guid flatId, CancellationToken ct) =>
        db.ExpectedElements.Where(e => e.DrawingId == drawingId && e.FlatId == flatId)
            .Select(e => new Planned(e.RoomId, e.System, e.Type, e.Unit, e.Quantity)).ToListAsync(ct);

    /// <summary>
    /// After the supervisor changed what to check, or published a drawing or a schedule: the open visits follow, first the
    /// comparison with the drawing, then the one with the schedule, which builds on it. Needs a transaction.
    /// </summary>
    public async Task RecomputeDraftsAsync(IQueryable<Visit> visits, CancellationToken ct)
    {
        foreach (var visit in await visits.Where(v => v.Status == ReportStatus.Draft).OrderBy(v => v.Id).ToListAsync(ct))
        {
            // The job worker may be working on the same visit: one at a time, or a thing would be listed twice.
            if (!await db.LockDraftAsync(visit, ct)) continue;
            await RecomputeAsync(visit, ct);
            await db.SaveChangesAsync(ct);
            await schedule.RecomputeAsync(visit, ct);
            await db.SaveChangesAsync(ct);
        }
    }

    /// <summary>Open visits from before Missing items were findings get them at start-up.</summary>
    public async Task<int> BackfillAsync(CancellationToken ct)
    {
        var old = db.Visits.Where(v => v.Status == ReportStatus.Draft && db.ElementChecks.Any(c => c.VisitId == v.Id && c.Status == CheckStatus.Missing && c.FindingId == null));
        var count = await old.CountAsync(ct);
        if (count == 0) return 0;
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await RecomputeDraftsAsync(old, ct);
        await tx.CommitAsync(ct);
        return count;
    }
}
