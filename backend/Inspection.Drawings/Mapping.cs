using System.Globalization;
using System.Text.RegularExpressions;

namespace Inspection.Drawings;

/// <summary>What a layer contains. The supervisor confirms every guess.</summary>
public static class LayerCategory
{
    public const string Walls = "Walls", Flats = "Flats", Rooms = "Rooms", Pipes = "Pipes", Cables = "Cables", Other = "Other", Ignore = "Ignore";
    public static readonly string[] All = [Walls, Flats, Rooms, Pipes, Cables, Other, Ignore];
    /// <summary>Layers whose lines and blocks are planned work.</summary>
    public static bool HasElements(string c) => c is Pipes or Cables or Other;
}

public sealed record BuildingSystem(string Code, string Name, string Color, string RunType, string RunName);

public static class BuildingSystems
{
    public static readonly IReadOnlyList<BuildingSystem> All =
    [
        new("water", "Water supply", "#3b78f0", "Pipe", "pipe"),
        new("heating", "Heating", "#f08a35", "Pipe", "pipe"),
        new("sewer", "Sewer", "#94694a", "Pipe", "pipe"),
        new("ventilation", "Ventilation", "#48b5b0", "Duct", "duct"),
        new("fire", "Fire protection", "#d93a3f", "Pipe", "pipe"),
        new("smoke", "Smoke extraction", "#a646d6", "Duct", "duct"),
        new("cooling", "Air conditioning", "#f064a4", "Pipe", "pipe"),
        new("storm", "Storm drainage", "#5d9c50", "Pipe", "pipe"),
        new("electrical", "Electrical", "#c79a00", "Cable", "cable"),
        new("building", "Building parts", "#6b7280", "Other", "line"),
    ];
    public static BuildingSystem? Find(string? code) => All.FirstOrDefault(s => s.Code == code);
}

/// <summary>The fixed list of things a block can stand for.</summary>
public static partial class ElementTypes
{
    public const string Pipe = "Pipe", Duct = "Duct", Cable = "Cable", Fittings = "Fittings", Other = "Other";

    // Order matters: "fire damper" must not become a valve, "towel radiator" must not become a radiator.
    private static readonly (string Type, string Pattern)[] Guesses =
    [
        (Fittings, @"fitting|bend|elbow|\btee\b|reduc|\bred\b|_red|coupl|flange|muft|отвод|відвід|тр[оі]йник|муфт|перех[оі]д|хрестовин|крестовин|труба|muxli|მუხლ|სამკაპ|kaucuk|komp-"),
        ("Sprinkler", @"sprinkler|სპრინკლერ|спринклер"),
        ("TowelRail", @"towel|полотенц|საშრობ"),
        ("Radiator", @"radiat|radijat|რადიატ|радиат"),
        ("AcUnit", @"air.?cond|condition|\bgree\b|\bfan.?coil|კონდიც|kondic|кондиц"),
        ("Boiler", @"boiler|qvab|ქვაბ|бойлер|кот[её]л"),
        ("Damper", @"damper|клапан огн"),
        ("Valve", @"valve|\bvana\b|ventil\b|onkan|ონკან|кран|вентиль"),
        ("FloorDrain", @"floor.?(drain|nor)|\btrap\b|трап"),
        ("Pump", @"pump|ტუმბო|tumbo|насос"),
        ("Hydrant", @"hydrant|ჰიდრანტ|гидрант"),
        ("Socket", @"socket|outlet|როზეტ|rozet|розетк"),
        ("Switch", @"switch|ჩამრთველ|chamrtvel|выключат"),
        ("Light", @"light|lamp|lumin|სანათ|sanat|светильн"),
        ("ElectricalPanel", @"\bpanel\b|distribution board|ელ.?ფარ|щит"),
        ("SanitaryFixture", @"\bwc\b|toilet|sink|basin|bath|shower|lavabo|უნიტაზ|ნიჟარ|აბაზან|унитаз|раковин|ванна"),
        ("Window", @"window|ფანჯ|okno|окно"),
        ("Door", @"door|\bკარი\b|двер"),
    ];

    public static readonly IReadOnlyList<string> All =
        [Pipe, Duct, Cable, Fittings, .. Guesses.Select(g => g.Type).Where(t => t != Fittings), Other];

    /// <summary>The type a block name suggests, or null when the name says nothing.</summary>
    public static string? Guess(string name) =>
        Guesses.FirstOrDefault(g => Regex.IsMatch(name, g.Pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)).Type;

    /// <summary>"AcUnit" → "AC unit", "FloorDrain" → "Floor drain".</summary>
    public static string Label(string type)
    {
        if (type == "AcUnit") return "AC unit";
        var words = Regex.Replace(type, "(?<=[a-z])(?=[A-Z])", " ").ToLowerInvariant();
        return char.ToUpperInvariant(words[0]) + words[1..];
    }

