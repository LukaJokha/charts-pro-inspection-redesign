// Generates the stand-in fixture photos from fixtures/demo-ai.json: a drawn room scene with each demo finding
// drawn inside its circle, saved as JPEG with GoPro-style EXIF (Make GoPro, Model HERO12 Black, DateTimeOriginal,
// BodySerialNumber). Replace them with real GoPro photos when you have them (and adjust the ellipses).
// Usage: dotnet run --project backend/FixtureGen -- <fixtures dir>            photos
//        dotnet run --project backend/FixtureGen -- <fixtures dir> drawings   test-building.dwg and its second revision

using System.Text;
using System.Text.Json;
using SkiaSharp;

var dir = args.Length > 0 ? args[0] : "fixtures";
if (args.Length > 1 && args[1] == "drawings")
{
    File.WriteAllBytes(Path.Combine(dir, "test-building.dwg"), Inspection.Fixtures.TestBuilding.Dwg());
    File.WriteAllBytes(Path.Combine(dir, "test-building-rev2.dwg"), Inspection.Fixtures.TestBuilding.Dwg(new(Rename2A: "2C", Without1B: true, ExtraAcUnit: true)));
    return;
}
var manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, "demo-ai.json"))).RootElement;

foreach (var photo in manifest.GetProperty("photos").EnumerateArray())
{
    var file = photo.GetProperty("file").GetString()!;
    var taken = DateTime.Parse(photo.GetProperty("takenAt").GetString()!);
    var findings = photo.GetProperty("findings").EnumerateArray().ToList();
    var windowsDone = photo.GetProperty("stages").EnumerateArray()
        .Any(s => s.GetProperty("stage").GetString() == "Windows" && s.GetProperty("status").GetString() == "done");
    var seed = file.Aggregate(17, (h, c) => h * 31 + c);
    var jpeg = Scene(file, windowsDone, findings, seed, closeUp: file.Contains("windows-only") ? "window" : file.Contains("broken") ? "door" : file.Contains("corridor") ? "corridor" : null);
    File.WriteAllBytes(Path.Combine(dir, file), WithGoProExif(jpeg, taken, 4000, 3000));
    Console.WriteLine($"{file}: {new FileInfo(Path.Combine(dir, file)).Length / 1024} KB");
}

// Two older photos for the fake GoPro's card (taken before the capture session; must be ignored).
foreach (var (name, day) in new[] { ("older-1.jpg", 1), ("older-2.jpg", 2) })
{
    var jpeg = Scene(name, false, [], day * 7919, closeUp: null);
    File.WriteAllBytes(Path.Combine(dir, name), WithGoProExif(jpeg, new DateTime(2026, 12, day, 9, 0, 0), 4000, 3000));
    Console.WriteLine($"{name}");
}

// Not-a-JPEG inputs for the upload rules.
File.WriteAllBytes(Path.Combine(dir, "notes.pdf"), Encoding.ASCII.GetBytes(
    "%PDF-1.4\n1 0 obj<</Type/Catalog/Pages 2 0 R>>endobj\n2 0 obj<</Type/Pages/Kids[3 0 R]/Count 1>>endobj\n" +
    "3 0 obj<</Type/Page/Parent 2 0 R/MediaBox[0 0 300 144]>>endobj\ntrailer<</Root 1 0 R>>\n%%EOF\n"));
using (var bmp = new SKBitmap(320, 200))
{
    using (var c = new SKCanvas(bmp)) c.Clear(new SKColor(180, 200, 220));
    using var png = SKImage.FromBitmap(bmp).Encode(SKEncodedImageFormat.Png, 100);
    File.WriteAllBytes(Path.Combine(dir, "sample.png"), png.ToArray());
}
Console.WriteLine("notes.pdf, sample.png");

