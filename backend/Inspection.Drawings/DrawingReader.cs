using ACadSharp;
using ACadSharp.Entities;
using ACadSharp.IO;
using ACadSharp.Tables;
using ACadSharp.Types.Units;
using System.Globalization;
using System.Text.RegularExpressions;

namespace Inspection.Drawings;

public enum ShapeKind { Line, Block, Text, Fill }

/// <summary>One thing on the drawing, flattened out of nested blocks. Coordinates are drawing units.</summary>
/// <param name="Points">Line: the path. Block and text: one insertion point (a block's is the middle of its content).</param>
/// <param name="Width">Line: polyline width or pipe diameter. Block: size along X before rotation.</param>
/// <param name="Depth">Block: size along Y before rotation.</param>
public sealed record Shape(ShapeKind Kind, string Layer, IReadOnlyList<Pt> Points, bool Closed, string? Text,
    double Width, double Depth, double Rotation)
{
    /// <summary>Height of each point, where the designer drew in 3D. Null = flat. A riser has one place and two heights.</summary>
    public IReadOnlyList<double>? Z { get; init; }
    /// <summary>Fill (hatched area): openings in the outline given by <see cref="Points"/>.</summary>
    public IReadOnlyList<IReadOnlyList<Pt>> Holes { get; init; } = [];

    /// <summary>A line without thickness or height: could be a pipe or part of a picture. Pipe programs always give one of the two.</summary>
    public bool IsPlainLine => Kind == ShapeKind.Line && Width <= 0 && Z is null;
}

public sealed record DrawingContent(
    IReadOnlyList<Shape> Shapes, double? UnitToMetres, IReadOnlyDictionary<string, bool> LayerVisible, IReadOnlyList<string> Warnings);

/// <summary>Reads DWG (R14 to 2018 format) and DXF into plain shapes. Knows nothing about what the layers mean.</summary>
public static partial class DrawingReader
{
    /// <summary>What pipe programs (MagiCAD and others) draw bends and tees as; they have no name of their own.</summary>
    public const string Fitting = "Fitting (bend, tee, reducer)";

    private const int MaxDepth = 8;
    private const int MaxShapes = 2_000_000;
    /// <summary>A block larger than this is a nested drawing (a whole plan as one block or xref), not a device.</summary>
    private const double DeviceMaxMetres = 6;

    public static DrawingContent Read(string path)
    {
        var notes = new List<string>();
        CadDocument doc = Path.GetExtension(path).Equals(".dxf", StringComparison.OrdinalIgnoreCase)
            ? DxfReader.Read(path, Note)
            : DwgReader.Read(path, Note);
        return Flatten(doc, notes);

        void Note(object sender, NotificationEventArgs e)
        {
            // Colour-book entries and the like do not matter here and come by the dozen.
            if (e.NotificationType == NotificationType.Error && !e.Message.Contains("COLOR", StringComparison.OrdinalIgnoreCase)
                && !notes.Contains(e.Message) && notes.Count < 10) notes.Add(e.Message);
        }
    }

    public static DrawingContent Flatten(CadDocument doc, List<string>? notes = null)
    {
        var walker = new Walker(UnitToMetres(doc.Header.InsUnits), doc);
        walker.Visit(doc.ModelSpace.Entities, Affine.Identity, 0, null, 0);
        walker.FinishRisers();

        var warnings = new List<string>(notes ?? []);
        if (walker.Unreadable.Count > 0)
            warnings.Add("Objects that could not be read and are missing below: "
                + string.Join(", ", walker.Unreadable.Select(u => $"{u.Value} × {u.Key}"))
                + ". If these are pipes or ducts (AutoCAD MEP objects), ask the designer to export with EXPORTTOAUTOCAD.");
        foreach (var x in walker.MissingXrefs) warnings.Add($"Linked drawing '{x}' is not included in this file. Ask for a bound (BIND) copy.");
        if (walker.Truncated) warnings.Add($"Only the first {MaxShapes:N0} objects were read.");
        return new DrawingContent(walker.Shapes, walker.Unit,
            doc.Layers.GroupBy(l => l.Name).ToDictionary(g => g.Key, g => g.All(l => l.IsOn && !l.Flags.HasFlag(LayerFlags.Frozen))), warnings);
    }

    private static double? UnitToMetres(UnitsType units) => units switch
    {
        UnitsType.Millimeters => 0.001,
        UnitsType.Centimeters => 0.01,
        UnitsType.Decimeters => 0.1,
        UnitsType.Meters => 1,
        UnitsType.Inches => 0.0254,
        UnitsType.Feet => 0.3048,
        _ => null,
    };

