using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Options;

namespace Inspection.Api.Ai;

/// <summary>
/// DEMO MODE. Returns fixed results for the test fixture photos, matched by SHA-256 of the original file.
/// No model is called and nothing is paid for. Every result produced here is labelled provider "demo".
/// Results live in fixtures/demo-ai.json next to the photos, keyed by file name; the photos are hashed at start-up.
/// A photo that is not a fixture gets no findings and every stage "not visible".
/// </summary>
public sealed class DemoVisionAnalyzer : IVisionAnalyzer
{
    public const string PromptVersion = "demo-fixtures.v1";
    private readonly Dictionary<string, JsonObject> _bySha = new(StringComparer.OrdinalIgnoreCase);

    public DemoVisionAnalyzer(IOptions<AiOptions> options, IHostEnvironment env, ILogger<DemoVisionAnalyzer> log)
    {
        var dir = ResolveFixturesDir(options.Value.DemoFixturesPath, env.ContentRootPath);
        var manifestPath = dir is null ? null : Path.Combine(dir, "demo-ai.json");
        if (manifestPath is null || !File.Exists(manifestPath))
        {
            log.LogWarning("Demo AI: no demo-ai.json found (looked for {Path}); every photo will get an empty demo result.",
                options.Value.DemoFixturesPath);
            return;
        }

        var manifest = JsonNode.Parse(File.ReadAllText(manifestPath))!.AsObject();
        foreach (var entry in manifest["photos"]!.AsArray())
        {
            var obj = entry!.AsObject();
            var file = Path.Combine(dir!, obj["file"]!.GetValue<string>());
            if (!File.Exists(file)) { log.LogWarning("Demo AI: fixture {File} is missing.", file); continue; }
            _bySha[Hashing.Sha256Hex(File.ReadAllBytes(file))] = obj;
        }
        log.LogInformation("Demo AI ready with {Count} fixture photos from {Dir}.", _bySha.Count, dir);
    }

    public string Provider => "demo";
    public bool IsDemo => true;

    // Scheduled demo visits have fixed dates, independent of the machine running the demo.
    public bool IsFixture(string sha256) => _bySha.ContainsKey(sha256);

    public Task<AiOutput> AnalyzePhotoAsync(PhotoAnalysisInput input, CancellationToken ct)
    {
        if (!_bySha.TryGetValue(input.OriginalSha256, out var entry))
        {
            var unknown = new JsonObject
            {
                ["findings"] = new JsonArray(),
                ["stages"] = new JsonArray(input.StageNames.Select(n => (JsonNode)new JsonObject
                {
                    ["stage"] = n, ["status"] = "not_visible", ["reason"] = "Demo mode: this photo is not one of the test fixtures.",
                }).ToArray()),
            };
            return Task.FromResult(Output(unknown.ToJsonString()));
        }

        if (entry["invalidOnFirstAttempt"]?.GetValue<bool>() == true && input.Attempt == 1)
        {
            // Deliberately broken: empty title, centre outside the photo, missing 'stages'.
            return Task.FromResult(Output("""{"findings":[{"title":"","description":"x","ellipse":{"cx":1.7,"cy":0.4,"rx":0.1,"ry":0.1},"uncertain":"maybe"}]}"""));
        }

        var known = new HashSet<string>(input.StageNames, StringComparer.OrdinalIgnoreCase);
        var result = new JsonObject
        {
            ["findings"] = entry["findings"]!.DeepClone(),
            ["stages"] = new JsonArray(entry["stages"]!.AsArray()
                .Where(s => known.Contains(s!["stage"]!.GetValue<string>()))
                .Select(s => s!.DeepClone()).ToArray()),
            ["elements"] = entry["elements"]?.DeepClone() ?? new JsonArray(),
        };
        // Trades rated one by one, as the model does for trades that share a stage.
        if (entry["trades"] is JsonObject trades) result["trades"] = trades.DeepClone();
        return Task.FromResult(Output(result.ToJsonString()));
    }

    public Task<AiOutput> CompareAsync(ComparisonInput input, CancellationToken ct)
    {
        // Overrides by current finding title, from the fixtures of the current photos (e.g. "Wall crack": "worse").
        var overrides = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var photo in input.CurrentPhotos)
            if (_bySha.TryGetValue(photo.OriginalSha256, out var entry) && entry["comparison"] is JsonObject cmp)
                foreach (var (title, change) in cmp)
                    overrides[title] = change!.GetValue<string>();

        var unused = input.Current.ToList();
        var items = new JsonArray();
        foreach (var prev in input.Previous)
        {
            var match = unused.FirstOrDefault(c => string.Equals(c.Title, prev.Title, StringComparison.OrdinalIgnoreCase));
            if (match is null)
            {
                var absent = overrides.GetValueOrDefault(prev.Title) == "not_photographed" ? "not_photographed" : "gone";
                items.Add(new JsonObject { ["previous"] = prev.Ref, ["current"] = null, ["change"] = absent, ["note"] = "Not seen in the new photos (demo)." });
                continue;
            }
            unused.Remove(match);
            var change = overrides.TryGetValue(match.Title, out var o) ? o : "unchanged";
            items.Add(new JsonObject { ["previous"] = prev.Ref, ["current"] = match.Ref, ["change"] = change, ["note"] = $"Demo comparison: {change}." });
        }
        foreach (var c in unused)
            items.Add(new JsonObject { ["previous"] = null, ["current"] = c.Ref, ["change"] = "new", ["note"] = "Not in the previous report (demo)." });

        return Task.FromResult(Output(new JsonObject { ["items"] = items }.ToJsonString()));
    }

    private static AiOutput Output(string json) => new("demo", "demo-fixtures", PromptVersion, json, null);

    private static string? ResolveFixturesDir(string configured, string contentRoot)
    {
        if (Path.IsPathRooted(configured)) return Directory.Exists(configured) ? configured : null;
        // Walk up from the content root so "fixtures" works from bin/, the project folder and the repo root.
        for (var dir = new DirectoryInfo(contentRoot); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, configured);
            if (File.Exists(Path.Combine(candidate, "demo-ai.json"))) return candidate;
        }
        return null;
    }
}
