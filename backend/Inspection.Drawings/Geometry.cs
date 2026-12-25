namespace Inspection.Drawings;

public readonly record struct Pt(double X, double Y)
{
    public double DistanceTo(Pt o) => Math.Sqrt((X - o.X) * (X - o.X) + (Y - o.Y) * (Y - o.Y));
    public static Pt Lerp(Pt a, Pt b, double t) => new(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t);
}

/// <summary>2D affine transform: x' = A·x + C·y + E, y' = B·x + D·y + F.</summary>
public readonly record struct Affine(double A, double B, double C, double D, double E, double F)
{
    public static readonly Affine Identity = new(1, 0, 0, 1, 0, 0);
    public Pt Apply(Pt p) => new(A * p.X + C * p.Y + E, B * p.X + D * p.Y + F);
    /// <summary>Apply <paramref name="inner"/> first, then this.</summary>
    public Affine Compose(Affine inner) => new(
        A * inner.A + C * inner.B, B * inner.A + D * inner.B,
        A * inner.C + C * inner.D, B * inner.C + D * inner.D,
        A * inner.E + C * inner.F + E, B * inner.E + D * inner.F + F);
    public double Scale => Math.Sqrt(Math.Abs(A * D - B * C));
    public double Rotation => Math.Atan2(B, A);
}

public readonly record struct Box(double MinX, double MinY, double MaxX, double MaxY)
{
    public double Width => MaxX - MinX;
    public double Height => MaxY - MinY;
    public Pt Center => new((MinX + MaxX) / 2, (MinY + MaxY) / 2);
    public bool Contains(Pt p) => p.X >= MinX && p.X <= MaxX && p.Y >= MinY && p.Y <= MaxY;

    public static Box? Of(IEnumerable<Pt> points)
    {
        double x0 = double.MaxValue, y0 = double.MaxValue, x1 = double.MinValue, y1 = double.MinValue;
        foreach (var p in points) { x0 = Math.Min(x0, p.X); y0 = Math.Min(y0, p.Y); x1 = Math.Max(x1, p.X); y1 = Math.Max(y1, p.Y); }
        return x0 > x1 ? null : new Box(x0, y0, x1, y1);
    }
}

public static class Geo
{
    public static double Length(IReadOnlyList<Pt> line)
    {
        double sum = 0;
        for (int i = 1; i < line.Count; i++) sum += line[i - 1].DistanceTo(line[i]);
        return sum;
    }

    public static double Area(IReadOnlyList<Pt> polygon)
    {
        double sum = 0;
        for (int i = 0, j = polygon.Count - 1; i < polygon.Count; j = i++)
            sum += (polygon[j].X + polygon[i].X) * (polygon[j].Y - polygon[i].Y);
        return Math.Abs(sum / 2);
    }

    /// <summary>A point well inside a polygon, for its label: the middle of the widest stretch on a few horizontal cuts.</summary>
    public static Pt PointInside(IReadOnlyList<Pt> polygon)
    {
        var box = Box.Of(polygon)!.Value;
        Pt best = box.Center; double bestScore = -1;
        foreach (var f in new[] { 0.5, 0.4, 0.6, 0.3, 0.7, 0.2, 0.8 })
        {
            double y = box.MinY + box.Height * f + 1e-6;
            var xs = new List<double>();
            for (int i = 0, j = polygon.Count - 1; i < polygon.Count; j = i++)
                if (polygon[i].Y > y != polygon[j].Y > y)
                    xs.Add((polygon[j].X - polygon[i].X) * (y - polygon[i].Y) / (polygon[j].Y - polygon[i].Y) + polygon[i].X);
            xs.Sort();
            for (int i = 0; i + 1 < xs.Count; i += 2)
                if ((xs[i + 1] - xs[i]) * (1 - Math.Abs(f - 0.5)) is var score && score > bestScore) { bestScore = score; best = new((xs[i] + xs[i + 1]) / 2, y); }
        }
        return best;
    }

