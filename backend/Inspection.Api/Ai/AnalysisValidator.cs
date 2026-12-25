using System.Text.Json;
using System.Text.RegularExpressions;
using Inspection.Api.Data;
using Inspection.Drawings;

namespace Inspection.Api.Ai;

/// <summary>
/// The model never has the last word on structure. Its JSON is checked against the output schema and the
/// prototype's rules here; anything invalid fails the job (which can be retried).
/// </summary>
public static partial class AnalysisValidator
{
    public const int MaxFindings = 20;
    private const int MaxLabel = 60;

    public static readonly IReadOnlyDictionary<string, StageStatus> StageStatusNames = new Dictionary<string, StageStatus>
    {
        ["not_started"] = StageStatus.NotStarted,
        ["in_progress"] = StageStatus.InProgress,
        ["done"] = StageStatus.Done,
        ["not_visible"] = StageStatus.NotVisible,
    };

    public static readonly IReadOnlyDictionary<string, ComparisonChange> ChangeNames = new Dictionary<string, ComparisonChange>
    {
        ["new"] = ComparisonChange.New,
        ["worse"] = ComparisonChange.Worse,
        ["unchanged"] = ComparisonChange.Unchanged,
        ["better"] = ComparisonChange.Better,
        ["gone"] = ComparisonChange.Gone,
        ["not_photographed"] = ComparisonChange.NotPhotographed,
        ["still_visible"] = ComparisonChange.StillVisible,
    };

    /// <summary>Claims the AI must not make: hidden damage, code compliance, safety.</summary>
    [GeneratedRegex(@"\b(building\s+code|code\s+complian\w*|complian\w*|non-?complian\w*|violat\w*|unsafe|safety|hazard\w*|hidden\s+damage|behind\s+the\s+(wall|plaster|tiles?)|structural(ly)?\s+(sound|unsound|integrity))\b",
        RegexOptions.IgnoreCase)]
    private static partial Regex ForbiddenClaims();

