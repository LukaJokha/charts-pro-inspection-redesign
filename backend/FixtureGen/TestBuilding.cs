using ACadSharp;
using ACadSharp.Entities;
using ACadSharp.IO;
using ACadSharp.Tables;
using ACadSharp.Types.Units;
using CSMath;

namespace Inspection.Fixtures;

/// <summary>
/// An invented building in millimetres, drawn as two floor plans side by side on one sheet. Each floor is 24 × 10 m:
/// flat A (left, 10 m wide), a 4 m corridor, flat B (right, 10 m wide). Floor 1 has 1A and 1B, Floor 2 has 2A and 2B.
/// Flat 2B has two rooms, Bedroom and Bathroom. Every flat and the corridor have known pipes and devices.
/// Floor 2 has sockets: two in the Bedroom of 2B, one in its Bathroom and one in 2A.
/// </summary>
public static class TestBuilding
{
    public const double Width = 24_000, Depth = 10_000, Next = 40_000;

    /// <param name="Rename2A">The new name of flat 2A in the second revision.</param>
    /// <param name="Without1B">Flat 1B is gone in the second revision.</param>
    /// <param name="Unlabelled">Flat 1A and the Bathroom have no text, and floor heights are not written.</param>
    public sealed record Options(string? Rename2A = null, bool Without1B = false, bool Unlabelled = false, bool ExtraAcUnit = false);

    public static CadDocument Create(Options? options = null)
    {
        var o = options ?? new();
        var doc = new CadDocument(ACadVersion.AC1032);
        doc.Header.InsUnits = UnitsType.Millimeters;
        Layer L(string name)
        {
            if (doc.Layers.TryGetValue(name, out var l)) return l;
            doc.Layers.Add(l = new Layer(name));
            return l;
        }
        BlockRecord Block(string name, double w, double d)
        {
            var b = new BlockRecord(name);
            b.Entities.Add(Ring(new(0, 0), new(w, 0), new(w, d), new(0, d)));
            doc.BlockRecords.Add(b);
            return b;
        }
        var ac = Block("Wall Mounted Air Conditioner", 900, 250);
        var sprinkler = Block("Sprinkler head", 100, 100);
        var unnamed = Block("kk04k4", 200, 200);   // a name that says nothing: must be listed for the supervisor
        var socket = Block("Wall socket", 80, 80);

        for (int floor = 0; floor < 2; floor++)
        {
            double x = floor * Next;
            void Add(Entity e, string layer) { e.Layer = L(layer); doc.Entities.Add(e); }
            LwPolyline Rect(double x0, double y0, double x1, double y1) => Ring(new(x + x0, y0), new(x + x1, y0), new(x + x1, y1), new(x + x0, y1));
            Line Seg(double x0, double y0, double x1, double y1) => new(new XYZ(x + x0, y0, 0), new XYZ(x + x1, y1, 0));
            void Text(string t, double tx, double ty, string layer) => Add(new TextEntity(t) { InsertPoint = new XYZ(x + tx, ty, 0), Height = 250 }, layer);
            void Put(BlockRecord b, double bx, double by, string layer) => Add(new Insert(b) { InsertPoint = new XYZ(x + bx, by, 0) }, layer);

            // Walls, drawn as thin closed outlines.
            Add(Rect(0, 0, Width, 200), "WALLS"); Add(Rect(0, 9800, Width, Depth), "WALLS");
            Add(Rect(0, 0, 200, Depth), "WALLS"); Add(Rect(23800, 0, Width, Depth), "WALLS");
            Add(Rect(9900, 0, 10100, Depth), "WALLS"); Add(Rect(13900, 0, 14100, Depth), "WALLS");

            // Titles and heights: Floor 1 at 0.00, 3.20 m high; Floor 2 at +3.20, 3.00 m high.
            Text($"Floor {floor + 1}", 11000, -1500, "TITLES");
            Text(floor == 0 ? "±0.00" : "+3.20", 11000, 9000, "TITLES");
            if (floor == 1 && !o.Unlabelled) Text("H=3.00", 14000, -1500, "TITLES");

            string a = $"{floor + 1}A", b = $"{floor + 1}B";
            if (floor == 1 && o.Rename2A is not null) a = o.Rename2A;
            Add(Rect(0, 0, 10000, Depth), "FLATS");
            if (!(floor == 0 && o.Unlabelled)) Text(a, 3000, 8000, "FLATS");
            if (!(floor == 0 && o.Without1B))
            {
                Add(Rect(14000, 0, Width, Depth), "FLATS");
                Text(b, 15000, 9000, "FLATS");
            }
            if (floor == 1)
            {
                Add(Rect(14000, 0, 20000, 6000), "ROOMS"); Text("Bedroom", 16000, 3000, "ROOMS");
                Add(Rect(20000, 0, Width, 6000), "ROOMS"); if (!o.Unlabelled) Text("Bathroom", 21000, 3000, "ROOMS");
            }

            // Heating main through both flats and the corridor: 22 m = 9 in A + 4 in the corridor + 9 in B.
            // On Floor 2 the 9 m in B are 6 in the Bedroom and 3 in the Bathroom.
            Add(Seg(1000, 1000, 23000, 1000), "HEATING PIPE DN32");
            // Sewer pipe, 2.5 m, only in the right flat (on Floor 2: in the Bathroom).
            Add(Seg(21000, 2000, 21000, 4500), "SEWER PIPE DN50");
            // Cable, 8 m, only in the left flat.
            Add(Seg(1000, 7000, 9000, 7000), "ELECTRIC CABLE");
            // Two AC units in the Bedroom of 2B; one in 1B.
            Put(ac, 15000, 5000, "AC CONDITIONING");
            if (floor == 1) Put(ac, 17500, 5000, "AC CONDITIONING");
            if (floor == 1 && o.ExtraAcUnit) Put(ac, 3000, 5000, "AC CONDITIONING");
            // Three sprinklers in the corridor: common area.
            foreach (var sy in new[] { 2000.0, 5000, 8000 }) Put(sprinkler, 12000, sy, "FIRE SPRINKLERS");
            Put(unnamed, 5000, 3000, "SEWER PIPE DN50");
            // Sockets on Floor 2 only: two in the Bedroom of 2B, one in its Bathroom, one in 2A.
            if (floor == 1)
                foreach (var (sx, sy) in new[] { (15500.0, 500.0), (19000.0, 3000.0), (22000.0, 5500.0), (2000.0, 5000.0) }) Put(socket, sx, sy, "ELECTRIC CABLE");
            Add(Seg(0, -800, Width, -800), "DIMENSIONS");
        }
        return doc;
    }

    private static LwPolyline Ring(params XY[] corners) => new(corners.Select(c => new LwPolyline.Vertex(c))) { IsClosed = true };

    public static byte[] Dwg(Options? options = null)
    {
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.dwg");
        try { DwgWriter.Write(path, Create(options)); return File.ReadAllBytes(path); }
        finally { File.Delete(path); }
    }
}
