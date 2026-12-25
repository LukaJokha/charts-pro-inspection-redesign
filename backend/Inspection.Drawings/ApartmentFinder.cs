using System.Globalization;
using System.Text.RegularExpressions;

namespace Inspection.Drawings;

/// <param name="DrawnArea">The area written on the drawing (m²), largest of the tag's numbers; null when there is none.</param>
/// <param name="FoundArea">Floor area inside the found borders, without walls.</param>
public sealed record Apartment(string Number, IReadOnlyList<Pt> Outline, double? DrawnArea, double FoundArea)
{
    public bool AreaAgrees => DrawnArea is { } d && Math.Abs(FoundArea - d) <= Math.Max(5, d * 0.12);   // window recesses and shafts are counted differently
}

/// <summary>
/// Finds apartments on a plan that has no apartment outlines, only number tags (often beside the building, with a leader
/// line into the apartment) and walls. Works on a 5 cm grid: first the corridor is filled, stopping at anything as narrow
/// as a door; then every apartment spreads from its tag until it meets walls, the corridor or a neighbour.
/// The area on the tag tells whether the result is right. All coordinates are metres.
/// </summary>
public static partial class ApartmentFinder
{
    private const double Cell = 0.05;
    private const double DoorHalfWidth = 0.7;
    /// <summary>Crossing one drawn line counts as this many metres: a threshold is cheap, a window (many lines) is not.</summary>
    private const float LineCost = 1;
    /// <summary>Farther than this from its tag, counted that way, is not the same apartment.</summary>
    private const float Reach = 28;
    private const float CorridorHandicap = 14;

    public sealed record Input(IReadOnlyList<Shape> Walls, IReadOnlyList<IReadOnlyList<Pt>> Lines, IReadOnlyList<(string Text, Pt At)> Texts);
    private sealed record Tag(string Number, Pt At, Box Box, double? Area);

    /// <returns>Empty when the plan has no tags or no filled walls, so another method must be used.</returns>
    public static List<Apartment> Find(Input input, List<string>? problems = null)
    {
        var tags = Tags(input.Texts);
        if (tags.Count < 2 || input.Walls.Count < 10) return [];
        var (seeds, leaders, pointed) = Anchors(tags, input.Lines);

        var box = Box.Of(input.Walls.SelectMany(w => w.Points))!.Value;
        var grid = new Grid(box.MinX - 3, box.MinY - 3, (int)(box.Width / Cell) + 121, (int)(box.Height / Cell) + 121);
        if ((long)grid.W * grid.H > 60_000_000) { problems?.Add("The plan is too large to find apartments on."); return []; }

        var wall = new bool[grid.Size];
        foreach (var w in input.Walls) grid.Fill(wall, w);
        var line = new bool[grid.Size];
        for (int i = 0; i < input.Lines.Count; i++) if (!leaders.Contains(i)) grid.Draw(line, input.Lines[i]);

        // Outside = reachable from the edge of the sheet without squeezing through a gap under 60 cm between any lines.
        var solid = new bool[grid.Size];
        for (int i = 0; i < solid.Length; i++) solid[i] = wall[i] || line[i];
        var room = grid.Distance(solid);
        var outside = grid.Flood(grid.Edge(), room, 0.3);
        grid.Widen(outside, 0.35, i => !solid[i]);

        // Corridor and stairs: spread from their labels through spaces wider than a door, then back up to the walls.
        var toWall = grid.Distance(wall);
        var labels = input.Texts.Where(t => CommonSpace().IsMatch(t.Text)).Select(t => t.At).Where(box.Contains).ToList();
        var common = grid.Flood(labels.Select(l => grid.Nearest(l, 1.5, i => toWall[i] >= DoorHalfWidth && !outside[i])).OfType<int>(), toWall, DoorHalfWidth, outside, line, 3);
        grid.Widen(common, DoorHalfWidth, i => !wall[i] && !outside[i]);
        if (labels.Count == 0) problems?.Add("No corridor label was found, so apartment borders near the entrance doors may be off.");

        // All apartments spread at the same speed; lines (windows, thresholds) slow them down, walls and the corridor stop them.
        var owner = new int[grid.Size];
        Array.Fill(owner, -1);
        var queue = new PriorityQueue<(int Cell, int Owner), float>();
        for (int s = 0; s < tags.Count; s++)
            if (grid.Nearest(seeds[s], 0.6, i => !wall[i] && !outside[i] && !common[i]) is { } start) queue.Enqueue((start, s), 0);
            else problems?.Add($"The tag of {tags[s].Number} does not point into an apartment.");
        // Shafts and technical rooms compete for space too, so that no apartment takes them; they belong to nobody.
        foreach (var t in input.Texts.Where(t => ServiceRoom().IsMatch(t.Text) && box.Contains(t.At)))
            if (grid.Nearest(t.At, 0.8, i => !wall[i] && !outside[i] && !common[i]) is { } start) queue.Enqueue((start, tags.Count), 0);
        // The corridor competes as well, with a handicap: rooms that open onto it and lie far from every tag (plant rooms,
        // riser cupboards) stay common, while an apartment's own hallway still goes to the apartment.
        for (int i = 0; i < common.Length; i++)
            if (common[i]) foreach (var (n, _) in grid.Around(i)) if (!common[n] && !wall[n] && !outside[n]) queue.Enqueue((n, tags.Count), CorridorHandicap);
        while (queue.TryDequeue(out var next, out var cost))
        {
            if (owner[next.Cell] >= 0) continue;
            owner[next.Cell] = next.Owner;
            foreach (var (n, step) in grid.Around(next.Cell))
            {
                // Squeezing along a narrow strip (between window panes, behind cladding) is not how a room continues.
                float total = cost + (room[n] < 0.2f ? step * 5 : step) + (line[n] ? LineCost : 0);
                if (total < Reach && owner[n] < 0 && !wall[n] && !outside[n] && !common[n]) queue.Enqueue((n, next.Owner), total);
            }
        }

        var area = new double[tags.Count];
        foreach (var o in owner) if (o >= 0 && o < tags.Count) area[o] += Cell * Cell;
        grid.ClaimWalls(owner, wall, common, 0.4);   // pipes run inside walls, so each side gets its half

        var result = new List<Apartment>();
        for (int s = 0; s < tags.Count; s++)
            if (area[s] >= 5 && grid.Outline(owner, s) is { Count: >= 4 } outline)
                result.Add(new(tags[s].Number, outline, tags[s].Area, Math.Round(area[s], 1)));
        // A lone number next to an area can be anything (a parking bay); a leader or a matching area proves the tag.
        var proven = result.Where(a => pointed.Contains(tags.FindIndex(t => t.Number == a.Number)) || a.AreaAgrees).ToList();
        return proven.Count < 2 ? [] : proven;
    }

