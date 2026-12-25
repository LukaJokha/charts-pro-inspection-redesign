using System.Globalization;
using System.Text.RegularExpressions;
using Inspection.Api.Data;
using Inspection.Drawings;

namespace Inspection.Api.Reports;

/// <summary>The trades a work package can belong to. The model's stages are mapped to them (Ai:StageMapping).</summary>
public static class Trades
{
    public static readonly IReadOnlyList<(string Code, string Name)> All =
    [
        ("structure", "Structure (monolith)"), ("masonry", "Masonry (blocks)"), ("plaster", "Plaster"), ("electrical", "Electrical"),
        ("plumbing", "Plumbing"), ("heating", "Heating"), ("ventilation", "Ventilation"), ("windows", "Windows"),
        ("flooring", "Flooring"), ("painting", "Painting"), ("fixtures", "Fixtures"), ("other", "Other"),
    ];

    public static bool IsKnown(string code) => All.Any(t => t.Code == code);

    /// <summary>The model's stage names (the project's stage list) → trades. "Other" has no stage: only the drawing tells.</summary>
    public static Dictionary<string, string> DefaultStageMapping() => new(StringComparer.OrdinalIgnoreCase)
    {
        ["Structure"] = "structure",
        ["Walls and plaster"] = "masonry,plaster",
        ["Electrical"] = "electrical",
        ["Plumbing"] = "plumbing,heating,ventilation",
        ["Windows"] = "windows",
        ["Flooring"] = "flooring",
        ["Painting"] = "painting",
        ["Fixtures"] = "fixtures",
    };

    /// <summary>What each trade's work looks like on a photo, for the model.</summary>
    public static readonly IReadOnlyDictionary<string, string> Looks = new Dictionary<string, string>
    {
        ["structure"] = "concrete frame, columns and slabs",
        ["masonry"] = "block or brick walls and partitions, built (bare blocks count as done masonry)",
        ["plaster"] = "plaster or render covering walls and ceilings",
        ["electrical"] = "cables, conduits and wall boxes",
        ["plumbing"] = "water supply and sewer pipes, drains and their fittings",
        ["heating"] = "heating pipes, radiators, towel rails and the boiler (a route only marked with paint is not started)",
        ["ventilation"] = "ducts, air-conditioning pipes and units",
        ["windows"] = "window frames and glazing",
        ["flooring"] = "screed and floor finish",
        ["painting"] = "paint on walls and ceilings",
        ["fixtures"] = "doors, sanitary ware and fittings",
    };

    /// <summary>
    /// Trades that share a stage with another one ("Walls and plaster" is masonry and plaster): the stage alone cannot say
    /// that the blocks are done while plaster has not started, so the model rates these trades one by one too.
    /// </summary>
    public static List<string> Shared(IEnumerable<string> stageNames, IReadOnlyDictionary<string, string> mapping) =>
        [.. stageNames.Select(n => mapping.TryGetValue(n, out var t) ? t.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries) : [])
            .Where(t => t.Length > 1).SelectMany(t => t).Where(IsKnown).Distinct()];

    /// <summary>The stage names whose status tells about <paramref name="trade"/>.</summary>
    public static List<string> StagesOf(string trade, IReadOnlyDictionary<string, string> mapping) =>
        [.. mapping.Where(m => m.Value.Split(',', StringSplitOptions.TrimEntries).Contains(trade, StringComparer.OrdinalIgnoreCase)).Select(m => m.Key)];
}

/// <summary>Dates as the supervisor types them: a day, a month or a year.</summary>
public static partial class ScheduleDates
{
    [GeneratedRegex(@"^\s*(\d{4})(?:-(\d{1,2})(?:-(\d{1,2}))?)?\s*$")]
    private static partial Regex Pattern();

    /// <summary>"2027" → 1 Jan 2027 as a start, 31 Dec 2027 as a finish. "2027-03" → 1 or 31 March. Null when it is not a date.</summary>
    public static (DateOnly Date, DatePrecision Precision)? Parse(string? text, bool finish)
    {
        var m = Pattern().Match(text ?? "");
        if (!m.Success) return null;
        var year = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
        if (year is < 2000 or > 2100) return null;
        if (!m.Groups[2].Success) return (finish ? new DateOnly(year, 12, 31) : new DateOnly(year, 1, 1), DatePrecision.Year);
        var month = int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
        if (month is < 1 or > 12) return null;
        if (!m.Groups[3].Success) return (finish ? new DateOnly(year, month, DateTime.DaysInMonth(year, month)) : new DateOnly(year, month, 1), DatePrecision.Month);
        var day = int.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture);
        if (day < 1 || day > DateTime.DaysInMonth(year, month)) return null;
        return (new DateOnly(year, month, day), DatePrecision.Day);
    }

    /// <summary>Shown the way it was typed: "2027", "Mar 2027", "31 Mar 2027".</summary>
    public static string Format(DateOnly date, DatePrecision precision) => precision switch
    {
        DatePrecision.Year => date.Year.ToString(CultureInfo.InvariantCulture),
        DatePrecision.Month => date.ToString("MMM yyyy", CultureInfo.InvariantCulture),
        _ => date.ToString("d MMM yyyy", CultureInfo.InvariantCulture),
    };

    /// <summary>What goes back into the edit box: "2027", "2027-03", "2027-03-31".</summary>
    public static string Input(DateOnly date, DatePrecision precision) => precision switch
    {
        DatePrecision.Year => date.ToString("yyyy", CultureInfo.InvariantCulture),
        DatePrecision.Month => date.ToString("yyyy-MM", CultureInfo.InvariantCulture),
        _ => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
    };
}