    private sealed class Walker(double? unit, CadDocument doc)
    {
        public List<Shape> Shapes { get; } = [];
        public Dictionary<string, int> Unreadable { get; } = [];
        public HashSet<string> MissingXrefs { get; } = [];
        public bool Truncated { get; private set; }
        public double? Unit { get; } = unit ?? Guess(doc);
        private readonly Dictionary<BlockRecord, Box?> _extents = [];

        /// <summary>No unit in the file: plans are tens of metres wide, so thousands means millimetres.</summary>
        private static double? Guess(CadDocument doc)
        {
            var box = Box.Of(doc.ModelSpace.Entities.OfType<Line>().Take(5000).Select(l => new Pt(l.StartPoint.X, l.StartPoint.Y)));
            return box is null ? null : Math.Max(box.Value.Width, box.Value.Height) > 2000 ? 0.001 : null;
        }

        public void Visit(IEnumerable<Entity> entities, Affine m, double z, string? parentLayer, int depth)
        {
            foreach (var e in entities)
            {
                if (Shapes.Count >= MaxShapes) { Truncated = true; return; }
                if (e.IsInvisible) continue;
                // Things on layer 0 inside a block take the layer of the block's insertion.
                var layer = e.Layer?.Name ?? "0";
                if (layer == "0" && parentLayer is not null) layer = parentLayer;

                if (e is Insert ins) { VisitInsert(ins, m, z, layer, depth); continue; }
                if (e is Hatch hatch) { VisitHatch(hatch, m, layer); continue; }
                if (TextOf(e) is { } text)
                {
                    if (!string.IsNullOrWhiteSpace(text.Value))
                        Shapes.Add(new(ShapeKind.Text, layer, [m.Apply(text.At)], false, Decode(text.Value), 0, 0, 0));
                    continue;
                }
                if (PathOf(e) is { } path)
                {
                    var pts = path.Points.Select(m.Apply).ToList();
                    if (pts.Count > 1 && pts.All(p => double.IsFinite(p.X) && double.IsFinite(p.Y)))
                        Shapes.Add(new(ShapeKind.Line, layer, pts, path.Closed, null, path.Width * m.Scale, 0, 0) { Z = HeightsOf(e, z) });
                    continue;
                }
                // Annotation and fills are expected and unimportant; anything else the reader does not know is reported.
                if (e is ProxyEntity or UnknownEntity)
                {
                    var name = string.IsNullOrEmpty(e.ObjectName) ? e.GetType().Name : e.ObjectName;
                    Unreadable[name] = Unreadable.GetValueOrDefault(name) + 1;
                }
            }
        }

        private void VisitInsert(Insert ins, Affine m, double z, string layer, int depth)
        {
            var block = ins.Block;
            if (block is null) return;
            if (block.Flags.HasFlag(ACadSharp.Blocks.BlockTypeFlags.XRef) && !block.Entities.Any()) { MissingXrefs.Add(block.Name); return; }

            double cos = Math.Cos(ins.Rotation), sin = Math.Sin(ins.Rotation);
            double flip = ins.Normal.Z < 0 ? -1 : 1;
            var basePoint = block.BlockEntity?.BasePoint ?? default;
            for (int col = 0; col < Math.Max(1, (int)ins.ColumnCount); col++)
                for (int row = 0; row < Math.Max(1, (int)ins.RowCount); row++)
                {
                    double dx = col * ins.ColumnSpacing, dy = row * ins.RowSpacing;
                    var place = new Affine(flip * cos * ins.XScale, sin * ins.XScale, flip * -sin * ins.YScale, cos * ins.YScale,
                        flip * (ins.InsertPoint.X + cos * dx - sin * dy), ins.InsertPoint.Y + sin * dx + cos * dy);
                    var t = m.Compose(place).Compose(new Affine(1, 0, 0, 1, -basePoint.X, -basePoint.Y));

                    double z2 = z + ins.InsertPoint.Z - basePoint.Z * ins.ZScale;
                    if (TryPipe(block, t, z2, layer)) continue;

                    var box = ExtentsOf(block, 0);
                    double w = (box?.Width ?? 0) * Math.Abs(ins.XScale) * m.Scale, d = (box?.Height ?? 0) * Math.Abs(ins.YScale) * m.Scale;
                    if (Math.Max(w, d) * (Unit ?? 1) > DeviceMaxMetres && depth < MaxDepth)
                    {
                        Visit(block.Entities, t, z2, layer, depth + 1);
                        continue;
                    }
                    var at = box is { } b ? t.Apply(b.Center) : t.Apply(new Pt(basePoint.X, basePoint.Y));
                    if (double.IsFinite(at.X) && double.IsFinite(at.Y))
                        Shapes.Add(new(ShapeKind.Block, layer, [at], false, NameOf(block), w, d, t.Rotation) { Z = Math.Abs(z2) > 1e-6 ? [z2] : null });
                }
            // Attribute values (room numbers are often block attributes) are text on the drawing.
            foreach (var a in ins.Attributes)
                if (!string.IsNullOrWhiteSpace(a.Value))
                    Shapes.Add(new(ShapeKind.Text, a.Layer?.Name is { } l && l != "0" ? l : layer,
                        [m.Apply(new Pt(a.InsertPoint.X, a.InsertPoint.Y))], false, Decode(a.Value), 0, 0, 0));
        }