    /// <summary>Notes and arrows: drawn as blocks, but nothing on site.</summary>
    public static bool IsAnnotation(string name) => Annotation().IsMatch(name);

    [GeneratedRegex(@"arrow|pipe size|\btag\b|label|\btext\b|section mark|spot elev", RegexOptions.IgnoreCase)] private static partial Regex Annotation();
}

/// <param name="System">For Pipes, Cables and Other: one of <see cref="BuildingSystems"/>.</param>
/// <param name="Lines">What plain lines on the layer are, see <see cref="LineKinds"/>.</param>
public sealed record LayerMapping(string Layer, string Category, string? System = null, string Lines = LineKinds.Single);

/// <param name="Type">One of <see cref="ElementTypes"/>; null = not decided yet (the block is listed, and left out of the plan).</param>
public sealed record BlockMapping(string Block, string? Type, bool Ignore = false);

public static class LineKinds
{
    /// <summary>One line = the middle of one pipe or cable.</summary>
    public const string Single = "Single";
    /// <summary>Two parallel lines = the sides of one duct, so the length counts half.</summary>
    public const string Double = "Double";
    /// <summary>Lines are pictures of devices: each connected group is one piece.</summary>
    public const string Symbols = "Symbols";
    public const string Ignore = "Ignore";
    public static readonly string[] All = [Single, Double, Symbols, Ignore];
}

/// <summary>Where one floor sits on the sheet. Elevation and height are null when the drawing does not say; a person fills them in.</summary>
/// <param name="Key">Stays the same while the supervisor renames or reorders floors.</param>
/// <param name="Bounds">[minX, minY, maxX, maxY] in drawing units; null = the whole drawing is this floor.</param>
/// <param name="Skip">Not a floor to inspect (a detail, a roof sheet): leave it out.</param>
public sealed record FloorRegion(string Key, string Name, double? Elevation, double? Height, double[]? Bounds, bool Skip = false);

public sealed record DrawingMapping(double UnitToMetres, IReadOnlyList<FloorRegion> Floors, IReadOnlyList<LayerMapping> Layers, IReadOnlyList<BlockMapping> Blocks)
{
    /// <summary>Everything wrong with the answers, in words for the person who gave them.</summary>
    public IEnumerable<string> Problems()
    {
        if (!(UnitToMetres is > 0 and <= 1000)) yield return "Choose the drawing's unit.";
        if (Floors is not { Count: > 0 } || Floors.All(f => f.Skip)) { yield return "At least one floor is needed."; yield break; }
        if (Layers is null || Blocks is null) { yield return "Layers or blocks are missing."; yield break; }
        if (Floors.Any(f => f.Bounds is { } b && (b.Length != 4 || b.Any(v => !double.IsFinite(v)) || b[2] <= b[0] || b[3] <= b[1]))) yield return "A floor's area on the drawing is invalid.";
        if (Floors.Count > 1 && Floors.Any(f => f.Bounds is null)) yield return "With several floors on one drawing, the area of each is needed.";
        foreach (var l in Layers)
        {
            if (!LayerCategory.All.Contains(l.Category)) yield return $"Layer '{l.Layer}' has an unknown category.";
            if (!LineKinds.All.Contains(l.Lines)) yield return $"Say what the lines on layer '{l.Layer}' are.";
            if (LayerCategory.HasElements(l.Category) && BuildingSystems.Find(l.System) is null) yield return $"Choose a system for layer '{l.Layer}'.";
        }
        foreach (var b in Blocks)
            if (b.Type is not null && !ElementTypes.All.Contains(b.Type)) yield return $"Block '{b.Block}' has an unknown type.";
    }
}

public sealed record LayerSummary(string Layer, bool Visible, int Lines, double LengthM, int Blocks, int Texts, int Fills,
    IReadOnlyList<string> BlockNames, IReadOnlyList<string> SampleTexts, LayerMapping Suggested);