/// <summary>The schedule rules, without a database.</summary>
public static class ScheduleRules
{
    /// <summary>
    /// What should be there on the visit date. The finish is the last day of the work ("by 31 Mar" is done at the end of
    /// 31 March), so a visit on that day still finds it in progress, and the day after it must be done (1 day late if not).
    /// </summary>
    public static ExpectedState Expected(DateOnly start, DateOnly finish, DateOnly visit) =>
        finish < visit ? ExpectedState.Done : start <= visit ? ExpectedState.InProgress : ExpectedState.NotDue;

    /// <summary>One kind of planned thing of the package in the place: how many are planned and how many are there.</summary>
    /// <param name="Status">From the comparison with the drawing: Present, Missing, NotChecked or Unclear.</param>
    /// <param name="ThereSaysEmployee">The employee said "It is there" for a Missing one.</param>
    public sealed record Deliverable(string Key, CheckStatus Status, int Seen, double Planned, bool Run, bool ThereSaysEmployee);

    /// <summary>
    /// What the photos show of a package in a place. <paramref name="photographed"/>: the place has photos from inside.
    /// <paramref name="stage"/>: the best status of the package's mapped stages on those photos; null when no stage maps to its trade.
    /// Done = everything planned is there and the stage is done; in progress = some of it; not started = none of it.
    /// </summary>
    public static (SeenState Seen, string Note) Seen(bool photographed, IReadOnlyList<Deliverable> deliverables, StageStatus? stage)
    {
        if (!photographed) return (SeenState.NotChecked, "This place was not photographed.");
        var known = deliverables.Where(d => d.Status is CheckStatus.Present or CheckStatus.Missing || d.ThereSaysEmployee).ToList();
        var stageKnown = stage is StageStatus.Done or StageStatus.InProgress or StageStatus.NotStarted;
        if (known.Count == 0 && !stageKnown)
            return (SeenState.NotChecked, deliverables.Count > 0 ? "The planned items could not be told from the photos." : "The photos do not show this work.");

        bool There(Deliverable d) => d.Status == CheckStatus.Present || d.ThereSaysEmployee;
        int Some(Deliverable d) => There(d) ? 2 : d.Seen > 0 ? 1 : 0;   // 2 all, 1 some (devices), 0 none
        var all = known.Count > 0 && known.All(There) && known.Count == deliverables.Count;
        var none = known.All(d => Some(d) == 0);
        var parts = new List<string>();
        if (deliverables.Count > 0)
            parts.Add(all ? "all planned items seen" : !none ? "some planned items seen"
                : deliverables.Any(d => d.Status == CheckStatus.Unclear && !d.ThereSaysEmployee) ? "it is not clear which of the planned items are seen" : "none of the planned items seen");
        if (stageKnown) parts.Add($"stage {Words(stage!.Value)}");
        var note = string.Join(", ", parts);
        note = char.ToUpperInvariant(note[0]) + note[1..] + ".";

        var elementsDone = deliverables.Count == 0 || all;
        var stageDone = !stageKnown || stage == StageStatus.Done;
        if (elementsDone && stageDone && (known.Count > 0 || stageKnown)) return (SeenState.Done, note);
        var elementsSome = known.Any(d => Some(d) > 0);
        var stageSome = stage is StageStatus.InProgress or StageStatus.Done;
        if (elementsSome || stageSome) return (SeenState.InProgress, note);
        return (SeenState.NotStarted, note);
    }