    /// <summary>Drops points that do not change a line's shape by more than the tolerance (Douglas-Peucker).</summary>
    public static List<Pt> Simplify(IReadOnlyList<Pt> line, double tolerance)
    {
        if (line.Count < 3) return [.. line];
        var keep = new bool[line.Count];
        keep[0] = keep[^1] = true;
        var todo = new Stack<(int, int)>([(0, line.Count - 1)]);
        while (todo.TryPop(out var range))
        {
            var (a, b) = range;
            double max = tolerance; int at = -1;
            for (int i = a + 1; i < b; i++)
            {
                double len = line[a].DistanceTo(line[b]);
                double d = len < 1e-9 ? line[i].DistanceTo(line[a])
                    : Math.Abs((line[b].X - line[a].X) * (line[a].Y - line[i].Y) - (line[a].X - line[i].X) * (line[b].Y - line[a].Y)) / len;
                if (d > max) { max = d; at = i; }
            }
            if (at < 0) continue;
            keep[at] = true;
            todo.Push((a, at)); todo.Push((at, b));
        }
        return line.Where((_, i) => keep[i]).ToList();
    }

    public static bool Inside(Pt p, IReadOnlyList<Pt> polygon)
    {
        bool inside = false;
        for (int i = 0, j = polygon.Count - 1; i < polygon.Count; j = i++)
        {
            var (a, b) = (polygon[i], polygon[j]);
            if (a.Y > p.Y != b.Y > p.Y && p.X < (b.X - a.X) * (p.Y - a.Y) / (b.Y - a.Y) + a.X) inside = !inside;
        }
        return inside;
    }

    /// <summary>Where segment a→b crosses c→d, as a fraction of a→b. Null when it does not.</summary>
    public static double? Crossing(Pt a, Pt b, Pt c, Pt d)
    {
        double rx = b.X - a.X, ry = b.Y - a.Y, sx = d.X - c.X, sy = d.Y - c.Y;
        double den = rx * sy - ry * sx;
        if (Math.Abs(den) < 1e-12) return null;
        double t = ((c.X - a.X) * sy - (c.Y - a.Y) * sx) / den;
        double u = ((c.X - a.X) * ry - (c.Y - a.Y) * rx) / den;
        return t is > 0 and < 1 && u is >= 0 and <= 1 ? t : null;
    }

    /// <summary>The parts of a line inside a rectangle (a floor plan's region on a sheet with several plans).</summary>
    public static List<List<Pt>> Clip(IReadOnlyList<Pt> line, Box box)
    {
        var corners = new Pt[] { new(box.MinX, box.MinY), new(box.MaxX, box.MinY), new(box.MaxX, box.MaxY), new(box.MinX, box.MaxY) };
        return Split(line, [corners], p => box.Contains(p) ? 0 : -1).Where(x => x.Owner == 0).Select(x => x.Line).ToList();
    }

    /// <summary>
    /// Cuts a line wherever it crosses a polygon edge and says who owns each piece (decided at the piece's middle),
    /// joining neighbours with the same owner. This is how a pipe is divided between apartments.
    /// </summary>
    public static List<(int Owner, List<Pt> Line)> Split(IReadOnlyList<Pt> line, IReadOnlyList<IReadOnlyList<Pt>> polygons, Func<Pt, int> ownerOf)
    {
        var result = new List<(int, List<Pt>)>();
        var cuts = new List<double>();
        for (int i = 1; i < line.Count; i++)
        {
            Pt a = line[i - 1], b = line[i];
            if (a == b) continue;
            cuts.Clear();
            cuts.Add(0); cuts.Add(1);
            foreach (var poly in polygons)
                for (int k = 0, j = poly.Count - 1; k < poly.Count; j = k++)
                    if (Crossing(a, b, poly[j], poly[k]) is { } t) cuts.Add(t);
            cuts.Sort();
            for (int c = 1; c < cuts.Count; c++)
            {
                if (cuts[c] - cuts[c - 1] < 1e-9) continue;
                Pt p = Pt.Lerp(a, b, cuts[c - 1]), q = Pt.Lerp(a, b, cuts[c]);
                int owner = ownerOf(Pt.Lerp(p, q, 0.5));
                if (result.Count > 0 && result[^1].Item1 == owner && result[^1].Item2[^1].DistanceTo(p) < 1e-9) result[^1].Item2.Add(q);
                else result.Add((owner, [p, q]));
            }
        }
        return result;
    }
}
