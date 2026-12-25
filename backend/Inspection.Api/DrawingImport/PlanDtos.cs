using Inspection.Api.Data;
using Inspection.Drawings;

namespace Inspection.Api.DrawingImport;

// Everything below is in 0–1 coordinates of one floor: x from the left, y from the top. WidthM and DepthM give its real
// size, so web and mobile draw the same picture.

/// <param name="P">[x, y, x, y, …]</param>
/// <param name="Solid">Filled (a wall's section) or just a line.</param>
public sealed record PlanWall(double[] P, bool Solid, double[][]? Holes = null);

/// <summary>A flat or room outline. One or more rings.</summary>
public sealed record PlanPlace(string Id, string? FlatId, string Name, IReadOnlyList<double[]> Outline, double LabelX, double LabelY, double? AreaM2);

/// <summary>One kind of planned work in one place.</summary>
/// <param name="FlatId">Null = common area.</param>
public sealed record PlanElement(string? FlatId, string? RoomId, string System, string Type, string Name, string Unit, double Quantity,
    IReadOnlyList<double[]> Lines, double[] Points);

public sealed record FloorPlan(string FloorId, string FloorName, double WidthM, double DepthM,
    IReadOnlyList<PlanWall> Walls, IReadOnlyList<PlanPlace> Flats, IReadOnlyList<PlanPlace> Rooms, IReadOnlyList<PlanElement> Elements);

public sealed record SystemDto(string Code, string Name, string Color);

public static class Plans
{
    public static readonly IReadOnlyList<SystemDto> Systems = BuildingSystems.All.Select(s => new SystemDto(s.Code, s.Name, s.Color)).ToList();

    public static FloorPlan OfDraft(DraftFloor f) => new(f.Key, f.Name, f.Width, f.Depth, Walls(f),
        f.Flats.Select(p => Place(f, p, null)).ToList(),
        f.Rooms.Select(p => Place(f, p, ElementAssigner.FlatOf(f, p)?.ToString())).ToList(),
        ElementAssigner.Assign(f).Select(e => new PlanElement(e.FlatId?.ToString(), e.RoomId?.ToString(), e.System, e.Type, e.Name, e.Unit, e.Quantity,
            e.Lines.Select(l => Scale(f, l)).ToList(), Scale(f, e.Points))).ToList());

    public static List<PlanWall> Walls(DraftFloor f) =>
        f.Walls.Select(w => new PlanWall(Scale(f, w.P), w.Solid, w.Holes?.Select(h => Scale(f, h)).ToArray())).ToList();

    /// <summary>Metres on the floor → 0–1.</summary>
    public static double[] Scale(DraftFloor f, double[] p)
    {
        var r = new double[p.Length];
        for (int i = 0; i < p.Length; i++) r[i] = Math.Round(p[i] / (i % 2 == 0 ? f.Width : f.Depth), 5);
        return r;
    }

    private static PlanPlace Place(DraftFloor f, DraftPlace p, string? flatId) => new(p.Id.ToString(), flatId, p.Name, p.Outline.Select(r => Scale(f, r)).ToList(),
        Math.Round(p.LabelX / f.Width, 5), Math.Round(p.LabelY / f.Depth, 5), p.Area);

    public sealed record ElementGeometry(IReadOnlyList<double[]> Lines, double[] Points);

    public static FloorPlan OfPublished(Floor floor, IEnumerable<Flat> flats, IEnumerable<Room> rooms, IEnumerable<ExpectedElement> elements) => new(
        floor.Id.ToString(), floor.Name, floor.PlanWidth ?? 0, floor.PlanDepth ?? 0,
        floor.PlanJson is null ? [] : Json.Deserialize<List<PlanWall>>(floor.PlanJson)!,
        flats.Where(f => f.OutlineJson is not null).OrderBy(f => f.SortOrder).Select(f => new PlanPlace(f.Id.ToString(), null, f.Name,
            Json.Deserialize<List<double[]>>(f.OutlineJson!)!, f.LabelX ?? 0, f.LabelY ?? 0, f.AreaM2)).ToList(),
        rooms.OrderBy(r => r.SortOrder).Select(r => new PlanPlace(r.Id.ToString(), r.FlatId.ToString(), r.Name,
            Json.Deserialize<List<double[]>>(r.OutlineJson)!, r.LabelX, r.LabelY, null)).ToList(),
        elements.OrderBy(e => e.System).ThenBy(e => e.Name).Select(e =>
        {
            var g = Json.Deserialize<ElementGeometry>(e.GeometryJson)!;
            return new PlanElement(e.FlatId?.ToString(), e.RoomId?.ToString(), e.System, e.Type, e.Name, e.Unit, e.Quantity, g.Lines, g.Points);
        }).ToList());

    /// <summary>One flat of a published floor, with the walls around it: small enough to keep inside a report.</summary>
    public static FloorPlan OfFlat(Floor floor, Flat flat, IEnumerable<Room> rooms, IEnumerable<ExpectedElement> elements)
    {
        var plan = OfPublished(floor, [flat], rooms, elements);
        var points = plan.Flats.SelectMany(f => f.Outline).SelectMany(r => r).ToList();
        if (points.Count == 0) return plan;
        double air = 0.02;
        double x0 = points.Where((_, i) => i % 2 == 0).Min() - air, x1 = points.Where((_, i) => i % 2 == 0).Max() + air, y0 = points.Where((_, i) => i % 2 == 1).Min() - air, y1 = points.Where((_, i) => i % 2 == 1).Max() + air;
        bool Near(double[] p)
        {
            double a0 = double.MaxValue, a1 = double.MinValue, b0 = double.MaxValue, b1 = double.MinValue;
            for (int i = 0; i + 1 < p.Length; i += 2) { a0 = Math.Min(a0, p[i]); a1 = Math.Max(a1, p[i]); b0 = Math.Min(b0, p[i + 1]); b1 = Math.Max(b1, p[i + 1]); }
            return a1 >= x0 && a0 <= x1 && b1 >= y0 && b0 <= y1;
        }
        return plan with { Walls = plan.Walls.Where(w => Near(w.P)).ToList() };
    }
}