    /// <summary>
    /// The same for a package that shares its trade with another package of the flat (sewer and water are both plumbing).
    /// The trade's rating cannot say which of them it is about, so the package's own planned items decide.
    /// </summary>
    /// <param name="deliverables">The package's items in this place. Empty = the drawing has none for it here: only the trade's rating is left.</param>
    /// <param name="unfinished">The photos show items of this package that are loose or only partly fixed.</param>
    /// <param name="othersMayBeOpen">Another package of the trade need not be finished yet: unfinished work can be that one's.</param>
    public static (SeenState Seen, string Note) SeenSharingTrade(bool photographed, IReadOnlyList<Deliverable> deliverables, StageStatus? stage,
        ExpectedState expected, bool unfinished, bool othersMayBeOpen)
    {
        if (!photographed) return Seen(photographed, deliverables, stage);
        if (deliverables.Count == 0)
            return expected == ExpectedState.Done && stage == StageStatus.InProgress && othersMayBeOpen
                ? (SeenState.NotChecked, "The trade is in progress, but the photos do not show which of its work packages is unfinished.")
                : Seen(photographed, deliverables, stage);

        bool There(Deliverable d) => d.Status == CheckStatus.Present || d.ThereSaysEmployee;
        // One visible piece of a pipe or a cable is "seen", so that alone does not prove the work is done while the trade is still open.
        if (!unfinished && stage == StageStatus.InProgress && deliverables.All(d => There(d) && d.Run) && deliverables.Any(d => !d.ThereSaysEmployee))
            return expected == ExpectedState.Done
                ? (SeenState.NotChecked, "Pipes or cables are seen, but the trade is still in progress, and the photos do not show whether all of them are done.")
                : (SeenState.InProgress, "Pipes or cables are seen, the trade is still in progress.");
        if (deliverables.All(There))
            return unfinished ? (SeenState.InProgress, "All planned items seen, some not fixed yet.") : (SeenState.Done, "All planned items seen.");
        if (deliverables.Any(d => There(d) || d.Seen > 0)) return (SeenState.InProgress, "Some planned items seen.");
        if (deliverables.Any(d => d.Status == CheckStatus.Unclear) && stage != StageStatus.NotStarted)
            return (SeenState.NotChecked, "Pipes or cables are seen, but the photos do not show which kind.");
        return (SeenState.NotStarted, "None of the planned items seen.");
    }

    /// <summary>On track, late (with days), not due yet, or not checked. Not checked always wins: no photo, no verdict.
    /// On the start day itself work that has not started is not late yet.</summary>
    public static (ScheduleResult Result, int? DaysLate) Judge(ExpectedState expected, SeenState seen, DateOnly start, DateOnly finish, DateOnly visit)
    {
        if (seen == SeenState.NotChecked) return (ScheduleResult.NotChecked, null);
        return expected switch
        {
            ExpectedState.NotDue => seen == SeenState.NotStarted ? (ScheduleResult.NotDue, null) : (ScheduleResult.OnTrack, null),
            ExpectedState.InProgress => seen == SeenState.NotStarted && visit > start ? (ScheduleResult.Late, visit.DayNumber - start.DayNumber) : (ScheduleResult.OnTrack, null),
            _ => seen == SeenState.Done ? (ScheduleResult.OnTrack, null) : (ScheduleResult.Late, visit.DayNumber - finish.DayNumber),
        };
    }

    /// <summary>The flat as a whole, from its places: for progress, and for the supervisor's views. Done only when every place was
    /// checked and is done: finished in one room and not checked in another is in progress.</summary>
    public static SeenState Combine(IEnumerable<SeenState> places)
    {
        var all = places.ToList();
        var known = all.Where(s => s != SeenState.NotChecked).ToList();
        if (known.Count == 0) return SeenState.NotChecked;
        if (all.All(s => s == SeenState.Done)) return SeenState.Done;
        return known.All(s => s == SeenState.NotStarted) ? SeenState.NotStarted : SeenState.InProgress;
    }

    /// <summary>The result of a place for the flat as a whole: work last seen done is still done when the place is not checked now.</summary>
    public static ScheduleResult Carried(ScheduleResult now, SeenState? last) =>
        now == ScheduleResult.NotChecked && last == SeenState.Done ? ScheduleResult.OnTrack : now;

    /// <summary>The worst result of a flat's places: Late before not checked before on track before not due.</summary>
    public static ScheduleResult Worst(IEnumerable<ScheduleResult> results) =>
        results.OrderBy(r => r switch { ScheduleResult.Late => 0, ScheduleResult.NotChecked => 1, ScheduleResult.OnTrack => 2, _ => 3 }).FirstOrDefault(ScheduleResult.NotDue);

    public static string Words(StageStatus s) => s switch
    {
        StageStatus.Done => "done",
        StageStatus.InProgress => "in progress",
        StageStatus.NotStarted => "not started",
        _ => "not visible",
    };

    public static string Words(SeenState s) => s switch
    {
        SeenState.Done => "done",
        SeenState.InProgress => "in progress",
        SeenState.NotStarted => "not started",
        _ => "not checked",
    };

    /// <summary>The check keys a package delivers: element types ("|Socket"; a pipe type means every pipe) and layers ("electrical|Cable").</summary>
    public static HashSet<string> KeysOf(IEnumerable<string> types, IEnumerable<(string Category, string? System)> layers, IEnumerable<string> plannedKeys)
    {
        var planned = plannedKeys.ToList();
        var keys = new HashSet<string>();
        foreach (var t in types)
        {
            if (InstalledList.IsRun(t)) keys.UnionWith(planned.Where(k => k.EndsWith("|" + t, StringComparison.Ordinal) && !k.StartsWith('|')));
            else keys.Add($"|{t}");
        }
        foreach (var (category, system) in layers)
        {
            if (system is null) continue;
            var type = category == nameof(LayerCategory.Cables) ? ElementTypes.Cable : BuildingSystems.Find(system)?.RunType;
            if (type is not null) keys.Add($"{system}|{type}");
        }
        return keys;
    }
}