    /// <summary>A short number with one or more areas right next to it.</summary>
    private static List<Tag> Tags(IReadOnlyList<(string Text, Pt At)> texts)
    {
        var areas = texts.Select(t => (Value: AreaOf(t.Text), t.At)).Where(a => a.Value is > 0).ToList();
        var tags = new List<Tag>();
        foreach (var (text, at) in texts.Where(t => Number().IsMatch(t.Text.Trim())))
        {
            var mine = areas.Where(a => a.At.X - at.X is > -1 and < 4.5 && Math.Abs(a.At.Y - at.Y) < 1.2).ToList();
            if (mine.Count == 0 || tags.Any(t => t.At.DistanceTo(at) < 0.5)) continue;
            tags.Add(new(text.Trim(), at, Box.Of(mine.Select(m => m.At).Append(at))!.Value, mine.Max(m => m.Value)));
        }
        return tags.GroupBy(t => t.Number).Select(g => g.First()).ToList();
    }

    /// <summary>Follows each leader from the small circle in the apartment to the tag it belongs to.</summary>
    private static (List<Pt> Seeds, HashSet<int> LeaderLines, HashSet<int> Pointed) Anchors(List<Tag> tags, IReadOnlyList<IReadOnlyList<Pt>> lines)
    {
        var seeds = tags.Select(t => t.At).ToList();
        var used = new HashSet<int>();
        var ends = new Dictionary<(long, long), List<int>>();
        static (long, long) Key(Pt p) => ((long)Math.Round(p.X * 50), (long)Math.Round(p.Y * 50));
        for (int i = 0; i < lines.Count; i++)
            foreach (var p in new[] { lines[i][0], lines[i][^1] })
                (ends.TryGetValue(Key(p), out var l) ? l : ends[Key(p)] = []).Add(i);
        IEnumerable<int> At(Pt p)
        {
            var (x, y) = Key(p);
            for (long dx = -1; dx <= 1; dx++) for (long dy = -1; dy <= 1; dy++) if (ends.TryGetValue((x + dx, y + dy), out var l)) foreach (var i in l) yield return i;
        }

        var found = new List<(int Tag, Pt Anchor, double Distance, HashSet<int> Chain)>();
        for (int c = 0; c < lines.Count; c++)
        {
            if (lines[c].Count < 8 || lines[c][0].DistanceTo(lines[c][^1]) > 0.01 || Box.Of(lines[c]) is not { } b
                || b.Width is < 0.03 or > 0.4 || Math.Abs(b.Width - b.Height) > 0.02) continue;
            var center = b.Center;
            var rim = new[] { center, new(b.MinX, center.Y), new(b.MaxX, center.Y), new(center.X, b.MinY), new Pt(center.X, b.MaxY) };
            var chain = new HashSet<int>();
            var todo = new Queue<(Pt, int)>(rim.Select(p => (p, 0)));
            var reached = new List<Pt>();
            while (todo.TryDequeue(out var step))
            {
                if (step.Item2 > 4) continue;
                foreach (var i in At(step.Item1).Where(i => i != c && lines[i].Count <= 4 && chain.Add(i)).ToList())
                    foreach (var p in lines[i]) { reached.Add(p); todo.Enqueue((p, step.Item2 + 1)); }
            }
            if (chain.Count == 0)
            {
                // Some leaders stop short of their circle: accept a line that points straight at it.
                for (int i = 0; i < lines.Count; i++)
                {
                    if (lines[i].Count != 2 || lines[i][0].DistanceTo(lines[i][1]) is var len && len < 0.5) continue;
                    foreach (var (near, far) in new[] { (lines[i][0], lines[i][1]), (lines[i][1], lines[i][0]) })
                    {
                        double gap = near.DistanceTo(center);
                        double off = Math.Abs((near.X - far.X) * (far.Y - center.Y) - (far.X - center.X) * (near.Y - far.Y)) / len;
                        if (gap < 1 && off < 0.03 && far.DistanceTo(center) > len) { chain.Add(i); reached.Add(near); reached.Add(far); }
                    }
                }
                foreach (var p in reached.ToList())
                    foreach (var i in At(p).Where(i => i != c && lines[i].Count <= 4 && chain.Add(i)).ToList()) reached.AddRange(lines[i]);
            }
            if (chain.Count is 0 or > 12) continue;   // a leader is a few lines; more means we walked into the plan
            chain.Add(c);
            for (int t = 0; t < tags.Count; t++)
            {
                double d = reached.Min(p => Math.Max(0, Math.Max(tags[t].Box.MinX - p.X, p.X - tags[t].Box.MaxX)) + Math.Max(0, Math.Max(tags[t].Box.MinY - p.Y, p.Y - tags[t].Box.MaxY)));
                if (d < 3) found.Add((t, center, d, chain));
            }
        }
        var done = new HashSet<int>();
        var taken = new HashSet<Pt>();
        foreach (var f in found.OrderBy(f => f.Distance))
        {
            if (done.Contains(f.Tag) || !taken.Add(f.Anchor)) continue;
            done.Add(f.Tag);
            seeds[f.Tag] = f.Anchor;
            used.UnionWith(f.Chain);
        }
        return (seeds, used, done);
    }