    /// <param name="size">Pixels of the image the model saw. Places may come as a pixel box or (demo results) as a 0–1 ellipse.</param>
    /// <param name="mapping">The model's element types and rule cards → this app's.</param>
    public static Validated<PhotoAnalysisResult> ValidatePhoto(string? json, IReadOnlyList<string> stageNames,
        (int Width, int Height)? size = null, IReadOnlySet<string>? ruleCodes = null, IReadOnlyDictionary<string, string>? mapping = null,
        IReadOnlyList<string>? trades = null)
    {
        var errors = new List<string>();
        if (!TryParse(json, errors, out var root)) return new(null, errors);

        if (!root.TryGetProperty("findings", out var findingsEl) || findingsEl.ValueKind != JsonValueKind.Array)
            errors.Add("'findings' must be an array.");
        if (!root.TryGetProperty("stages", out var stagesEl) || stagesEl.ValueKind != JsonValueKind.Array)
            errors.Add("'stages' must be an array.");
        if (errors.Count > 0) return new(null, errors);

        var findings = new List<ValidFinding>();
        var i = 0;
        foreach (var f in findingsEl.EnumerateArray())
        {
            i++;
            var where = $"findings[{i}]";
            var title = Text(f, "title", where, 1, 120, errors);
            var description = Text(f, "description", where, 1, 600, errors);
            var boxed = f.TryGetProperty("box", out _);
            bool uncertain, toCheck = false;
            string? rule = null, question = null;
            Urgency? urgency = null;
            // A label this app does not know does not cost the finding: it is kept, and a person decides about it on its own.
            var unknown = new List<string>();
            if (boxed)
            {
                var kind = Text(f, "kind", where, 1, MaxLabel, errors);
                toCheck = kind == "check";
                uncertain = toCheck || Choice(f, "confidence", where, ["high", "medium", "low"], errors) == "low";
                if (kind is not (null or "defect" or "check")) unknown.Add(kind);
                urgency = ParseUrgency(f, where, errors);
                question = OptionalText(f, "question", 400);
                if (ruleCodes is { Count: > 0 } && Text(f, "rule", where, 1, MaxLabel, errors) is { } label)
                {
                    var code = mapping?.GetValueOrDefault(label) ?? label;
                    if (ruleCodes.Contains(code)) rule = code; else unknown.Add(label);
                }
            }
            else
                uncertain = f.TryGetProperty("uncertain", out var u) && u.ValueKind is JsonValueKind.True or JsonValueKind.False
                    ? u.GetBoolean()
                    : Fail<bool>(errors, $"{where}.uncertain must be true or false.");
            var ellipse = boxed ? BoxEllipse(f, where, size, errors, out var cut) : Ellipse(f, where, errors, out cut);
            foreach (var text in new[] { title, description, question })
                if (text is not null && ForbiddenClaims().IsMatch(text))
                    errors.Add($"{where} makes a claim about hidden damage, code compliance or safety, which is not allowed.");
            if (title is not null && description is not null && ellipse is not null)
                findings.Add(new ValidFinding(title, description, ellipse, uncertain, rule, urgency, question, toCheck, unknown.Count > 0 ? string.Join(", ", unknown) : null, cut));
        }
        if (i > MaxFindings) errors.Add($"At most {MaxFindings} findings per photo.");

        var known = stageNames.ToDictionary(s => s, s => s, StringComparer.OrdinalIgnoreCase);
        var stages = new Dictionary<string, ValidStage>(StringComparer.OrdinalIgnoreCase);
        var j = 0;
        foreach (var s in stagesEl.EnumerateArray())
        {
            j++;
            var where = $"stages[{j}]";
            var name = Text(s, "stage", where, 1, 100, errors);
            var statusText = Text(s, "status", where, 1, 20, errors);
            var reason = Text(s, "reason", where, 1, 200, errors);
            if (name is null || statusText is null || reason is null) continue;
            if (!known.TryGetValue(name, out var canonical)) { errors.Add($"{where}: unknown stage '{name}'."); continue; }
            if (!StageStatusNames.TryGetValue(statusText, out var status)) { errors.Add($"{where}: unknown status '{statusText}'."); continue; }
            if (ForbiddenClaims().IsMatch(reason)) errors.Add($"{where}: reason makes a claim that is not allowed.");
            if (!stages.TryAdd(canonical, new ValidStage(canonical, status, reason))) errors.Add($"{where}: stage '{name}' listed twice.");
        }

        if (errors.Count > 0) return new(null, errors);
        // A stage the model did not mention was not seen in this photo.
        var all = stageNames.Select(n => stages.TryGetValue(n, out var v) ? v : new ValidStage(n, StageStatus.NotVisible, "Not visible in this photo.")).ToList();
        var (elements, notes) = Elements(root, size, mapping);
        var outside = root.TryGetProperty("shows", out var shows) && shows.ValueKind == JsonValueKind.String && shows.GetString() == "outside";
        var open = new List<string>();
        if (root.TryGetProperty("edges", out var edges) && edges.ValueKind == JsonValueKind.Array)
            foreach (var e in edges.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.Object))
                if (Choice(e, "closed", "edges", ["closed", "gap", "open", "cannot_tell"], []) is "gap" or "open") open.Add(OptionalText(e, "where", 160) ?? "an edge");
        // Somebody can fall there. An answer that names such a place but has no urgent finding contradicts itself: ask again.
        if (open.Count > 0 && !findings.Any(f => f.Urgency == Urgency.Now)) return new(null, [$"An open edge ({open[0]}) is not among the findings."]);
        return new(new PhotoAnalysisResult(findings, all, elements, notes, outside, open, TradeStatuses(root, trades)), errors);
    }

    /// <summary>
    /// The trades rated one by one. Optional: a missing or unknown entry is left out (the trade then follows its stage),
    /// it never fails the photo.
    /// </summary>
    private static Dictionary<string, StageStatus>? TradeStatuses(JsonElement root, IReadOnlyList<string>? trades)
    {
        if (trades is not { Count: > 0 } || !root.TryGetProperty("trades", out var el) || el.ValueKind != JsonValueKind.Object) return null;
        var result = new Dictionary<string, StageStatus>(StringComparer.OrdinalIgnoreCase);
        foreach (var t in trades)
            if (el.TryGetProperty(t, out var v) && v.ValueKind == JsonValueKind.String && StageStatusNames.TryGetValue(v.GetString()!, out var s))
                result[t] = s;
        return result.Count > 0 ? result : null;
    }

    private const int MaxElements = 60;

    /// <summary>
    /// What the model saw of the building. One bad entry is left out and noted, it does not fail the photo: the findings
    /// matter more, and the comparison treats what is not in the list as "not seen", which a person confirms anyway.
    /// </summary>
    private static (List<ValidElement> Elements, List<string> Notes) Elements(JsonElement root, (int Width, int Height)? size, IReadOnlyDictionary<string, string>? mapping)
    {
        var list = new List<ValidElement>();
        var notes = new List<string>();
        if (!root.TryGetProperty("elements", out var els) || els.ValueKind != JsonValueKind.Array) return (list, notes);
        var i = 0;
        foreach (var e in els.EnumerateArray())
        {
            var where = $"elements[{++i}]";
            if (list.Count >= MaxElements) { notes.Add($"Only the first {MaxElements} elements were used."); break; }
            var problems = new List<string>();
            var name = Text(e, "type", where, 1, 40, problems);
            var type = name is null ? null : mapping?.GetValueOrDefault(name) ?? name;
            if (type is not null && !ElementTypes.All.Contains(type)) { notes.Add($"Unknown element type '{name}' was ignored."); continue; }
            var system = OptionalText(e, "system", 32);
            if (system is not null && BuildingSystems.Find(system) is null) system = null;   // "unknown" and anything else
            var installed = Choice(e, "installed", where, ["installed", "started", "loose"], problems);
            var count = e.TryGetProperty("count", out var c) && c.ValueKind == JsonValueKind.Number && c.TryGetInt32(out var n) && n is > 0 and <= 200 ? n : Fail<int>(problems, $"{where}.count is not possible.");
            var ellipse = e.TryGetProperty("box", out _) ? BoxEllipse(e, where, size, problems, out var cut) : Ellipse(e, where, problems, out cut);
            if (problems.Count > 0) { notes.Add(problems[0]); continue; }
            // A description is a label in the app: one line, and never a page of text.
            var what = (OptionalText(e, "what", 4000) ?? type!).Split('\n')[0].Trim();
            if (what.Length > 160) what = what[..160].TrimEnd() + "…";
            var certain = !e.TryGetProperty("confidence", out var conf) || conf.ValueKind != JsonValueKind.String || conf.GetString() != "low";
            list.Add(new(type!, system, count, installed switch { "installed" => InstalledState.Installed, "started" => InstalledState.Started, _ => InstalledState.Loose }, what, certain, ellipse!, cut));
        }
        return (list, notes);
    }

    /// <summary>One mark per ref; a box only counts for "visible". Anything else leaves that target unmarked.</summary>
    public static Validated<PlacementResult> ValidatePlacement(string? json, IReadOnlyList<string> refs, (int Width, int Height) size)
    {
        var errors = new List<string>();
        if (!TryParse(json, errors, out var root)) return new(null, errors);
        if (!root.TryGetProperty("marks", out var marks) || marks.ValueKind != JsonValueKind.Object) return new(null, ["'marks' must be an object."]);
        var result = new List<PlacementMark>();
        foreach (var r in refs)
        {
            if (!marks.TryGetProperty(r, out var m) || m.ValueKind != JsonValueKind.Object) { errors.Add($"Mark {r} is missing."); continue; }
            var where = Choice(m, "where", r, ["visible", "likely", "not_in_view", "cannot_tell"], errors);
            var note = OptionalText(m, "note", 200) ?? "";
            if (where is null) continue;
            EllipseDto? ellipse = null;
            if (where is "visible" or "likely")
            {
                var problems = new List<string>();
                ellipse = BoxEllipse(m, r, size, problems, out _);
                // A broken box is not worth a second call: that target simply stays unmarked.
                if (ellipse is null) note = "Could not be marked on this photo.";
            }
            result.Add(new(r, ellipse, note, where == "likely"));
        }
        return errors.Count > 0 ? new(null, errors) : new(new PlacementResult(result), []);
    }

    public static Validated<SecondReviewResult> ValidateSecondReview(string? json, IReadOnlyList<string> items, IReadOnlyList<string> devices)
    {
        var errors = new List<string>();
        if (!TryParse(json, errors, out var root)) return new(null, errors);
        var findings = new List<ReviewedFinding>();
        var dropped = new List<DroppedItem>();
        if (items.Count > 0)
        {
            if (!root.TryGetProperty("decisions", out var decisions) || decisions.ValueKind != JsonValueKind.Object) errors.Add("'decisions' must be an object.");
            if (!root.TryGetProperty("findings", out var list) || list.ValueKind != JsonValueKind.Array) errors.Add("'findings' must be an array.");
            if (errors.Count > 0) return new(null, errors);
            var byKey = new Dictionary<string, List<string>>();
            foreach (var item in items)
            {
                if (!decisions.TryGetProperty(item, out var d)) { errors.Add($"Item {item} has no decision."); continue; }
                var key = Text(d, "finding", item, 1, 16, errors);
                var reason = OptionalText(d, "reason", 400) ?? "";
                if (key is null) continue;
                if (key == "dropped") dropped.Add(new(item, reason));
                else (byKey.TryGetValue(key, out var l) ? l : byKey[key] = []).Add(item);
            }
            var used = new HashSet<string>();
            foreach (var f in list.EnumerateArray())
            {
                var key = Text(f, "key", "findings", 1, 16, errors);
                if (key is null || !byKey.TryGetValue(key, out var mine)) continue;   // a key no item uses
                if (!used.Add(key)) { errors.Add($"Finding {key} is listed twice."); continue; }
                var title = Text(f, "title", key, 1, 120, errors);
                var description = Text(f, "description", key, 1, 600, errors);
                var best = Text(f, "best_item", key, 1, 16, errors);
                var kind = Choice(f, "kind", key, ["defect", "check"], errors);
                var urgency = ParseUrgency(f, key, errors);
                var question = OptionalText(f, "question", 400);
                foreach (var t in new[] { title, description, question })
                    if (t is not null && ForbiddenClaims().IsMatch(t)) errors.Add($"{key} makes a claim that is not allowed.");
                if (best is not null && !mine.Contains(best)) { errors.Add($"{key}: {best} is not one of its items."); continue; }
                if (title is not null && description is not null && best is not null && urgency is not null)
                    findings.Add(new([best, .. mine.Where(m => m != best)], title, description, kind == "check", urgency.Value, question));
            }
            foreach (var key in byKey.Keys.Where(k => !used.Contains(k))) errors.Add($"Finding {key} is used but not described.");
        }
        var same = new List<IReadOnlyList<string>>();
        if (devices.Count > 0 && root.TryGetProperty("same_devices", out var groups) && groups.ValueKind == JsonValueKind.Array)
        {
            var seen = new HashSet<string>();
            foreach (var g in groups.EnumerateArray().Where(g => g.ValueKind == JsonValueKind.Array))
            {
                var refs = g.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).Where(r => devices.Contains(r)).Distinct().ToList();
                if (refs.Any(r => !seen.Add(r))) errors.Add("A device is in two groups.");
                if (refs.Count > 1) same.Add(refs);
            }
        }
        return errors.Count > 0 ? new(null, errors) : new(new(findings, dropped, same), errors);
    }

    public static Validated<ComparisonResult> ValidateComparison(string? json, IReadOnlyCollection<string> previousRefs, IReadOnlyCollection<string> currentRefs)
    {
        var errors = new List<string>();
        if (!TryParse(json, errors, out var root)) return new(null, errors);
        if (!root.TryGetProperty("items", out var itemsEl) || itemsEl.ValueKind != JsonValueKind.Array)
            return new(null, ["'items' must be an array."]);

        var prevSet = new HashSet<string>(previousRefs);
        var curSet = new HashSet<string>(currentRefs);
        var seenPrev = new HashSet<string>();
        var seenCur = new HashSet<string>();
        var continued = new HashSet<string>();
        var items = new List<ValidComparisonItem>();
        var i = 0;
        foreach (var it in itemsEl.EnumerateArray())
        {
            i++;
            var where = $"items[{i}]";
            var prev = OptionalRef(it, "previous", where, errors);
            var cur = OptionalRef(it, "current", where, errors);
            var changeText = Text(it, "change", where, 1, 20, errors);
            var note = it.TryGetProperty("note", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString()!.Trim() : "";
            if (note.Length > 300) errors.Add($"{where}.note is longer than 300 characters.");
            if (ForbiddenClaims().IsMatch(note)) errors.Add($"{where}.note makes a claim that is not allowed.");
            if (changeText is null) continue;
            if (!ChangeNames.TryGetValue(changeText, out var change)) { errors.Add($"{where}: unknown change '{changeText}'."); continue; }

            if (prev is not null && !prevSet.Contains(prev)) errors.Add($"{where}: unknown previous finding '{prev}'.");
            if (cur is not null && !curSet.Contains(cur)) errors.Add($"{where}: unknown current finding '{cur}'.");
            if (prev is not null && !seenPrev.Add(prev)) errors.Add($"{where}: previous finding '{prev}' listed twice.");
            // A current finding may continue several previous ones; as a new one it is listed once, and not also as a continuation.
            if (cur is not null && change == ComparisonChange.New && !seenCur.Add(cur)) errors.Add($"{where}: current finding '{cur}' listed twice.");
            if (cur is not null && change != ComparisonChange.New) continued.Add(cur);

            switch (change)
            {
                case ComparisonChange.New when prev is not null || cur is null:
                    errors.Add($"{where}: 'new' needs a current finding and no previous one."); break;
                case ComparisonChange.Gone or ComparisonChange.NotPhotographed or ComparisonChange.StillVisible when prev is null || cur is not null:
                    errors.Add($"{where}: '{changeText}' needs a previous finding and no current one."); break;
                case ComparisonChange.Unchanged or ComparisonChange.Worse or ComparisonChange.Better when prev is null || cur is null:
                    errors.Add($"{where}: '{changeText}' needs both a previous and a current finding."); break;
            }
            items.Add(new ValidComparisonItem(prev, cur, change, note));
        }

        foreach (var c in continued.Where(seenCur.Contains)) errors.Add($"Current finding '{c}' is both new and a continuation.");
        foreach (var c in continued) seenCur.Add(c);
        foreach (var p in prevSet.Where(p => !seenPrev.Contains(p)))
            errors.Add($"Previous finding '{p}' is not accounted for.");
        if (errors.Count > 0) return new(null, errors);

        // Current findings the model did not pair with an earlier one are new.
        foreach (var c in currentRefs.Where(c => !seenCur.Contains(c)))
            items.Add(new ValidComparisonItem(null, c, ComparisonChange.New, ""));
        return new(new ComparisonResult(items), errors);
    }

    // ----- helpers -----

    private static bool TryParse(string? json, List<string> errors, out JsonElement root)
    {
        root = default;
        if (string.IsNullOrWhiteSpace(json)) { errors.Add("Empty output."); return false; }
        try
        {
            using var doc = JsonDocument.Parse(json);
            root = doc.RootElement.Clone();
        }
        catch (JsonException ex)
        {
            errors.Add($"Output is not valid JSON: {ex.Message}");
            return false;
        }
        if (root.ValueKind != JsonValueKind.Object) { errors.Add("Output must be a JSON object."); return false; }
        return true;
    }

    private static string? Text(JsonElement e, string name, string where, int min, int max, List<string> errors)
    {
        if (!e.TryGetProperty(name, out var v) || v.ValueKind != JsonValueKind.String)
            return Fail<string?>(errors, $"{where}.{name} must be a string.");
        var s = v.GetString()!.Trim();
        if (s.Length < min || s.Length > max)
            return Fail<string?>(errors, $"{where}.{name} must be {min}–{max} characters.");
        return s;
    }

    private static string? OptionalRef(JsonElement e, string name, string where, List<string> errors)
    {
        if (!e.TryGetProperty(name, out var v) || v.ValueKind == JsonValueKind.Null) return null;
        if (v.ValueKind != JsonValueKind.String) return Fail<string?>(errors, $"{where}.{name} must be a string or null.");
        var s = v.GetString()!.Trim();
        return s.Length == 0 ? null : s;
    }

    private static string? OptionalText(JsonElement e, string name, int max)
    {
        if (!e.TryGetProperty(name, out var v) || v.ValueKind != JsonValueKind.String) return null;
        var s = v.GetString()!.Trim();
        return s.Length == 0 ? null : s.Length > max ? s[..max].TrimEnd() + "…" : s;
    }

    private static string? Choice(JsonElement e, string name, string where, string[] values, List<string> errors)
    {
        var s = e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        return values.Contains(s) ? s : Fail<string?>(errors, $"{where}.{name} must be one of: {string.Join(", ", values)}.");
    }

    private static Urgency? ParseUrgency(JsonElement e, string where, List<string> errors) =>
        Choice(e, "urgency", where, ["now", "soon", "later"], errors) switch { "now" => Urgency.Now, "soon" => Urgency.Soon, "later" => Urgency.Later, _ => null };

    /// <summary>A pixel box → the ellipse drawn around it, in 0–1 coordinates, kept inside the photo.</summary>
    /// <param name="cut">The model's own box went over the edge. Moving our slightly larger circle inside does not count.</param>
    private static EllipseDto? BoxEllipse(JsonElement f, string where, (int Width, int Height)? size, List<string> errors, out bool cut)
    {
        cut = false;
        if (size is not { } px) return Fail<EllipseDto?>(errors, $"{where}.box: the image size is not known.");
        if (!f.TryGetProperty("box", out var b) || b.ValueKind != JsonValueKind.Object) return Fail<EllipseDto?>(errors, $"{where}.box must be an object.");
        double Side(string n) => b.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var d) ? d : double.NaN;
        double x1 = Side("x1") / px.Width, y1 = Side("y1") / px.Height, x2 = Side("x2") / px.Width, y2 = Side("y2") / px.Height;
        const double edge = 0.02;   // a box a few pixels over the edge is the edge
        if (!(x1 >= -edge && y1 >= -edge && x2 <= 1 + edge && y2 <= 1 + edge && x2 > x1 && y2 > y1)) return Fail<EllipseDto?>(errors, $"{where}.box is not inside the image.");
        cut = x1 < 0 || y1 < 0 || x2 > 1 || y2 > 1;
        (x1, y1, x2, y2) = (Math.Max(0, x1), Math.Max(0, y1), Math.Min(1, x2), Math.Min(1, y2));
        double cx = (x1 + x2) / 2, cy = (y1 + y2) / 2;
        // Slightly larger than the box, so the thing itself is not covered by the line.
        double rx = Math.Clamp((x2 - x1) / 2 * 1.15, 0.012, 0.5), ry = Math.Clamp((y2 - y1) / 2 * 1.15, 0.012, 0.5);
        return new(Math.Round(Math.Clamp(cx, rx, 1 - rx), 4), Math.Round(Math.Clamp(cy, ry, 1 - ry), 4), Math.Round(rx, 4), Math.Round(ry, 4));
    }

    private static EllipseDto? Ellipse(JsonElement f, string where, List<string> errors, out bool cut)
    {
        cut = false;
        if (!f.TryGetProperty("ellipse", out var el) || el.ValueKind != JsonValueKind.Object)
            return Fail<EllipseDto?>(errors, $"{where}.ellipse must be an object.");
        double Num(string n, double lo, double hi)
        {
            if (!el.TryGetProperty(n, out var v) || v.ValueKind != JsonValueKind.Number || !v.TryGetDouble(out var d) || double.IsNaN(d))
            { errors.Add($"{where}.ellipse.{n} must be a number."); return double.NaN; }
            if (d < lo || d > hi) { errors.Add($"{where}.ellipse.{n} must be between {lo} and {hi}."); return double.NaN; }
            return d;
        }
        var cx = Num("cx", 0, 1);
        var cy = Num("cy", 0, 1);
        var rx = Num("rx", 0.005, 0.5);
        var ry = Num("ry", 0.005, 0.5);
        if (double.IsNaN(cx) || double.IsNaN(cy) || double.IsNaN(rx) || double.IsNaN(ry)) return null;
        // Keep the whole circle inside the photo: shrink a radius that would cross an edge.
        cut = rx > Math.Min(cx, 1 - cx) + 1e-9 || ry > Math.Min(cy, 1 - cy) + 1e-9;
        rx = Math.Max(0.005, Math.Min(rx, Math.Min(cx, 1 - cx)));
        ry = Math.Max(0.005, Math.Min(ry, Math.Min(cy, 1 - cy)));
        cx = Math.Clamp(cx, rx, 1 - rx);
        cy = Math.Clamp(cy, ry, 1 - ry);
        return new EllipseDto(Math.Round(cx, 4), Math.Round(cy, 4), Math.Round(rx, 4), Math.Round(ry, 4));
    }

    private static T Fail<T>(List<string> errors, string message)
    {
        errors.Add(message);
        return default!;
    }

    public static string StatusName(StageStatus s) => StageStatusNames.Single(kv => kv.Value == s).Key;
}
