namespace Inspection.Drawings;

/// <summary>
/// One kind of planned work in one place: "Heating pipe Ø32, flat 12, 18.4 m" or "Radiator, flat 12, 4 pcs".
/// </summary>
/// <param name="FlatId">Null = common area (outside every flat).</param>
/// <param name="Lines">Paths in metres on the floor, for pipes and cables.</param>
/// <param name="Points">[x, y, x, y, …] one position per piece. Empty for fittings, which are only counted.</param>
public sealed record PlannedElement(Guid? FlatId, Guid? RoomId, string System, string Type, string Name, string Unit, double Quantity,
    IReadOnlyList<double[]> Lines, double[] Points)
{
    /// <summary>Recognises the same work in another revision of the drawing, within one place.</summary>
    public string Key => $"{System}|{Type}|{Name}|{Unit}";
}

/// <summary>Divides a floor's pipes, cables and devices between its flats and rooms.</summary>
public static class ElementAssigner
{
    /// <summary>A pipe that only brushes past a border is not work in that flat.</summary>
    private const double ScrapMetres = 0.3;

    public static List<PlannedElement> Assign(DraftFloor floor)
    {
        var flats = Areas(floor.Flats);
        var rooms = Areas(floor.Rooms);
        var borders = flats.Concat(rooms).SelectMany(a => a.Rings).ToList();
        var places = new List<(Guid? Flat, Guid? Room)> { (null, null) };
        var index = new Dictionary<(Guid?, Guid?), int> { [(null, null)] = 0 };

        int PlaceAt(Pt p)
        {
            // Where outlines overlap the smallest one wins. A room counts only inside its flat.
            Guid? flat = flats.FirstOrDefault(a => a.Contains(p))?.Id;
            var key = (flat, flat is null ? null : rooms.FirstOrDefault(a => a.Contains(p))?.Id);
            if (!index.TryGetValue(key, out var i)) { index[key] = i = places.Count; places.Add(key); }
            return i;
        }

        var sums = new Dictionary<(int Place, string System, string Type, string Name, string Unit), (double Qty, List<double[]> Lines, List<double> Points)>();
        (double Qty, List<double[]> Lines, List<double> Points) Get((int, string, string, string, string) key) => sums.TryGetValue(key, out var v) ? v : (0, [], []);

        foreach (var run in floor.Runs)
        {
            var line = Points(run.P);
            double drawn = Geo.Length(line);
            if (drawn < 0.002)
            {
                var up = (PlaceAt(line[0]), run.System, run.Type, run.Name, "m");
                var (sum, lines, points) = Get(up);
                points.AddRange([line[0].X, line[0].Y]);
                sums[up] = (sum + run.Length, lines, points);
                continue;
            }
            foreach (var (place, part) in Geo.Split(line, borders, PlaceAt))
            {
                var key = (place, run.System, run.Type, run.Name, "m");
                var (sum, lines, points) = Get(key);
                lines.Add(part.SelectMany(p => new[] { Math.Round(p.X, 3), Math.Round(p.Y, 3) }).ToArray());
                sums[key] = (sum + run.Length * Geo.Length(part) / drawn, lines, points);
            }
        }
        foreach (var piece in floor.Pieces)
        {
            var key = (PlaceAt(new(piece.X, piece.Y)), piece.System, piece.Type, piece.Name, "pcs");
            var (sum, lines, points) = Get(key);
            if (piece.Type != ElementTypes.Fittings) points.AddRange([piece.X, piece.Y]);
            sums[key] = (sum + 1, lines, points);
        }

        return sums.Where(s => s.Value.Qty >= ScrapMetres).Select(s => new PlannedElement(places[s.Key.Place].Flat, places[s.Key.Place].Room,
                s.Key.System, s.Key.Type, s.Key.Name, s.Key.Unit, Math.Round(s.Value.Qty, s.Key.Unit == "m" ? 1 : 0), s.Value.Lines, [.. s.Value.Points]))
            .OrderBy(e => e.System, StringComparer.Ordinal).ThenBy(e => e.Name, StringComparer.Ordinal).ToList();
    }

