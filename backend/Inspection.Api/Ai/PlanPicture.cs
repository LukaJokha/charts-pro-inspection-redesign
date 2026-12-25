using Inspection.Api.DrawingImport;
using SkiaSharp;

namespace Inspection.Api.Ai;

/// <summary>
/// The flat from above as a PNG for the model: walls, room outlines, the photo's room in yellow and the planned things that
/// were not found in red, numbered. The server image has no fonts, so the numbers are drawn as strokes.
/// </summary>
public static class PlanPicture
{
    /// <param name="targets">Number → the plan's elements that make up that target.</param>
    public static byte[] Render(FloorPlan plan, string? highlightRoomId, IReadOnlyList<(int Number, IReadOnlyList<PlanElement> Elements)> targets)
    {
        // The flat's outline sets the frame; the plan is in 0–1 coordinates of the whole floor.
        var ring = plan.Flats.SelectMany(f => f.Outline).SelectMany(r => r).ToList();
        if (ring.Count < 4) ring = plan.Rooms.SelectMany(f => f.Outline).SelectMany(r => r).ToList();
        if (ring.Count < 4) ring = [0, 0, 1, 1];
        double x0 = Xs(ring).Min(), x1 = Xs(ring).Max(), y0 = Ys(ring).Min(), y1 = Ys(ring).Max();
        double air = Math.Max(x1 - x0, y1 - y0) * 0.06;
        (x0, x1, y0, y1) = (x0 - air, x1 + air, y0 - air, y1 + air);
        // Metres, so the picture is not stretched.
        double wm = Math.Max(1e-6, (x1 - x0) * (plan.WidthM > 0 ? plan.WidthM : 1)), hm = Math.Max(1e-6, (y1 - y0) * (plan.DepthM > 0 ? plan.DepthM : 1));
        const int longEdge = 1200;
        var k = longEdge / Math.Max(wm, hm);
        int w = Math.Max(200, (int)(wm * k)), h = Math.Max(200, (int)(hm * k));
        SKPoint P(double x, double y) => new((float)((x - x0) / (x1 - x0) * w), (float)((y - y0) / (y1 - y0) * h));

        using var surface = SKSurface.Create(new SKImageInfo(w, h, SKColorType.Rgba8888, SKAlphaType.Premul));
        var c = surface.Canvas;
        c.Clear(SKColors.White);

        SKPath Path(double[] p, bool close)
        {
            var path = new SKPath { FillType = SKPathFillType.EvenOdd };
            for (int i = 0; i + 1 < p.Length; i += 2)
                if (i == 0) path.MoveTo(P(p[i], p[i + 1])); else path.LineTo(P(p[i], p[i + 1]));
            if (close) path.Close();
            return path;
        }

        // The flat itself, light grey, with its edge dashed: an edge without a wall on it is usually the open facade.
        using (var flatFill = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Fill, Color = new SKColor(236, 236, 236) })
        using (var flatEdge = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, Color = new SKColor(120, 120, 120), StrokeWidth = 2, PathEffect = SKPathEffect.CreateDash([10, 7], 0) })
            foreach (var r in plan.Flats.SelectMany(f => f.Outline))
            {
                using var path = Path(r, true);
                c.DrawPath(path, flatFill);
                c.DrawPath(path, flatEdge);
            }

        using (var fill = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Fill, Color = new SKColor(255, 214, 10, 110) })
            foreach (var room in plan.Rooms.Where(r => r.Id == highlightRoomId))
                foreach (var r in room.Outline) { using var path = Path(r, true); c.DrawPath(path, fill); }

        // Everything else that is planned, for orientation: blue = water and drains (bathroom, kitchen), green = the rest.
        var targetSet = targets.SelectMany(t => t.Elements).ToHashSet();
        foreach (var e in plan.Elements.Where(e => !targetSet.Contains(e)))
        {
            var color = e.System is "water" or "sewer" or "storm" ? new SKColor(37, 99, 235) : new SKColor(22, 140, 90);
            using var thin = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, Color = color, StrokeWidth = 2.5f, StrokeCap = SKStrokeCap.Round };
            using var square = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Fill, Color = color };
            foreach (var l in e.Lines) { using var path = Path(l, false); c.DrawPath(path, thin); }
            for (int i = 0; i + 1 < e.Points.Length; i += 2)
            {
                var at = P(e.Points[i], e.Points[i + 1]);
                c.DrawRect(at.X - 6, at.Y - 6, 12, 12, square);
            }
        }

        using (var outline = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, Color = new SKColor(150, 150, 150), StrokeWidth = 1.5f })
            foreach (var r in plan.Rooms.SelectMany(r => r.Outline)) { using var path = Path(r, true); c.DrawPath(path, outline); }

        using (var solid = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Fill, Color = new SKColor(60, 60, 60) })
        using (var line = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, Color = new SKColor(60, 60, 60), StrokeWidth = 2.5f })
            foreach (var wall in plan.Walls)
            {
                using var path = Path(wall.P, wall.Solid);
                foreach (var hole in wall.Holes ?? []) path.AddPath(Path(hole, true));
                c.DrawPath(path, wall.Solid ? solid : line);
            }

        var red = new SKColor(220, 38, 38);
        using var run = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, Color = red, StrokeWidth = 7, StrokeCap = SKStrokeCap.Round, StrokeJoin = SKStrokeJoin.Round };
        using var dot = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Fill, Color = red };
        using var ringPaint = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, Color = red, StrokeWidth = 4 };
        var labels = new List<(SKPoint At, int Number)>();
        foreach (var (number, elements) in targets)
            foreach (var e in elements)
            {
                foreach (var l in e.Lines) { using var path = Path(l, false); c.DrawPath(path, run); }
                for (int i = 0; i + 1 < e.Points.Length; i += 2)
                {
                    var at = P(e.Points[i], e.Points[i + 1]);
                    c.DrawCircle(at, 9, dot);
                    c.DrawCircle(at, 16, ringPaint);
                    labels.Add((at, number));
                }
                // A run gets its number at the middle of its longest stretch.
                var longest = e.Lines.OrderByDescending(Length).FirstOrDefault();
                if (longest is { Length: >= 4 })
                {
                    var mid = longest.Length / 4 * 2;
                    labels.Add((P(longest[Math.Min(mid, longest.Length - 2)], longest[Math.Min(mid + 1, longest.Length - 1)]), number));
                }
            }

        // Badges last, so walls never cover them; one per number and spot.
        foreach (var (at, number) in labels.DistinctBy(l => ((int)(l.At.X / 20), (int)(l.At.Y / 20), l.Number)))
            Badge(c, new SKPoint(Math.Clamp(at.X + 26, 22, w - 22), Math.Clamp(at.Y - 26, 22, h - 22)), number, red);

        // 1 metre, bottom left.
        if (plan.WidthM > 0)
        {
            var metre = (float)(w / wm);
            using var bar = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, Color = SKColors.Black, StrokeWidth = 4 };
            float bx = 20, by = h - 18;
            c.DrawLine(bx, by, bx + metre, by, bar);
            c.DrawLine(bx, by - 8, bx, by + 8, bar);
            c.DrawLine(bx + metre, by - 8, bx + metre, by + 8, bar);
        }

        using var snapshot = surface.Snapshot();
        using var encoded = snapshot.Encode(SKEncodedImageFormat.Png, 100);
        return encoded.ToArray();
    }

    private static double Length(double[] p)
    {
        double s = 0;
        for (int i = 2; i + 1 < p.Length; i += 2) s += Math.Sqrt(Math.Pow(p[i] - p[i - 2], 2) + Math.Pow(p[i + 1] - p[i - 1], 2));
        return s;
    }

    private static IEnumerable<double> Xs(List<double> p) => p.Where((_, i) => i % 2 == 0);
    private static IEnumerable<double> Ys(List<double> p) => p.Where((_, i) => i % 2 == 1);

    private static void Badge(SKCanvas c, SKPoint at, int number, SKColor color)
    {
        var text = number.ToString(System.Globalization.CultureInfo.InvariantCulture);
        float digitW = 11, digitH = 20, gap = 5;
        var width = text.Length * digitW + (text.Length - 1) * gap;
        var r = Math.Max(18, width / 2 + 9);
        using var bg = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Fill, Color = SKColors.White };
        using var border = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, Color = color, StrokeWidth = 3 };
        using var pen = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, Color = color, StrokeWidth = 3.2f, StrokeCap = SKStrokeCap.Round };
        c.DrawCircle(at, r, bg);
        c.DrawCircle(at, r, border);
        var x = at.X - width / 2;
        foreach (var ch in text)
        {
            Digit(c, ch - '0', x, at.Y - digitH / 2, digitW, digitH, pen);
            x += digitW + gap;
        }
    }

    // Seven segments: a top, b upper right, c lower right, d bottom, e lower left, f upper left, g middle.
    private static readonly string[] Segments = ["abcdef", "bc", "abged", "abgcd", "fgbc", "afgcd", "afgedc", "abc", "abcdefg", "abcdfg"];

    private static void Digit(SKCanvas c, int d, float x, float y, float w, float h, SKPaint pen)
    {
        float m = y + h / 2, b = y + h, r = x + w;
        foreach (var s in Segments[Math.Clamp(d, 0, 9)])
        {
            var (p, q) = s switch
            {
                'a' => (new SKPoint(x, y), new SKPoint(r, y)),
                'b' => (new SKPoint(r, y), new SKPoint(r, m)),
                'c' => (new SKPoint(r, m), new SKPoint(r, b)),
                'd' => (new SKPoint(x, b), new SKPoint(r, b)),
                'e' => (new SKPoint(x, m), new SKPoint(x, b)),
                'f' => (new SKPoint(x, y), new SKPoint(x, m)),
                _ => (new SKPoint(x, m), new SKPoint(r, m)),
            };
            c.DrawLine(p, q, pen);
        }
    }
}