static byte[] Scene(string label, bool windowDone, List<JsonElement> findings, int seed, string? closeUp)
{
    const int W = 4000, H = 3000;
    var rnd = new Random(seed);
    using var surface = SKSurface.Create(new SKImageInfo(W, H));
    var c = surface.Canvas;
    using var p = new SKPaint { IsAntialias = true };

    // ceiling, walls, floor
    p.Shader = SKShader.CreateLinearGradient(new SKPoint(0, 0), new SKPoint(0, H * 0.7f),
        [new SKColor(205, 198, 186), new SKColor(176, 168, 154)], SKShaderTileMode.Clamp);
    c.DrawRect(0, 0, W, H, p);
    p.Shader = null;
    p.Color = new SKColor(122, 118, 112);
    c.DrawRect(0, H * 0.72f, W, H * 0.28f, p);
    p.Color = new SKColor(150, 144, 136);
    c.DrawLine(0, H * 0.72f, W, H * 0.72f, p);

    if (closeUp is "corridor")
    {
        p.Color = new SKColor(140, 134, 126);
        c.DrawPoly(p, (0, 0), (W * 0.3f, H * 0.3f), (W * 0.3f, H * 0.65f), (0, H));
        c.DrawPoly(p, (W, 0), (W * 0.7f, H * 0.3f), (W * 0.7f, H * 0.65f), (W, H));
    }
    else if (closeUp is "door")
    {
        p.Color = new SKColor(110, 80, 55);
        c.DrawRect(W * 0.38f, H * 0.1f, W * 0.24f, H * 0.62f, p);
        p.Color = new SKColor(70, 70, 75);
        c.DrawRect(W * 0.41f, H * 0.14f, W * 0.18f, H * 0.58f, p);
    }
    else
    {
        // window opening (empty) or installed window
        var wr = closeUp is "window" ? new SKRect(W * 0.2f, H * 0.12f, W * 0.8f, H * 0.68f) : new SKRect(W * 0.42f, H * 0.18f, W * 0.62f, H * 0.5f);
        p.Color = windowDone ? new SKColor(160, 200, 230) : new SKColor(60, 62, 66);
        c.DrawRect(wr, p);
        if (windowDone)
        {
            p.Style = SKPaintStyle.Stroke; p.StrokeWidth = 28; p.Color = new SKColor(240, 240, 236);
            c.DrawRect(wr, p);
            c.DrawLine(wr.MidX, wr.Top, wr.MidX, wr.Bottom, p);
            p.Style = SKPaintStyle.Fill;
        }
        // wall boxes / pipe stubs
        p.Color = new SKColor(90, 90, 96);
        c.DrawRect(W * 0.76f, H * 0.26f, 120, 160, p);
        c.DrawRect(W * 0.12f, H * 0.62f, 60, 140, p);
    }

    // texture noise so the JPEG has realistic detail and size
    for (var i = 0; i < 60000; i++)
    {
        var v = (byte)rnd.Next(90, 220);
        p.Color = new SKColor(v, (byte)(v - 6), (byte)(v - 14), 60);
        c.DrawCircle(rnd.Next(W), rnd.Next(H), rnd.Next(2, 9), p);
    }

    foreach (var f in findings)
    {
        var e = f.GetProperty("ellipse");
        float cx = (float)e.GetProperty("cx").GetDouble() * W, cy = (float)e.GetProperty("cy").GetDouble() * H;
        float rx = (float)e.GetProperty("rx").GetDouble() * W, ry = (float)e.GetProperty("ry").GetDouble() * H;
        var title = f.GetProperty("title").GetString()!.ToLowerInvariant();
        DrawIssue(c, title, cx, cy, rx * 0.8f, ry * 0.8f, rnd);
    }

    using var font = new SKFont(SKTypeface.Default, 64);
    p.Color = new SKColor(255, 255, 255, 200);
    c.DrawText($"FIXTURE {label}", 60, H - 60, SKTextAlign.Left, font, p);

    c.Flush();
    using var img = surface.Snapshot();
    using var data = img.Encode(SKEncodedImageFormat.Jpeg, 88);
    return data.ToArray();
}

static void DrawIssue(SKCanvas c, string title, float cx, float cy, float rx, float ry, Random rnd)
{
    using var p = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeCap = SKStrokeCap.Round };
    if (title.Contains("crack"))
    {
        p.Color = new SKColor(40, 34, 30); p.StrokeWidth = 10;
        using var path = new SKPath();
        path.MoveTo(cx - rx * 0.6f, cy - ry);
        for (var t = 1; t <= 12; t++)
            path.LineTo(cx - rx * 0.6f + rx * 1.2f * t / 12 + rnd.Next(-25, 25), cy - ry + 2 * ry * t / 12);
        c.DrawPath(path, p);
    }
    else if (title.Contains("debris"))
    {
        p.Style = SKPaintStyle.Fill;
        for (var i = 0; i < 40; i++)
        {
            var g = (byte)rnd.Next(80, 200);
            p.Color = new SKColor(g, g, (byte)(g - 10));
            c.DrawCircle(cx + rnd.Next((int)-rx, (int)rx) * 0.8f, cy + rnd.Next((int)-ry, (int)ry) * 0.6f, rnd.Next(20, 60), p);
        }
    }
    else if (title.Contains("cable"))
    {
        p.Color = new SKColor(20, 20, 20); p.StrokeWidth = 14;
        for (var k = 0; k < (title.Contains("hanging") ? 4 : 1); k++)
        {
            using var path = new SKPath();
            path.MoveTo(cx - rx * 0.3f + k * 30, cy - ry);
            path.CubicTo(cx + rx, cy - ry * 0.2f, cx - rx, cy + ry * 0.3f, cx + k * 20, cy + ry);
            c.DrawPath(path, p);
        }
    }
    else if (title.Contains("tubing"))
    {
        p.Color = new SKColor(230, 230, 235); p.StrokeWidth = 30;
        using var path = new SKPath();
        path.MoveTo(cx - rx, cy + ry * 0.3f);
        path.CubicTo(cx - rx * 0.3f, cy - ry, cx + rx * 0.3f, cy + ry, cx + rx, cy - ry * 0.2f);
        c.DrawPath(path, p);
    }
    else
    {
        p.Style = SKPaintStyle.Fill; p.Color = new SKColor(200, 190, 170);
        c.DrawPoly(p, (cx - rx * 0.5f, cy - ry * 0.3f), (cx + rx * 0.4f, cy - ry * 0.5f), (cx + rx * 0.2f, cy + ry * 0.4f));
    }
}

