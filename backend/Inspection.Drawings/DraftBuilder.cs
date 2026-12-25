using System.Text.RegularExpressions;

namespace Inspection.Drawings;

// The draft is everything read from one drawing, before a supervisor publishes it. Coordinates are metres within each
// floor's own frame: (0, 0) is the top left corner, y goes down. Elements are kept uncut here and divided between the
// flats and rooms on demand (ElementAssigner), so renaming, merging or splitting a flat never needs the file again.

public sealed record Draft(IReadOnlyList<DraftFloor> Floors, IReadOnlyList<BlockCount> Blocks, IReadOnlyList<string> Warnings);

/// <summary>A block name found on the layers with planned work.</summary>
public sealed record BlockCount(string Block, int Count, string? SuggestedType, bool SuggestIgnore, IReadOnlyList<string> Systems);

public sealed record DraftFloor(string Key, string Name, double? Elevation, double? Height, double Width, double Depth,
    IReadOnlyList<DraftWall> Walls, IReadOnlyList<DraftPlace> Flats, IReadOnlyList<DraftPlace> Rooms,
    IReadOnlyList<DraftRun> Runs, IReadOnlyList<DraftPiece> Pieces);

/// <param name="P">[x, y, x, y, …]</param>
public sealed record DraftWall(double[] P, bool Solid, double[][]? Holes = null);

/// <summary>A flat or a room.</summary>
/// <param name="Name">Empty when the drawing has no label for it; a person must name it.</param>
/// <param name="Outline">One or more rings (a merged flat can have several).</param>
/// <param name="DrawnArea">The area written on the drawing, when there is one.</param>
/// <param name="Link">Which existing flat or room this is. Null with LinkSet = a new one; null without = matched automatically.</param>
public sealed record DraftPlace(Guid Id, string Name, IReadOnlyList<double[]> Outline, double LabelX, double LabelY, double Area, double? DrawnArea,
    Guid? Link = null, bool LinkSet = false);

public sealed record DraftRun(string System, string Type, string Name, double[] P, double Length);

public sealed record DraftPiece(string System, string Type, string Name, double X, double Y);

/// <summary>Turns drawing shapes plus the supervisor's mapping into a draft.</summary>
public static partial class DraftBuilder
{
    public static Draft Build(DrawingContent content, DrawingMapping map)
    {
        var roles = map.Layers.Where(l => l.Category != LayerCategory.Ignore).GroupBy(l => l.Layer).ToDictionary(g => g.Key, g => g.First());
        var shapes = content.Shapes.Where(s => roles.ContainsKey(s.Layer)).ToList();
        var blocks = map.Blocks.GroupBy(b => b.Block).ToDictionary(g => g.Key, g => g.First());
        var counts = new Dictionary<string, (int Count, HashSet<string> Systems)>();
        var warnings = new List<string>();

        var floors = map.Floors.Where(f => !f.Skip).Select(f => Floor(f, shapes, roles, blocks, counts, map.UnitToMetres, warnings)).ToList();
        var found = counts.Select(c =>
        {
            var ignore = ElementTypes.IsAnnotation(c.Key);
            return new BlockCount(c.Key, c.Value.Count, ignore ? null : Suggest(c.Key), ignore, [.. c.Value.Systems.Order()]);
        }).OrderByDescending(b => b.Count).ThenBy(b => b.Block, StringComparer.OrdinalIgnoreCase).ToList();
        return new(floors, found, warnings);
    }

    private static string? Suggest(string block) => block == DrawingReader.Fitting ? ElementTypes.Fittings : ElementTypes.Guess(block);