    internal static double? AreaOf(string text) => Area().Match(text.Trim()) is { Success: true } m
        && double.TryParse(m.Groups[1].Value.Replace(',', '.'), CultureInfo.InvariantCulture, out var v) ? v : null;

    [GeneratedRegex(@"^(?:s\s*=\s*)?(\d{1,5}(?:[.,]\d{1,2})?)\s*(?:m2|m²|მ2|მ²|კვ\.?\s*მ\.?|м2|м²)$", RegexOptions.IgnoreCase)] private static partial Regex Area();
    [GeneratedRegex(@"^(?:N|№|#)?\s*\d{1,4}\s*[\p{L}]?$")] private static partial Regex Number();
    [GeneratedRegex(@"corridor|stair|lobby|hallway|elevator|\blift|დერეფან|კიბ|უჯრედ|ლიფტ|ფოიე|ჰოლი|коридор|лестни|лифт|холл", RegexOptions.IgnoreCase)] private static partial Regex CommonSpace();

    [GeneratedRegex(@"shaft|tech|შახტ|ტექნიკ|шахт|технич", RegexOptions.IgnoreCase)] private static partial Regex ServiceRoom();

    private sealed class Grid(double x0, double y0, int w, int h)
    {
        public int W => w;
        public int H => h;
        public int Size => w * h;
        private static readonly float Straight = (float)Cell, Diagonal = (float)(Cell * Math.Sqrt(2));

