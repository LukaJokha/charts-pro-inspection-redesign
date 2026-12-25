using System.Text.RegularExpressions;

namespace Inspection.Api.Ai;

/// <summary>The company's rule cards, read from a folder on the server (never from the repository).</summary>
public sealed partial class RuleCards(string text, IReadOnlySet<string> codes, string hash, IReadOnlyDictionary<Guid, string> sites)
{
    public IReadOnlySet<string> Codes => codes;

    /// <summary>"photo-analysis.v2+cards.1a2b3c": the same prompt with other cards is another prompt.</summary>
    public string Version(string prompt) => hash.Length == 0 ? prompt : $"{prompt}+cards.{hash}";

    public string For(Guid projectId) => text + (sites.TryGetValue(projectId, out var site) ? "\n\n" + site : "");

    public static RuleCards Load(string? folder, ILogger log)
    {
        if (string.IsNullOrWhiteSpace(folder)) return new("", new HashSet<string>(), "", new Dictionary<Guid, string>());
        if (!Directory.Exists(folder))
        {
            log.LogWarning("Rule cards folder {Folder} does not exist; working without rule cards.", folder);
            return Load(null, log);
        }
        var cards = string.Join("\n\n", Directory.GetFiles(folder, "*.md").Order(StringComparer.Ordinal).Select(File.ReadAllText)).Trim();
        var sites = Directory.Exists(Path.Combine(folder, "projects"))
            ? Directory.GetFiles(Path.Combine(folder, "projects"), "*.md")
                .Where(f => Guid.TryParse(Path.GetFileNameWithoutExtension(f), out _)).ToDictionary(f => Guid.Parse(Path.GetFileNameWithoutExtension(f)), File.ReadAllText)
            : [];
        var codes = Code().Matches(cards).Select(m => m.Groups[1].Value).ToHashSet();
        log.LogInformation("{Count} rule cards loaded, facts for {Sites} project(s).", codes.Count, sites.Count);
        return new(cards.Length == 0 ? "" : "\n\n# Rule cards\n\n" + cards, codes, cards.Length == 0 ? "" : Hashing.Sha256Hex(cards + string.Concat(sites.Values))[..6], sites);
    }

    [GeneratedRegex(@"^\| ([A-Z]{3}-\d\d) ", RegexOptions.Multiline)] private static partial Regex Code();
}