    private static DraftFloor Floor(FloorRegion region, List<Shape> shapes, Dictionary<string, LayerMapping> roles, Dictionary<string, BlockMapping> blocks,
        Dictionary<string, (int Count, HashSet<string> Systems)> counts, double unit, List<string> warnings)
    {
        Box? bounds = region.Bounds is { } b ? new Box(b[0], b[1], b[2], b[3]) : null;
        double ox = bounds?.MinX ?? 0, oy = bounds?.MinY ?? 0;
        // First in metres with y up, as drawn; flipped into the floor's frame at the end.
        Pt M(Pt p) => new((p.X - ox) * unit, (p.Y - oy) * unit);
        List<Pt> Path(IReadOnlyList<Pt> pts) => pts.Select(M).ToList();

        var walls = new List<(List<Pt> P, bool Solid, List<List<Pt>> Holes)>();
        var filled = new List<Shape>();
        var plan = new List<List<Pt>>();
        var flatRings = new List<List<Pt>>();
        var roomRings = new List<List<Pt>>();
        var flatTexts = new List<(string Text, Pt At)>();
        var roomTexts = new List<(string Text, Pt At)>();
        var pictures = new Dictionary<LayerMapping, List<List<Pt>>>();
        var runs = new List<(LayerMapping Layer, string Name, List<Pt> P, double Length)>();
        var pieces = new List<(string System, string Type, string Name, Pt At)>();

        foreach (var s in shapes)
        {
            var role = roles[s.Layer];
            bool elements = LayerCategory.HasElements(role.Category);
            if (s.Kind == ShapeKind.Fill)
            {
                if (role.Category != LayerCategory.Walls || (bounds is { } fb && !fb.Contains(s.Points[0]))) continue;
                var ring = Path(s.Points);
                if (Geo.Area(ring) >= 0.01 && Thickness(ring) >= 0.04) filled.Add(s with { Points = ring, Holes = s.Holes.Select(h => (IReadOnlyList<Pt>)Path(h)).ToList() });
                continue;
            }
            if (s.Kind != ShapeKind.Line)
            {
                if (bounds is { } bx && !bx.Contains(s.Points[0])) continue;
                var at = M(s.Points[0]);
                if (s.Kind == ShapeKind.Text)
                {
                    if (role.Category == LayerCategory.Flats) flatTexts.Add((s.Text!, at));
                    else if (role.Category == LayerCategory.Rooms) roomTexts.Add((s.Text!, at));
                }
                else if (elements)
                {
                    // Pipe programs draw sprinkler heads like bends, without a name; the layer says what they are.
                    var tail = LayerGuess.Tail(s.Layer);
                    var nameless = s.Text is null || (s.Text == DrawingReader.Fitting && ElementTypes.Guess(tail) == "Sprinkler");
                    AddPiece(nameless ? $"(no name) on {tail}" : s.Text!, role.System!, at);
                }
                continue;
            }

            bool whole = bounds is not { } inside || s.Points.All(inside.Contains);
            var parts = whole ? [s.Points] : Geo.Clip(s.Points, bounds!.Value).Cast<IReadOnlyList<Pt>>().ToList();
            foreach (var part in parts.Select(Path))
            {
                if (!elements) plan.Add(part);
                bool closed = s.Closed && whole && part.Count > 3;
                switch (role.Category)
                {
                    case LayerCategory.Walls: walls.Add((part, closed && Thickness(part) < 0.8, [])); break;
                    case LayerCategory.Flats when closed && Geo.Area(part) >= 4: flatRings.Add(part); break;
                    case LayerCategory.Rooms when closed && Geo.Area(part) >= 1: roomRings.Add(part); break;
                    case LayerCategory.Pipes or LayerCategory.Cables or LayerCategory.Other:
                        if (s.IsPlainLine && (role.Lines == LineKinds.Ignore || role.Category == LayerCategory.Other && role.Lines == LineKinds.Single)) break;
                        if (s.IsPlainLine && role.Lines == LineKinds.Symbols) { (pictures.TryGetValue(role, out var list) ? list : pictures[role] = []).Add(part); break; }
                        AddRun(role, s, part, whole);
                        break;
                }
            }
        }
        foreach (var (role, lines) in pictures)
            foreach (var box in Groups(lines, 0.05))
                if (Math.Max(box.Width, box.Height) is > 0.08 and < 8)
                    AddPiece($"(drawn symbol) on {LayerGuess.Tail(role.Layer)}", role.System!, box.Center);

        // Filled walls are exact; the lines around them would only draw every wall twice, and doors as walls.
        if (filled.Count > 0) walls = filled.Select(f => (f.Points.Append(f.Points[0]).ToList(), true, f.Holes.Select(h => h.ToList()).ToList())).ToList();

        var rooms = Outlined(roomRings, roomTexts);
        var flats = flatRings.Count > 0
            ? Outlined(flatRings, flatTexts.Count > 0 ? flatTexts : roomTexts.Where(t => !roomRings.Any(r => Geo.Inside(t.At, r))).ToList())
            : Tagged(region, filled, plan, [.. flatTexts, .. roomTexts], warnings);
        if (flats.Count == 0) warnings.Add($"{region.Name}: no flats were found here.");

        // The floor's frame: around everything that is drawn on it.
        var all = walls.SelectMany(w => w.P).Concat(flats.SelectMany(f => f.Rings).SelectMany(r => r)).Concat(rooms.SelectMany(r => r.Rings).SelectMany(r => r)).ToList();
        if (all.Count == 0) all = [.. plan.SelectMany(p => p), .. runs.SelectMany(r => r.P), .. pieces.Select(p => p.At)];
        var frame = Box.Of(all) ?? new Box(0, 0, 10, 10);
        frame = Box.Of([new(frame.MinX, frame.MinY), new(frame.MaxX, frame.MaxY), .. runs.SelectMany(r => r.P), .. pieces.Select(p => p.At)])!.Value;
        double margin = Math.Max(0.3, Math.Max(frame.Width, frame.Height) * 0.01);
        double x0 = frame.MinX - margin, y1 = frame.MaxY + margin;
        double[] Flat(IReadOnlyList<Pt> pts) => pts.SelectMany(p => new[] { R(p.X - x0), R(y1 - p.Y) }).ToArray();
        DraftPlace Place(Found f) => new(Guid.CreateVersion7(), f.Name, f.Rings.Select(Flat).ToList(), R(f.Label.X - x0), R(y1 - f.Label.Y),
            Math.Round(f.Area ?? f.Rings.Sum(Geo.Area), 1), f.DrawnArea);

        return new(region.Key, region.Name, region.Elevation, region.Height, R(frame.Width + 2 * margin), R(frame.Height + 2 * margin),
            walls.Select(w => new DraftWall(Flat(w.P), w.Solid, w.Holes.Count == 0 ? null : w.Holes.Select(h => Flat(h)).ToArray())).ToList(),
            flats.Select(Place).ToList(), rooms.Select(Place).ToList(),
            runs.Select(r => new DraftRun(r.Layer.System!, TypeOf(r.Layer), r.Name, Flat(r.P), Math.Round(r.Length, 3))).ToList(),
            pieces.Select(p => new DraftPiece(p.System, p.Type, p.Name, R(p.At.X - x0), R(y1 - p.At.Y))).ToList());

        void AddPiece(string block, string system, Pt at)
        {
            var (n, systems) = counts.TryGetValue(block, out var c) ? c : (0, []);
            systems.Add(system);
            counts[block] = (n + 1, systems);
            var type = blocks.TryGetValue(block, out var m) ? (m.Ignore ? null : m.Type) : ElementTypes.IsAnnotation(block) ? null : Suggest(block);
            // Nobody inspects 122 bends by name: fittings are one line per system and place.
            if (type is not null) pieces.Add((system, type, NameOf(type, block), at));
        }

        void AddRun(LayerMapping role, Shape s, List<Pt> part, bool whole)
        {
            var system = BuildingSystems.Find(role.System)!;
            double width = s.Width * unit;
            var size = width >= 0.004 ? $"Ø{Math.Round(width * 1000)}" : LayerGuess.SizeIn(LayerGuess.Tail(s.Layer));
            var name = $"{system.Name} {(role.Category == LayerCategory.Cables ? "cable" : system.RunName)}{(size is null ? "" : " " + size)}";
            double length = Geo.Length(part);
            // A riser: one place on the plan, two heights.
            if (whole && length < 0.002) length = s.Z is { Count: 2 } z ? Math.Abs(z[1] - z[0]) * unit : 0;
            else if (role.Lines == LineKinds.Double && s.IsPlainLine) length /= 2;
            if (length >= 0.01) runs.Add((role, name, part, length));
        }
    }