        private (int X, int Y) CellOf(Pt p) => ((int)Math.Floor((p.X - x0) / Cell), (int)Math.Floor((p.Y - y0) / Cell));

        public void Fill(bool[] map, Shape shape)
        {
            var rings = shape.Holes.Prepend(shape.Points).ToList();
            var box = Box.Of(shape.Points)!.Value;
            var (_, bottom) = CellOf(new(box.MinX, box.MinY));
            var (_, top) = CellOf(new(box.MaxX, box.MaxY));
            var cross = new List<double>();
            for (int y = Math.Max(0, bottom); y <= Math.Min(h - 1, top); y++)
            {
                double py = y0 + (y + 0.5) * Cell;
                cross.Clear();
                foreach (var r in rings)
                    for (int i = 0, j = r.Count - 1; i < r.Count; j = i++)
                        if (r[i].Y > py != r[j].Y > py) cross.Add((r[j].X - r[i].X) * (py - r[i].Y) / (r[j].Y - r[i].Y) + r[i].X);
                cross.Sort();
                for (int i = 0; i + 1 < cross.Count; i += 2)
                    for (int x = Math.Max(0, (int)((cross[i] - x0) / Cell)); x <= Math.Min(w - 1, (int)((cross[i + 1] - x0) / Cell)); x++) map[y * w + x] = true;
            }
        }

        public void Draw(bool[] map, IReadOnlyList<Pt> line)
        {
            for (int i = 1; i < line.Count; i++)
            {
                int n = Math.Max(1, (int)Math.Ceiling(line[i - 1].DistanceTo(line[i]) / (Cell * 0.5)));
                for (int k = 0; k <= n; k++)
                {
                    var (x, y) = CellOf(Pt.Lerp(line[i - 1], line[i], (double)k / n));
                    if (x >= 0 && y >= 0 && x < w && y < h) map[y * w + x] = true;
                }
            }
        }

        public IEnumerable<(int Cell, float Step)> Around(int i)
        {
            int x = i % w, y = i / w;
            for (int dy = -1; dy <= 1; dy++)
                for (int dx = -1; dx <= 1; dx++)
                    if ((dx != 0 || dy != 0) && x + dx >= 0 && x + dx < w && y + dy >= 0 && y + dy < h)
                        yield return (i + dy * w + dx, dx == 0 || dy == 0 ? Straight : Diagonal);
        }

        private IEnumerable<int> Beside(int i)
        {
            int x = i % w;
            if (x > 0) yield return i - 1;
            if (x < w - 1) yield return i + 1;
            if (i >= w) yield return i - w;
            if (i < w * (h - 1)) yield return i + w;
        }

        public IEnumerable<int> Edge() => Enumerable.Range(0, w).SelectMany(x => new[] { x, (h - 1) * w + x }).Concat(Enumerable.Range(0, h).SelectMany(y => new[] { y * w, y * w + w - 1 }));

        /// <summary>Distance in metres to the nearest marked cell (two-pass chamfer).</summary>
        public float[] Distance(bool[] from)
        {
            var d = new float[Size];
            for (int i = 0; i < d.Length; i++) d[i] = from[i] ? 0 : 1e6f;
            for (int i = 0; i < d.Length; i++) foreach (var (n, s) in Around(i)) if (n < i && d[n] + s < d[i]) d[i] = d[n] + s;
            for (int i = d.Length - 1; i >= 0; i--) foreach (var (n, s) in Around(i)) if (n > i && d[n] + s < d[i]) d[i] = d[n] + s;
            return d;
        }