        /// <summary>Dynamic blocks are inserted as anonymous copies (*U12); use the name the designer gave.</summary>
        private static string? NameOf(BlockRecord block)
        {
            var name = block.Name.StartsWith('*') ? block.Source?.Name : block.Name;
            if (string.IsNullOrWhiteSpace(name) || name.StartsWith('*')) return null;
            if (PastedName().IsMatch(name)) return null;        // "A$C7AB94185": pasted as block, never named
            name = Decode(name[(name.LastIndexOf('$') + 1)..]).Trim('_', ' ');   // "Heating$0$Radiator" comes from a bound drawing
            return name.Length == 0 ? null : name;
        }

        private readonly Dictionary<(string Layer, long X, long Y), double> _roundMarks = [];

        private (string, long, long) PlaceOf(string layer, Pt p) => (layer, (long)Math.Round(p.X * (Unit ?? 1) * 50), (long)Math.Round(p.Y * (Unit ?? 1) * 50));

        /// <summary>
        /// MagiCAD and similar programs store every pipe piece as an unnamed block: a centre line, the pipe's two sides
        /// and often the insulation's two sides, all parallel, at the real height. Read as one pipe, not as five lines.
        /// </summary>
        private bool TryPipe(BlockRecord block, Affine t, double z, string layer)
        {
            if (!block.Name.StartsWith('*') || block.Source is not null) return false;
            var lines = new List<Line>();
            int round = 0;
            foreach (var e in block.Entities)
            {
                if (e is Line l) lines.Add(l);
                else if (e is Circle or Ellipse) round++;
                else return false;
            }
            double unit = Unit ?? 1;
            if (lines.Count == 0)
            {
                if (round == 0) return false;
                if (block.Entities.OfType<Circle>().FirstOrDefault(c => c is not Arc) is { } circle && block.Entities.Count() == 1)
                {
                    // A pipe seen from above: gives the riser in the same place its diameter.
                    _roundMarks[PlaceOf(layer, t.Apply(new(circle.Center.X, circle.Center.Y)))] = circle.Radius * 2 * t.Scale;
                    return true;
                }
                var points = block.Entities.SelectMany(e => PathOf(e)?.Points ?? []).ToList();
                if (Box.Of(points) is not { } b) return true;
                double? height = block.Entities.OfType<Ellipse>().Select(e => (double?)e.Center.Z).FirstOrDefault();
                Shapes.Add(new(ShapeKind.Block, layer, [t.Apply(b.Center)], false, Fitting, b.Width * t.Scale, b.Height * t.Scale, 0) { Z = height is { } h ? [h + z] : null });
                return true;
            }

            static double Planar(Line l) => Math.Sqrt(Math.Pow(l.EndPoint.X - l.StartPoint.X, 2) + Math.Pow(l.EndPoint.Y - l.StartPoint.Y, 2));
            if (lines.All(l => Planar(l) * unit < 0.002))
            {
                double low = lines.Min(l => Math.Min(l.StartPoint.Z, l.EndPoint.Z)) + z, high = lines.Max(l => Math.Max(l.StartPoint.Z, l.EndPoint.Z)) + z;
                var at = t.Apply(new(lines[0].StartPoint.X, lines[0].StartPoint.Y));
                if ((high - low) * unit >= 0.1)
                    Shapes.Add(new(ShapeKind.Line, layer, [at, at], false, null, 0, 0, 0) { Z = [low, high] });
                return true;
            }

            var main = lines.MaxBy(Planar)!;
            double length = Planar(main), ux = (main.EndPoint.X - main.StartPoint.X) / length, uy = (main.EndPoint.Y - main.StartPoint.Y) / length;
            double from = double.MaxValue, to = double.MinValue;
            var offsets = new List<double>();
            foreach (var l in lines.Where(l => Planar(l) * unit >= 0.002))
            {
                double dx = l.EndPoint.X - l.StartPoint.X, dy = l.EndPoint.Y - l.StartPoint.Y;
                if (Math.Abs(dx * uy - dy * ux) > 0.02 * Planar(l)) return false;   // not parallel: a symbol, not a pipe
                foreach (var p in new[] { l.StartPoint, l.EndPoint })
                {
                    double along = (p.X - main.StartPoint.X) * ux + (p.Y - main.StartPoint.Y) * uy;
                    from = Math.Min(from, along); to = Math.Max(to, along);
                }
                offsets.Add((l.StartPoint.X - main.StartPoint.X) * -uy + (l.StartPoint.Y - main.StartPoint.Y) * ux);
            }
            double middle = (offsets.Min() + offsets.Max()) / 2;
            double radius = offsets.Select(o => Math.Abs(o - middle)).Where(o => o * unit > 0.001).DefaultIfEmpty(0).Min();
            Pt On(double along) => t.Apply(new(main.StartPoint.X + ux * along - uy * middle, main.StartPoint.Y + uy * along + ux * middle));
            Shapes.Add(new(ShapeKind.Line, layer, [On(from), On(to)], false, null, radius * 2 * t.Scale, 0, 0) { Z = [main.StartPoint.Z + z, main.EndPoint.Z + z] });
            return true;
        }