    /// <summary>"TT_Radijator_fondital" → "Radiator (TT_Radijator_fondital)": a word people know, and the designer's name to find it by.</summary>
    private static string NameOf(string type, string block) => type == ElementTypes.Fittings ? "Fittings"
        : block.StartsWith('(') ? ElementTypes.Label(type) : $"{ElementTypes.Label(type)} ({block})";

    private static string TypeOf(LayerMapping l) => l.Category == LayerCategory.Cables ? ElementTypes.Cable : BuildingSystems.Find(l.System)!.RunType;

    private sealed record Found(string Name, List<List<Pt>> Rings, Pt Label, double? Area = null, double? DrawnArea = null);

    /// <summary>Closed outlines, named by the label inside them. No label: the name stays empty and is flagged.</summary>
    private static List<Found> Outlined(List<List<Pt>> rings, List<(string Text, Pt At)> texts)
    {
        var result = new List<Found>();
        var free = texts.ToList();
        // Small ones first, so a label inside a room inside a larger outline names the room.
        foreach (var ring in rings.OrderBy(Geo.Area))
        {
            // The same outline drawn twice is one place.
            if (result.Any(f => Math.Abs(Geo.Area(f.Rings[0]) - Geo.Area(ring)) < 0.05 && Geo.PointInside(f.Rings[0]).DistanceTo(Geo.PointInside(ring)) < 0.05)) continue;
            var mine = free.Where(t => Geo.Inside(t.At, ring)).ToList();
            free.RemoveAll(mine.Contains);
            var label = mine.Where(t => IsName(t.Text)).OrderBy(t => Clean(t.Text).Length).FirstOrDefault();
            result.Add(new(label.Text is null ? "" : Clean(label.Text), [ring], label.Text is null ? Geo.PointInside(ring) : label.At,
                DrawnArea: mine.Select(t => ApartmentFinder.AreaOf(t.Text)).Max()));
        }
        return result;
    }