        /// <param name="lines">With <paramref name="maxLines"/>: crossing a few lines is fine (a beam above), many are glazing.</param>
        public bool[] Flood(IEnumerable<int> from, float[] clearance, double min, bool[]? blocked = null, bool[]? lines = null, int maxLines = 0)
        {
            var seen = new bool[Size];
            var todo = new PriorityQueue<int, int>();   // fewest lines crossed first
            foreach (var i in from) if (clearance[i] >= min && blocked?[i] != true) todo.Enqueue(i, 0);
            while (todo.TryDequeue(out var i, out var crossed))
            {
                if (seen[i]) continue;
                seen[i] = true;
                foreach (var n in Beside(i))
                {
                    int c = crossed + (lines?[n] == true ? 1 : 0);
                    if (!seen[n] && clearance[n] >= min && blocked?[n] != true && c <= maxLines) todo.Enqueue(n, c);
                }
            }
            return seen;
        }

        public void Widen(bool[] map, double metres, Func<int, bool> allowed)
        {
            var edge = new List<int>();
            for (int i = 0; i < map.Length; i++) if (map[i]) edge.Add(i);
            for (int step = (int)(metres / Cell); step > 0; step--)
            {
                var next = new List<int>();
                foreach (var i in edge) foreach (var n in Beside(i)) if (!map[n] && allowed(n)) { map[n] = true; next.Add(n); }
                edge = next;
            }
        }

        public void ClaimWalls(int[] owner, bool[] wall, bool[] common, double metres)
        {
            const int Common = -2;
            var edge = new List<int>();
            for (int i = 0; i < owner.Length; i++) { if (common[i]) owner[i] = Common; if (owner[i] != -1) edge.Add(i); }
            for (int step = (int)(metres / Cell); step > 0; step--)
            {
                var next = new List<int>();
                foreach (var i in edge) foreach (var n in Beside(i)) if (owner[n] == -1 && wall[n]) { owner[n] = owner[i]; next.Add(n); }
                edge = next;
            }
        }

        public int? Nearest(Pt p, double within, Func<int, bool> good)
        {
            var (cx, cy) = CellOf(p);
            int r = (int)(within / Cell);
            int? best = null; int bestDistance = int.MaxValue;
            for (int y = Math.Max(0, cy - r); y <= Math.Min(h - 1, cy + r); y++)
                for (int x = Math.Max(0, cx - r); x <= Math.Min(w - 1, cx + r); x++)
                {
                    int d = (x - cx) * (x - cx) + (y - cy) * (y - cy);
                    if (d < bestDistance && d <= r * r && good(y * w + x)) { best = y * w + x; bestDistance = d; }
                }
            return best;
        }

        /// <summary>The outer border of one owner's largest connected area, as a simplified polygon.</summary>
        public List<Pt>? Outline(int[] owner, int id)
        {
            // Walk the edges between inside and outside cells, keeping the inside on the left.
            var next = new Dictionary<(int X, int Y), List<(int X, int Y)>>();
            void Edge(int ax, int ay, int bx, int by) => (next.TryGetValue((ax, ay), out var l) ? l : next[(ax, ay)] = []).Add((bx, by));
            bool In(int x, int y) => x >= 0 && y >= 0 && x < w && y < h && owner[y * w + x] == id;
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    if (owner[y * w + x] != id) continue;
                    if (!In(x, y - 1)) Edge(x, y, x + 1, y);
                    if (!In(x + 1, y)) Edge(x + 1, y, x + 1, y + 1);
                    if (!In(x, y + 1)) Edge(x + 1, y + 1, x, y + 1);
                    if (!In(x - 1, y)) Edge(x, y + 1, x, y);
                }
            List<Pt>? best = null; double bestArea = 0;
            while (next.Count > 0)
            {
                var start = next.Keys.First();
                var loop = new List<Pt>();
                var at = start;
                do
                {
                    loop.Add(new(x0 + at.X * Cell, y0 + at.Y * Cell));
                    if (!next.TryGetValue(at, out var options)) break;
                    var to = options[^1];
                    options.RemoveAt(options.Count - 1);
                    if (options.Count == 0) next.Remove(at);
                    at = to;
                } while (at != start);
                double area = loop.Count < 4 ? 0 : Geo.Area(loop);
                if (area > bestArea) { bestArea = area; best = loop; }
            }
            if (best is null) return null;
            // Split at the farthest point, so a closed loop has two proper ends to simplify between.
            int far = Enumerable.Range(0, best.Count).MaxBy(i => best[i].DistanceTo(best[0]));
            var a = Geo.Simplify(best.Take(far + 1).ToList(), 0.08);
            var b = Geo.Simplify(best.Skip(far).Append(best[0]).ToList(), 0.08);
            return [.. a, .. b.Skip(1).SkipLast(1)];
        }
    }
}
