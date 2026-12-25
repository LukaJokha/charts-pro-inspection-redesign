using System.Globalization;
using System.Text.RegularExpressions;

namespace Inspection.Drawings;

/// <summary>
/// Finds the separate floor plans on one sheet, and their elevations. Only a suggestion: the person sees
/// the areas on the sheet and can change everything.
/// </summary>
public static partial class FloorFinder
{
    public static List<FloorRegion> Find(DrawingContent content)
    {
        double unit = content.UnitToMetres ?? 0.001;
        var texts = content.Shapes.Where(s => s.Kind == ShapeKind.Text).ToList();
        var shapes = content.Shapes.Where(s => s.Kind is ShapeKind.Line or ShapeKind.Fill).ToList();
        var boxes = shapes.Select(s => Box.Of(s.Points)!.Value).ToList();

        // Plans are far apart compared with the things on them: cut at empty bands, left to right, then bottom to top.
        var plans = Bands(boxes, b => (b.MinX, b.MaxX), 2 / unit)
            .SelectMany(column => Bands(column, b => (b.MinY, b.MaxY), 6 / unit))
            .Select(group => (Box: Around(group), group.Count)).ToList();
        int most = plans.Select(p => p.Count).DefaultIfEmpty(0).Max();
        // A small simple plan counts when a level title or mark says that it is one.
        plans = plans.Where(p => Math.Max(p.Box.Width, p.Box.Height) * unit is > 8 and < 400
            && (p.Count >= Math.Max(50, most * 0.05) || (p.Count >= 4 && TextsNear(p.Box).Any(t => Mark().IsMatch(t) || LevelTitle().IsMatch(t))))).ToList();
        if (plans.Count < 2)
            return [new("f1", texts.Select(t => Title(t.Text!)).FirstOrDefault(t => t is not null) ?? "Floor 1", null, texts.Select(t => HeightIn(t.Text!)).FirstOrDefault(h => h is not null), null)];

        // Reading order: rows from the bottom up, or one row from left to right.
        plans = plans.OrderBy(p => Math.Round(p.Box.Center.Y * unit / 25)).ThenBy(p => p.Box.MinX).ToList();
        var near = plans.Select(p => TextsNear(p.Box).ToList()).ToList();
        var elevations = Elevations(near);
        // A sheet can be laid out from the top down; the marks decide the order.
        if (elevations.All(e => e is not null))
        {
            var order = Enumerable.Range(0, plans.Count).OrderBy(i => elevations[i]).ToList();
            (plans, near, elevations) = (order.Select(i => plans[i]).ToList(), order.Select(i => near[i]).ToList(), order.Select(i => elevations[i]).ToList());
        }
        var roofOnly = content.Shapes.Where(s => s.Kind == ShapeKind.Line && LayerGuess.IsRoof(s.Layer)).ToList();

        var result = new List<FloorRegion>();
        int ground = elevations.FindIndex(e => e is { } v && Math.Abs(v) < 0.5);
        for (int i = 0; i < plans.Count; i++)
        {
            var b = plans[i].Box;
            bool roof = i == plans.Count - 1 && roofOnly.Count > 0 && roofOnly.Count(s => b.Contains(s.Points[0])) > roofOnly.Count * 0.9;
            var name = near[i].Select(Title).FirstOrDefault(t => t is not null)
                ?? (roof ? "Roof" : ground < 0 ? $"Floor {i + 1}" : i >= ground ? $"Floor {i - ground + 1}" : ground - i == 1 ? "Basement" : $"Basement {ground - i}");
            if (result.Any(r => r.Name == name)) name = $"{name} ({i + 1})";
            double? height = near[i].Select(HeightIn).FirstOrDefault(h => h is not null)
                ?? (i + 1 < plans.Count && elevations[i + 1] - elevations[i] is > 1 and < 15 ? Math.Round((elevations[i + 1] - elevations[i])!.Value, 2) : null);
            result.Add(new($"f{i + 1}", name, elevations[i], height, [b.MinX, b.MinY, b.MaxX, b.MaxY]));
        }
        return result;

        // Titles are often written just outside the plan.
        IEnumerable<string> TextsNear(Box b)
        {
            double out5 = 5 / unit, out1 = 0.9 / unit;
            return texts.Where(t => t.Points[0] is var p && p.X >= b.MinX - out1 && p.X <= b.MaxX + out1 && p.Y >= b.MinY - out5 && p.Y <= b.MaxY + out5).Select(t => t.Text!);
        }
    }

