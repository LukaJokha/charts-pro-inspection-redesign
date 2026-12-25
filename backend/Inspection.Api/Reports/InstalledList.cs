using Inspection.Api.Data;
using Inspection.Drawings;
using Microsoft.EntityFrameworkCore;

namespace Inspection.Api.Reports;

/// <summary>
/// "What's there": everything the AI listed on the visit's photos, by kind, and what changed since the last submitted
/// visit. Shown in every report, with or without a drawing. Plain rules on the server, no extra AI call.
/// </summary>
public sealed class InstalledList(AppDbContext db)
{
    public sealed record Seen(Guid Id, Guid PhotoId, string Type, string? System, int Count, InstalledState Installed, string What, Guid? SameAsId);

    /// <summary>Pipes, ducts and cables: seen or not, in which state. Devices: how many in each state.</summary>
    public static bool IsRun(string type) => type is ElementTypes.Pipe or ElementTypes.Duct or ElementTypes.Cable;

    /// <summary>"heating|Pipe", "|Pipe" for a pipe whose system the photo does not show, "|Radiator" for devices.</summary>
    public static string KeyOf(string type, string? system) => IsRun(type) ? $"{system ?? ""}|{type}" : $"|{type}";

    public static string LabelOf(string type, string? system) =>
        IsRun(type) && system is not null ? CheckKeys.Label(system, type, "m")
        : IsRun(type) ? $"{ElementTypes.Label(type)}, kind not visible"
        : ElementTypes.Label(type);

    /// <summary>The rules, without a database. Fittings and "other" are left out: too small or too vague to follow.</summary>
    public static List<ReportSeenItem> Summarize(IReadOnlyList<Seen> seen)
    {
        var items = new List<ReportSeenItem>();
        foreach (var g in seen.Where(s => CheckKeys.IsCompared(s.Type) && s.Count > 0).GroupBy(s => KeyOf(s.Type, s.System)))
        {
            var first = g.First();
            ReportSeenState state;
            if (IsRun(first.Type))
                state = new(g.Any(s => s.Installed == InstalledState.Installed) ? 1 : 0, g.Any(s => s.Installed == InstalledState.Started) ? 1 : 0,
                    g.Any(s => s.Installed == InstalledState.Loose) ? 1 : 0);
            else
            {
                // Installed devices were matched across photos by the second look (same id = same device). The others were not,
                // so for them the best photo counts, not the sum, to avoid counting one thing twice.
                int Count(InstalledState st) => st == InstalledState.Installed
                    ? g.Where(s => s.Installed == st).GroupBy(s => s.SameAsId ?? s.Id).Sum(d => d.Max(s => s.Count))
                    : g.Where(s => s.Installed == st).GroupBy(s => s.PhotoId).Select(p => p.Sum(s => s.Count)).DefaultIfEmpty(0).Max();
                state = new(Count(InstalledState.Installed), Count(InstalledState.Started), Count(InstalledState.Loose));
            }
            // The photo and words of the most finished one, so the reader sees the best evidence first.
            var best = g.OrderBy(s => s.Installed).First();
            // A loose or unfinished one next to finished ones is what people look for, so its words are added.
            var worst = g.OrderByDescending(s => s.Installed).First();
            var other = worst.Installed == best.Installed ? null : new ReportSeenOther(worst.Installed, worst.What, worst.PhotoId);
            items.Add(new ReportSeenItem(g.Key, LabelOf(first.Type, first.System), first.Type, IsRun(first.Type), state, best.PhotoId, best.What, null, null, other));
        }
        return [.. items.OrderBy(i => i.Run ? 0 : 1).ThenBy(i => i.Label)];
    }

    /// <summary>Adds what changed since <paramref name="before"/>; things seen then but not now are added at the end.</summary>
    public static List<ReportSeenItem> Compare(IReadOnlyList<ReportSeenItem> now, IReadOnlyList<ReportSeenItem> before)
    {
        var old = before.ToDictionary(i => i.Key);
        // "A pipe" today, when last time showed exactly one kind of pipe that is not seen today, is that pipe.
        var nowKeys = now.Select(i => i.Key).ToHashSet();
        now = [.. now.Select(i =>
        {
            if (!i.Run || !i.Key.StartsWith('|') || old.ContainsKey(i.Key)) return i;
            var match = before.Where(o => o.Run && o.Type == i.Type && !nowKeys.Contains(o.Key)).ToList();
            return match.Count == 1 ? i with { Key = match[0].Key, Label = match[0].Label } : i;
        })];
        var result = now.Select(i => old.TryGetValue(i.Key, out var o)
            ? i with { Before = o.State, Change = ChangeOf(o.State, i.State, i.Run) }
            : i with { Change = SeenChange.New }).ToList();
        var keys = now.Select(i => i.Key).ToHashSet();
        result.AddRange(before.Where(o => !keys.Contains(o.Key))
            .Select(o => o with { State = new(0, 0, 0), Before = o.State, Change = SeenChange.NotSeenNow }));
        return result;
    }

    private static SeenChange ChangeOf(ReportSeenState was, ReportSeenState now, bool run)
    {
        if (was == now) return SeenChange.Same;
        if (run)
        {
            // Further along = a better state was seen: loose → started → installed.
            static int Level(ReportSeenState s) => s.Installed > 0 ? 3 : s.Started > 0 ? 2 : s.Loose > 0 ? 1 : 0;
            var (a, b) = (Level(was), Level(now));
            return b > a || (b == a && now.Loose < was.Loose) ? SeenChange.Progress : b < a ? SeenChange.Less : SeenChange.Same;
        }
        if (now.Installed > was.Installed) return SeenChange.Progress;
        if (now.Installed < was.Installed) return SeenChange.Less;
        return now.Started > was.Started || now.Loose < was.Loose ? SeenChange.Progress : SeenChange.Less;
    }

    /// <summary>The list for a visit: analysed photos from inside the flat only.</summary>
    public async Task<List<ReportSeenItem>> OfVisitAsync(Guid visitId, CancellationToken ct)
    {
        var photos = db.Photos.Where(p => p.VisitId == visitId && !p.Outside && (p.Status == PhotoStatus.Done || p.Status == PhotoStatus.NoIssuesFound)).Select(p => p.Id);
        var seen = await db.SeenElements.AsNoTracking().Where(s => s.VisitId == visitId && photos.Contains(s.PhotoId))
            .Select(s => new Seen(s.Id, s.PhotoId, s.Type, s.System, s.Count, s.Installed, s.What, s.SameAsId)).ToListAsync(ct);
        return Summarize(seen);
    }

    public async Task<ReportInstalled> BuildAsync(Visit visit, Visit? baseVisit, ReportDocument? baseDoc, CancellationToken ct)
    {
        var now = await OfVisitAsync(visit.Id, ct);
        if (baseVisit is null) return new(now, null);
        // The earlier report kept its own list; reports from before this list existed are worked out from the same rows.
        var before = baseDoc?.Installed?.Items.Where(i => i.Change != SeenChange.NotSeenNow).Select(i => i with { Before = null, Change = null }).ToList()
                     ?? await OfVisitAsync(baseVisit.Id, ct);
        return new(Compare(now, before), baseVisit.VisitDate);
    }
}