    /// <summary>Flats from their number tags and the walls around them, for drawings without outlines.</summary>
    private static List<Found> Tagged(FloorRegion region, List<Shape> walls, List<List<Pt>> plan, List<(string Text, Pt At)> labels, List<string> warnings)
    {
        var problems = new List<string>();
        var found = ApartmentFinder.Find(new(walls, plan, labels), problems);
        if (found.Count == 0) return [];
        warnings.AddRange(problems.Select(p => $"{region.Name}: {p}"));
        warnings.Add($"{region.Name}: the drawing has no flat outlines. The borders of {found.Count} flats were worked out from their number tags and the walls; check them.");
        return found.Select(a => new Found(a.Number, [[.. a.Outline]], Geo.PointInside(a.Outline), a.FoundArea, a.DrawnArea)).OrderBy(a => a.Name).ToList();
    }

    private static bool IsName(string t) => t.Any(char.IsLetterOrDigit) && t.Length <= 60 && !AreaOnly().IsMatch(t);

    /// <summary>"Flat 2B" and "ბინა 12" → "2B" and "12": the app already writes the word "Flat".</summary>
    private static string Clean(string t)
    {
        var s = string.Join(' ', t.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        var bare = FlatWord().Replace(s, "").Trim();
        return bare.Length > 0 ? bare : s;
    }

    /// <summary>Bounding boxes of groups of lines that touch or nearly touch.</summary>
    private static List<Box> Groups(List<List<Pt>> lines, double gap)
    {
        var parent = Enumerable.Range(0, lines.Count).ToArray();
        int Root(int i) { while (parent[i] != i) i = parent[i] = parent[parent[i]]; return i; }
        var near = new Dictionary<(long, long), int>();
        for (int i = 0; i < lines.Count; i++)
            for (int k = 1; k < lines[i].Count; k++)
            {
                int n = Math.Max(1, (int)Math.Ceiling(lines[i][k - 1].DistanceTo(lines[i][k]) / gap));
                for (int j = 0; j <= n; j++)
                {
                    var p = Pt.Lerp(lines[i][k - 1], lines[i][k], (double)j / n);
                    var (x, y) = ((long)Math.Floor(p.X / gap), (long)Math.Floor(p.Y / gap));
                    for (long dx = -1; dx <= 1; dx++) for (long dy = -1; dy <= 1; dy++)
                        if (near.TryGetValue((x + dx, y + dy), out var other)) parent[Root(i)] = Root(other);
                    near.TryAdd((x, y), i);
                }
            }
        return Enumerable.Range(0, lines.Count).GroupBy(Root).Select(g => Box.Of(g.SelectMany(i => lines[i]))!.Value).ToList();
    }

    private static double Thickness(IReadOnlyList<Pt> p) => Geo.Area(p) / Math.Max(0.001, (Geo.Length(p) + p[^1].DistanceTo(p[0])) / 2);
    private static double R(double v) => Math.Round(v, 3);

    [GeneratedRegex(@"^\s*(s\s*=\s*)?\d+[.,]\d+\s*(m2|m²|მ2|მ²|კვ\.?\s*მ\.?|м2|м²|m)?\s*$", RegexOptions.IgnoreCase)] private static partial Regex AreaOnly();
    [GeneratedRegex(@"^(flat|apartment|apt\.?|ბინა|квартира|кв\.)\s*[№#N]?\s*(?=\S)", RegexOptions.IgnoreCase)] private static partial Regex FlatWord();
}