/// <summary>What was read from the file, with a suggestion for everything a person has to confirm.</summary>
public sealed record DrawingSummary(double? UnitToMetres, IReadOnlyList<LayerSummary> Layers, IReadOnlyList<FloorRegion> Floors, IReadOnlyList<string> Warnings)
{
    public static DrawingSummary Of(DrawingContent content)
    {
        double unit = content.UnitToMetres ?? 0.001;
        // Walls are often hatched on their own layer with a meaningless name: recognise them by their shape.
        var wallArea = content.Shapes.Where(s => s.Kind == ShapeKind.Fill).GroupBy(s => s.Layer).ToDictionary(g => g.Key, g => g.Sum(s =>
        {
            double area = Geo.Area(s.Points) * unit * unit, around = Geo.Length([.. s.Points, s.Points[0]]) * unit;
            return area / Math.Max(0.001, around / 2) is > 0.06 and < 0.7 ? area : 0;
        }));
        double mostWall = wallArea.Values.DefaultIfEmpty(0).Max();

        var layers = content.Shapes.GroupBy(s => s.Layer).Select(g =>
        {
            bool visible = content.LayerVisible.GetValueOrDefault(g.Key, true);
            return new LayerSummary(g.Key, visible,
                g.Count(s => s.Kind == ShapeKind.Line), Math.Round(g.Where(s => s.Kind == ShapeKind.Line).Sum(s => Geo.Length(s.Points)) * unit, 1),
                g.Count(s => s.Kind == ShapeKind.Block), g.Count(s => s.Kind == ShapeKind.Text), g.Count(s => s.Kind == ShapeKind.Fill),
                g.Where(s => s.Kind == ShapeKind.Block).GroupBy(s => s.Text ?? "(no name)").OrderByDescending(b => b.Count()).Take(5).Select(b => $"{b.Key} × {b.Count()}").ToList(),
                g.Where(s => s.Kind == ShapeKind.Text).Select(s => s.Text!).Distinct().Take(5).Select(t => t.Length > 40 ? t[..40] + "…" : t).ToList(),
                Suggest(g.Key, [.. g], visible));
        }).OrderBy(l => l.Suggested.Category == LayerCategory.Ignore).ThenBy(l => l.Layer, StringComparer.OrdinalIgnoreCase).ToList();

        return new(content.UnitToMetres, layers, FloorFinder.Find(content), content.Warnings);

        LayerMapping Suggest(string layer, List<Shape> shapes, bool visible)
        {
            if (!visible) return new(layer, LayerCategory.Ignore);
            var guess = LayerGuess.For(layer);
            if (!LayerCategory.HasElements(guess.Category))
            {
                // Content beats a name that says nothing: areas in m² mean flats, thin filled shapes mean walls.
                if (guess.Category != LayerCategory.Rooms && shapes.Count(s => s.Kind == ShapeKind.Text && ApartmentFinder.AreaOf(s.Text!) is not null) >= 3) return new(layer, LayerCategory.Flats);
                if (mostWall > 5 && wallArea.GetValueOrDefault(layer) > mostWall * 0.3 && !LayerGuess.IsRoof(layer)) return new(layer, LayerCategory.Walls);
                var named = shapes.Where(s => s.Kind == ShapeKind.Block && s.Text is not null).ToList();
                var bySystem = named.Select(s => LayerGuess.SystemIn(s.Text!)).Where(s => s is not null).GroupBy(s => s!).MaxBy(g => g.Count());
                if (guess.Category == LayerCategory.Ignore && bySystem is not null && bySystem.Count() * 2 > named.Count)
                    return new(layer, LayerCategory.Other, bySystem.Key, LineKinds.Ignore);
                return guess;
            }
            if (guess.Category == LayerCategory.Other) return guess;
            var plain = shapes.Where(s => s.IsPlainLine).ToList();
            bool picture = plain.Count >= 8 && plain.Average(s => Geo.Length(s.Points)) * unit < 0.35;
            return picture ? guess with { Lines = LineKinds.Symbols } : guess;
        }
    }
}