    /// <summary>Which flat a room lies in, by its label point.</summary>
    public static Guid? FlatOf(DraftFloor floor, DraftPlace room) => Areas(floor.Flats).FirstOrDefault(a => a.Contains(new(room.LabelX, room.LabelY)))?.Id;

    private sealed record Area(Guid Id, List<List<Pt>> Rings)
    {
        public bool Contains(Pt p) => Rings.Any(r => Geo.Inside(p, r));
    }

    private static List<Area> Areas(IReadOnlyList<DraftPlace> places) =>
        places.Select(p => new Area(p.Id, p.Outline.Select(Points).ToList())).OrderBy(a => a.Rings.Sum(Geo.Area)).ToList();

    internal static List<Pt> Points(double[] p) => Enumerable.Range(0, p.Length / 2).Select(i => new Pt(p[2 * i], p[2 * i + 1])).ToList();
}

/// <summary>Corrections to outlines a supervisor can make in review.</summary>
public static class PlaceEditing
{
    /// <summary>One place out of several: keeps the first one's name, label and link.</summary>
    public static DraftPlace Merge(IReadOnlyList<DraftPlace> places) => places[0] with
    {
        Outline = places.SelectMany(p => p.Outline).ToList(),
        Area = Math.Round(places.Sum(p => p.Area), 1),
        DrawnArea = null,
        Name = places.Select(p => p.Name).FirstOrDefault(n => n.Length > 0) ?? "",
    };

    /// <summary>Cuts a place along the line a–b. Null when the line does not divide it. The larger part keeps the name.</summary>
    public static (DraftPlace Kept, DraftPlace New)? Split(DraftPlace place, Pt a, Pt b)
    {
        if (a.DistanceTo(b) < 0.01) return null;
        var left = new List<double[]>();
        var right = new List<double[]>();
        foreach (var ring in place.Outline.Select(ElementAssigner.Points))
        {
            if (HalfPlane(ring, a, b, 1) is { } l) left.Add(l);
            if (HalfPlane(ring, a, b, -1) is { } r) right.Add(r);
        }
        if (left.Count == 0 || right.Count == 0) return null;
        double AreaOf(List<double[]> rings) => Math.Round(rings.Sum(r => Geo.Area(ElementAssigner.Points(r))), 1);
        if (AreaOf(left) < AreaOf(right)) (left, right) = (right, left);
        DraftPlace With(DraftPlace p, List<double[]> rings)
        {
            var at = Geo.PointInside(ElementAssigner.Points(rings.MaxBy(r => Geo.Area(ElementAssigner.Points(r)))!));
            return p with { Outline = rings, Area = AreaOf(rings), DrawnArea = null, LabelX = Math.Round(at.X, 3), LabelY = Math.Round(at.Y, 3) };
        }
        return (With(place, left), With(new DraftPlace(Guid.CreateVersion7(), "", [], 0, 0, 0, null), right));
    }

    /// <summary>The part of a ring on one side of a line (Sutherland–Hodgman).</summary>
    private static double[]? HalfPlane(List<Pt> ring, Pt a, Pt b, int sign)
    {
        double Side(Pt p) => sign * ((b.X - a.X) * (p.Y - a.Y) - (b.Y - a.Y) * (p.X - a.X));
        var result = new List<Pt>();
        for (int i = 0, j = ring.Count - 1; i < ring.Count; j = i++)
        {
            double from = Side(ring[j]), to = Side(ring[i]);
            if (from >= 0 != to >= 0) result.Add(Pt.Lerp(ring[j], ring[i], from / (from - to)));
            if (to >= 0) result.Add(ring[i]);
        }
        return result.Count >= 3 && Geo.Area(result) >= 0.5 ? result.SelectMany(p => new[] { Math.Round(p.X, 3), Math.Round(p.Y, 3) }).ToArray() : null;
    }
}