        public void FinishRisers()
        {
            for (int i = 0; i < Shapes.Count; i++)
                if (Shapes[i] is { Kind: ShapeKind.Line, Width: 0, Z.Count: 2 } s && s.Points.Count == 2 && s.Points[0] == s.Points[1]
                    && _roundMarks.TryGetValue(PlaceOf(s.Layer, s.Points[0]), out var diameter))
                    Shapes[i] = s with { Width = diameter };
        }

        private void VisitHatch(Hatch hatch, Affine m, string layer)
        {
            var rings = new List<List<Pt>>();
            foreach (var path in hatch.Paths)
            {
                List<Pt> ring;
                try { ring = path.GetPoints(12).Select(p => m.Apply(new Pt(hatch.Normal.Z < 0 ? -p.X : p.X, p.Y))).ToList(); }
                catch (Exception) { continue; }   // a damaged boundary costs one fill, not the drawing
                if (ring.Count >= 3 && ring.All(p => double.IsFinite(p.X) && double.IsFinite(p.Y))) rings.Add(ring);
            }
            // Rings inside another ring are its openings.
            var outer = rings.Where(r => !rings.Any(o => o != r && Geo.Area(o) > Geo.Area(r) && Geo.Inside(r[0], o))).ToList();
            foreach (var o in outer)
                Shapes.Add(new(ShapeKind.Fill, layer, o, true, null, 0, 0, 0) { Holes = rings.Where(r => r != o && !outer.Contains(r) && Geo.Inside(r[0], o)).ToList() });
        }

        private Box? ExtentsOf(BlockRecord block, int depth)
        {
            if (_extents.TryGetValue(block, out var known)) return known;
            _extents[block] = null;   // guards against blocks that contain themselves
            if (depth > MaxDepth) return null;
            var points = new List<Pt>();
            foreach (var e in block.Entities)
            {
                if (PathOf(e) is { } path) points.AddRange(path.Points);
                else if (e is Insert { Block: not null } i && ExtentsOf(i.Block, depth + 1) is { } inner)
                {
                    double r = Math.Max(inner.Width * Math.Abs(i.XScale), inner.Height * Math.Abs(i.YScale)) / 2;
                    points.Add(new(i.InsertPoint.X - r, i.InsertPoint.Y - r));
                    points.Add(new(i.InsertPoint.X + r, i.InsertPoint.Y + r));
                }
            }
            return _extents[block] = Box.Of(points.Where(p => double.IsFinite(p.X) && double.IsFinite(p.Y)));
        }
    }

    private static IReadOnlyList<double>? HeightsOf(Entity e, double z) => e switch
    {
        Line l when Math.Abs(l.StartPoint.Z + z) > 1e-6 || Math.Abs(l.EndPoint.Z + z) > 1e-6 => [l.StartPoint.Z + z, l.EndPoint.Z + z],
        _ => null,   // polylines: one elevation at most, and rarely a meaningful one
    };

    /// <summary>"\U+10D9" → "კ". Files from other language versions store letters as codes; the backslash is sometimes lost.</summary>
    private static string Decode(string text) => UnicodeCode().Replace(text,
        m => ((char)int.Parse(m.Groups[1].ValueSpan, NumberStyles.HexNumber, CultureInfo.InvariantCulture)).ToString()).Trim();