/// <summary>
/// First guess of a layer's meaning from its name: English, Russian, Georgian, and Georgian typed in Latin letters.
/// Layers of a bound drawing ("Sartuli_Gatboba$0$PIPE-H2") also say which drawing they came from.
/// A person always confirms it.
/// </summary>
public static partial class LayerGuess
{
    // Order matters: "smoke extract duct" must not become ventilation, "fire water" must not become water.
    private static readonly (string System, string[] Words)[] Systems =
    [
        ("smoke", ["smoke", "კვამლ", "სახანძრო ვენტ", "saxandzro vent", "kvaml", "дым"]),
        ("fire", ["fire", "sprink", "spr-", "hydrant", "deluge", "yangin", "ხანძ", "სპრინკ", "xandz", "khandz", "пожар", "спринк"]),
        // Heating before the water words below: "HEATING HOT WATER", "KALORIFER SICAK SU".
        ("heating", ["heat", "kalorifer", "radiator", "radijator", "boiler", "pipe-h", "გათბ", "რადიატ", "ქვაბ", "gatb", "qvabi", "отоплен", "радиат"]),
        // Drinking water by name, before sewer: "PIPE-SOGUK SU" (Turkish: cold water) would otherwise match "pipe-s".
        // Not plain "domestic": "DOMESTIC WASTE" and "DOMESTIC SEWER" are drains.
        ("water", ["soguk su", "soğuk su", "sicak su", "sıcak su", "temiz su", "kullanma su", "cold water", "hot water",
            "domestic water", "domestic pipe", "domestic cold", "domestic hot"]),
        ("storm", ["storm", "rainw", "rain w", "სანიაღვ", "წვიმ", "saniagv", "ливн"]),
        ("sewer", ["sewer", "sewage", "soil", "waste", "sanit", "pipe-s", "კანალიზ", "ფეკალ", "kanaliz", "fekal", "канализ"]),
        ("cooling", ["cool", "chill", "refrig", "condition", "kondic", "kondenc", "pipe-c", "vrf", "vrv", "კონდიც", "გაგრილ", "gagril", "кондиц", "фреон"]),
        ("ventilation", ["vent", "duct", "hvac", "exhaust", "gamcov", "ვენტ", "ჰაერს", "вент", "воздух"]),
        ("electrical", ["electr", "cable", "power", "light", "ელექტრ", "კაბელ", "განათ", "eleqtr", "elektr", "kabel", "электр", "кабел", "освещ"]),
        ("water", ["water", "plumb", "dhw", "წყალ", "ckal", "tskal", "wyal", "водопр", "водосн"]),
    ];
    private static readonly string[] Walls = ["wall", "კედ", "kedel", "kedl", "стен", "перегород"];
    private static readonly string[] Flats = ["apartment", "flat", "unit", "ბინა", "ბინის", "ბინებ", "bineb", "квартир"];
    private static readonly string[] Rooms = ["room", "zone", "area", "space", "ოთახ", "ზონ", "ფართ", "otax", "помещ", "зон"];
    private static readonly string[] Openings = ["door", "window", "ფანჯ", "კარებ", "двер", "окна"];
    private static readonly string[] Noise = ["dim", "hatch", "axis", "grid", "defpoints", "title", "frame", "viewport", "text", "-anno", "origo", "furniture", "hole", "delik", "delİk", "a-flor", "a-glaz",
        "ზომა", "ღერძ", "ავეჯ", "gerdz", "aveji", "размер", "штрих", "оси", "мебел"];

    public static LayerMapping For(string layer)
    {
        var parts = layer.Split("$0$");
        string own = parts[^1], from = string.Join(' ', parts[..^1]);
        if (Has(own, Noise)) return new(layer, LayerCategory.Ignore);
        // A pipe drawing carries along copies of the architect's walls and rooms; only its own work counts.
        bool bound = parts.Length > 1;
        if (bound && (Has(own, Walls) || Has(own, Flats) || Has(own, Rooms)) && SystemIn(own) is null) return new(layer, LayerCategory.Ignore);
        if ((SystemIn(own) ?? SystemIn(from)) is { } system) return new(layer, system == "electrical" ? LayerCategory.Cables : LayerCategory.Pipes, system);
        if (Has(own, Walls)) return new(layer, LayerCategory.Walls);
        if (Has(own, Flats)) return new(layer, LayerCategory.Flats);
        if (Has(own, Rooms)) return new(layer, LayerCategory.Rooms);
        if (Has(own, Openings)) return new(layer, LayerCategory.Other, "building", LineKinds.Ignore);
        return new(layer, LayerCategory.Ignore);
    }

    public static string? SystemIn(string name)
    {
        foreach (var (system, words) in Systems) if (Has(name, words)) return system;
        return LoneEl().IsMatch(name) ? "electrical" : null;
    }

    public static bool IsRoof(string layer) => Has(layer, ["roof", "saxurav", "სახურავ", "кровл"]);

    private static bool Has(string name, string[] words) => words.Any(w => name.Contains(w, StringComparison.OrdinalIgnoreCase));

    /// <summary>The layer's own name, without the drawing it was bound from.</summary>
    public static string Tail(string layer) => layer[(layer.LastIndexOf('$') + 1)..].Trim(' ', '-', '_');

    /// <summary>"Fire_DN110" → "Ø110", "Duct 400x200" → "400×200".</summary>
    public static string? SizeIn(string text)
    {
        var rect = Rect().Match(text);
        if (rect.Success) return $"{rect.Groups[1].Value}×{rect.Groups[2].Value}";
        var round = Round().Match(text);
        return round.Success ? "Ø" + round.Groups[1].Value : null;
    }

    [GeneratedRegex(@"(\d{2,4})\s*[x×х*]\s*(\d{2,4})", RegexOptions.IgnoreCase)] private static partial Regex Rect();
    [GeneratedRegex(@"(?:Ø|⌀|%%c|ф|ду|dn|dia|(?<![a-z])d)[\s=_-]*(\d{2,4})(?!\d)", RegexOptions.IgnoreCase)] private static partial Regex Round();
    [GeneratedRegex(@"(^E-|(^|[\s_-])EL($|[\s_.-]))")] private static partial Regex LoneEl();
}
