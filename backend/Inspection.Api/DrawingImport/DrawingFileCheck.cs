using System.Text;

namespace Inspection.Api.DrawingImport;

/// <summary>Looks at the first bytes of an upload, so a wrong file is refused at once with a message that helps.</summary>
public static class DrawingFileCheck
{
    /// <summary>The version code a DWG starts with → the AutoCAD file format it stands for.</summary>
    public static readonly IReadOnlyDictionary<string, string> Supported = new Dictionary<string, string>
    {
        ["AC1014"] = "R14", ["AC1015"] = "2000", ["AC1018"] = "2004", ["AC1021"] = "2007",
        ["AC1024"] = "2010", ["AC1027"] = "2013", ["AC1032"] = "2018",
    };

    /// <returns>"dwg" or "dxf", or the reason the file is refused.</returns>
    public static (string? Kind, string? Error) Check(ReadOnlySpan<byte> bytes)
    {
        var head = Encoding.ASCII.GetString(bytes[..Math.Min(bytes.Length, 4096)]);
        if (head.Length >= 6 && head.StartsWith("AC") && head[2..6].All(char.IsAsciiDigit))
        {
            var version = head[..6];
            return Supported.ContainsKey(version) ? ("dwg", null)
                : (null, $"This DWG version ({version}) is not supported. Open it in AutoCAD and save it as \"AutoCAD 2018 Drawing\" (versions R14 to 2018 work).");
        }
        var lines = head.Split('\n').Select(l => l.Trim()).Take(60).ToList();
        if (head.StartsWith("AutoCAD Binary DXF")) return ("dxf", null);
        // Comments (999) may come first in a text DXF.
        var section = lines.IndexOf("SECTION");
        if (section > 0 && lines[section - 1] == "0")
        {
            var at = lines.IndexOf("$ACADVER");
            var version = at >= 0 && at + 2 < lines.Count ? lines[at + 2] : null;
            return version is null || Supported.ContainsKey(version) ? ("dxf", null)
                : (null, $"This DXF version ({version}) is not supported. Save it as a 2018 DXF (versions R14 to 2018 work).");
        }
        return (null, "This is not a DWG or DXF drawing. Export the plan from AutoCAD as .dwg and upload that file.");
    }
}