    [GeneratedRegex(@"\\?U\+([0-9A-Fa-f]{4})")] private static partial Regex UnicodeCode();
    [GeneratedRegex(@"\$C[0-9A-Fa-f]{6,}")] private static partial Regex PastedName();

    private static (string Value, Pt At)? TextOf(Entity e) => e switch
    {
        AttributeDefinition => ("", default),   // the template, not a value
        TextEntity t => (t.Value ?? "", new Pt(t.InsertPoint.X, t.InsertPoint.Y)),
        MText m => (m.PlainText ?? "", new Pt(m.InsertPoint.X, m.InsertPoint.Y)),
        _ => null,
    };

    private sealed record PathData(IReadOnlyList<Pt> Points, bool Closed, double Width);

    private static PathData? PathOf(Entity e)
    {
        switch (e)
        {
            case Line l:
                return new([new(l.StartPoint.X, l.StartPoint.Y), new(l.EndPoint.X, l.EndPoint.Y)], false, 0);
            case LwPolyline p:
                return Polyline(p.Vertices.Select(v => (new Pt(v.Location.X, v.Location.Y), v.Bulge)).ToList(), p.IsClosed,
                    p.ConstantWidth, p.Normal.Z < 0);
            case IPolyline p:
                return Polyline(p.Vertices.Select(v => (new Pt(v.Location[0], v.Location[1]), v.Bulge)).ToList(), p.IsClosed, 0, false);
            case Arc a:
                return new(Round(a.Center.X, a.Center.Y, a.Radius, a.StartAngle, a.EndAngle <= a.StartAngle ? a.EndAngle + 2 * Math.PI : a.EndAngle,
                    a.Normal.Z < 0), false, 0);
            case Circle c:
                return new(Round(c.Center.X, c.Center.Y, c.Radius, 0, 2 * Math.PI, c.Normal.Z < 0), true, 0);
            case Ellipse el:
                return new(el.PolygonalVertexes(32).Select(v => new Pt(v.X, v.Y)).ToList(), false, 0);
            case Spline s:
                return s.TryPolygonalVertexes(32, out var pts) ? new(pts.Select(v => new Pt(v.X, v.Y)).ToList(), false, 0) : null;
            case MLine ml:
                return new(ml.Vertices.Select(v => new Pt(v.Position.X, v.Position.Y)).ToList(), false, 0);
            default:
                return null;
        }
    }

    private static PathData Polyline(List<(Pt P, double Bulge)> v, bool closed, double width, bool mirrored)
    {
        var pts = new List<Pt>();
        int last = closed ? v.Count : v.Count - 1;
        for (int i = 0; i < v.Count; i++)
        {
            pts.Add(v[i].P);
            if (i < last && Math.Abs(v[i].Bulge) > 1e-6) pts.AddRange(BulgePoints(v[i].P, v[(i + 1) % v.Count].P, v[i].Bulge));
        }
        if (closed && pts.Count > 2 && pts[0] != pts[^1]) pts.Add(pts[0]);
        return new(mirrored ? pts.Select(p => new Pt(-p.X, p.Y)).ToList() : pts, closed, width);
    }

    /// <summary>Points along a curved polyline segment. Bulge = tan(angle / 4), positive = counter-clockwise.</summary>
    private static IEnumerable<Pt> BulgePoints(Pt a, Pt b, double bulge)
    {
        double angle = 4 * Math.Atan(bulge), chord = a.DistanceTo(b);
        if (chord < 1e-9) yield break;
        double radius = chord / (2 * Math.Sin(angle / 2));   // signed
        double h = radius * Math.Cos(angle / 2);
        double ux = (b.X - a.X) / chord, uy = (b.Y - a.Y) / chord;
        double cx = (a.X + b.X) / 2 - uy * h, cy = (a.Y + b.Y) / 2 + ux * h;
        double start = Math.Atan2(a.Y - cy, a.X - cx), r = Math.Abs(radius);
        int n = Math.Clamp((int)Math.Ceiling(Math.Abs(angle) / (Math.PI / 12)), 2, 32);
        for (int i = 1; i < n; i++)
            yield return new(cx + r * Math.Cos(start + angle * i / n), cy + r * Math.Sin(start + angle * i / n));
    }

    private static List<Pt> Round(double cx, double cy, double r, double from, double to, bool mirrored)
    {
        int n = Math.Clamp((int)Math.Ceiling((to - from) / (Math.PI / 12)), 2, 48);
        return Enumerable.Range(0, n + 1).Select(i =>
        {
            double t = from + (to - from) * i / n, x = cx + r * Math.Cos(t);
            return new Pt(mirrored ? -x : x, cy + r * Math.Sin(t));
        }).ToList();
    }
}