    /// <summary>"Floor 2", "2 სართული", "Level +1", "Подвал": the designer's own name for the plan.</summary>
    private static string? Title(string text)
    {
        var t = string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return t.Length <= 40 && LevelTitle().IsMatch(t) ? t : null;
    }

    private static double? HeightIn(string text) => FloorHeight().Match(text.Trim()) is { Success: true } m
        ? double.Parse(m.Groups[1].Value.Replace(',', '.'), CultureInfo.InvariantCulture) : null;

    private static List<List<Box>> Bands(List<Box> boxes, Func<Box, (double From, double To)> side, double gap)
    {
        var result = new List<List<Box>>();
        double end = double.MinValue;
        foreach (var b in boxes.OrderBy(b => side(b).From))
        {
            if (result.Count == 0 || side(b).From > end + gap) result.Add([]);
            result[^1].Add(b);
            end = Math.Max(end, side(b).To);
        }
        return result;
    }

    private static Box Around(List<Box> boxes) => new(boxes.Min(b => b.MinX), boxes.Min(b => b.MinY), boxes.Max(b => b.MaxX), boxes.Max(b => b.MaxY));

    /// <summary>
    /// Elevation marks ("+4.42") on each plan. A plan can have many (ramps, landings), so the choice must also make every
    /// storey between 2.2 and 8 m high; among those, the most repeated marks win.
    /// </summary>
    private static List<double?> Elevations(List<List<string>> texts)
    {
        var options = texts.Select(t => t.SelectMany(x => Mark().Matches(x).Select(m => Value(m))).GroupBy(v => v).Select(g => (Value: g.Key, Votes: g.Count())).ToList()).ToList();
        // best[i][k]: plan i has option k (the last one: "unknown")
        var best = new List<(double Score, int Previous)[]>();
        for (int i = 0; i < options.Count; i++)
        {
            var row = new (double Score, int Previous)[options[i].Count + 1];
            for (int k = 0; k <= options[i].Count; k++)
            {
                double own = k == options[i].Count ? -1 : 1 + Math.Min(options[i][k].Votes, 4) * 0.25;
                row[k] = (own, -1);
                if (i == 0) continue;
                row[k].Score = double.MinValue;
                for (int p = 0; p < best[i - 1].Length; p++)
                {
                    bool known = k < options[i].Count && p < options[i - 1].Count;
                    double fit = known ? options[i][k].Value - options[i - 1][p].Value is >= 2.2 and <= 8 ? 2 : -5 : 0;
                    if (best[i - 1][p].Score + own + fit > row[k].Score) row[k] = (best[i - 1][p].Score + own + fit, p);
                }
            }
            best.Add(row);
        }
        var pick = new double?[options.Count];
        for (int i = options.Count - 1, k = Enumerable.Range(0, best[^1].Length).MaxBy(x => best[^1][x].Score); i >= 0; k = best[i].ElementAt(k).Previous, i--)
            pick[i] = k < options[i].Count ? options[i][k].Value : null;
        return [.. pick];   // unknown stays unknown: a person fills it in

        static double Value(Match m) => (m.Groups[1].Value is "-" or "−" ? -1 : 1) * double.Parse(m.Groups[2].Value.Replace(',', '.'), CultureInfo.InvariantCulture);
    }

    [GeneratedRegex(@"(?<![\d.])([+\-−±])\s?(\d{1,3}[.,]\d{2,3})(?!\d)")] private static partial Regex Mark();
    [GeneratedRegex(@"^(?:(?:floor|level|storey|სართული|этаж)\s*[-+№#]?\s*\d{1,2}|(?:\d{1,2}|[IVX]{1,4})\s*(?:st|nd|rd|th|-?ე|-й)?\s*(?:floor|level|storey|სართული|этаж)|basement(?:\s*\d)?|roof|სარდაფი|სახურავი|подвал|кровля)(?:\s*(?:plan|გეგმა|план))?$", RegexOptions.IgnoreCase)]
    private static partial Regex LevelTitle();
    [GeneratedRegex(@"^h\s*=\s*([2-9][.,]\d{1,3})\s*(?:m|მ|м)?$", RegexOptions.IgnoreCase)] private static partial Regex FloorHeight();
}