static byte[] WithGoProExif(byte[] jpeg, DateTime taken, int w, int h)
{
    var stamp = taken.ToString("yyyy:MM:dd HH:mm:ss");
    static byte[] Ascii(string s) => Encoding.ASCII.GetBytes(s + "\0");
    static byte[] U16(int v) => BitConverter.GetBytes((ushort)v);
    static byte[] U32(long v) => BitConverter.GetBytes((uint)v);

    var exifIfd = new List<(int Tag, int Type, int Count, byte[] Data)>
    {
        (0x9003, 2, stamp.Length + 1, Ascii(stamp)),
        (0x9004, 2, stamp.Length + 1, Ascii(stamp)),
        (0xA002, 4, 1, U32(w)),
        (0xA003, 4, 1, U32(h)),
        (0xA431, 2, 15, Ascii("C3501325471234")),
    };
    List<(int, int, int, byte[])> Ifd0(long exifOffset) =>
    [
        (0x010F, 2, 6, Ascii("GoPro")),
        (0x0110, 2, 13, Ascii("HERO12 Black")),
        (0x0112, 3, 1, U16(1)),
        (0x0131, 2, 16, Ascii("H23.01.02.32.00")),
        (0x0132, 2, stamp.Length + 1, Ascii(stamp)),
        (0x8769, 4, 1, U32(exifOffset)),
    ];

    byte[] WriteIfd(List<(int Tag, int Type, int Count, byte[] Data)> entries, int start)
    {
        entries = entries.OrderBy(e => e.Tag).ToList();
        var dataOffset = start + 2 + entries.Count * 12 + 4;
        var head = new List<byte>(U16(entries.Count));
        var data = new List<byte>();
        foreach (var e in entries)
        {
            head.AddRange(U16(e.Tag)); head.AddRange(U16(e.Type)); head.AddRange(U32(e.Count));
            if (e.Data.Length <= 4) head.AddRange(e.Data.Concat(new byte[4 - e.Data.Length]));
            else { head.AddRange(U32(dataOffset + data.Count)); data.AddRange(e.Data); if (data.Count % 2 == 1) data.Add(0); }
        }
        head.AddRange(U32(0));
        return [.. head, .. data];
    }

    var ifd0Len = WriteIfd(Ifd0(0), 8).Length;
    var tiff = new List<byte> { (byte)'I', (byte)'I', 42, 0, 8, 0, 0, 0 };
    tiff.AddRange(WriteIfd(Ifd0(8 + ifd0Len), 8));
    tiff.AddRange(WriteIfd(exifIfd, 8 + ifd0Len));

    var payload = Encoding.ASCII.GetBytes("Exif\0\0").Concat(tiff).ToArray();
    var segLen = payload.Length + 2;
    var app1 = new List<byte> { 0xFF, 0xE1, (byte)(segLen >> 8), (byte)(segLen & 0xFF) };
    app1.AddRange(payload);

    // Insert after SOI, or after the JFIF APP0 segment if there is one.
    var insertAt = 2;
    if (jpeg[2] == 0xFF && jpeg[3] == 0xE0) insertAt = 4 + (jpeg[4] << 8 | jpeg[5]);
    return [.. jpeg[..insertAt], .. app1, .. jpeg[insertAt..]];
}

static class CanvasExtensions
{
    public static void DrawPoly(this SKCanvas c, SKPaint p, params (float X, float Y)[] pts)
    {
        using var path = new SKPath();
        path.MoveTo(pts[0].X, pts[0].Y);
        foreach (var (x, y) in pts.Skip(1)) path.LineTo(x, y);
        path.Close();
        c.DrawPath(path, p);
    }
}
