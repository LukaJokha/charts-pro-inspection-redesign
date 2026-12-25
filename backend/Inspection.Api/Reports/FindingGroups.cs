using Inspection.Api.Data;

namespace Inspection.Api.Reports;

/// <summary>How many findings are in each group, in the order they are shown.</summary>
public sealed record GroupCounts(int Issues, int Deadlines, int Uncertain)
{
    public static GroupCounts Of(IEnumerable<FindingGroup> groups)
    {
        var n = groups.CountBy(g => g).ToDictionary();
        return new(n.GetValueOrDefault(FindingGroup.Issue), n.GetValueOrDefault(FindingGroup.Deadline), n.GetValueOrDefault(FindingGroup.Uncertain));
    }
}

/// <summary>
/// The one rule that puts a finding into a group. Anything the AI is not sure about is Uncertain, whatever its kind;
/// the rest goes by kind: late work is a Deadline, everything else an Issue.
/// </summary>
public static class FindingGroups
{
    public const string AiNotSure = "the AI is not sure";
    public const string PhotoNotEnough = "the AI cannot tell from the photo alone";
    public const string CircleCut = "the circle was cut at the edge of the photo";

    /// <summary>
    /// Sets the group and the reason. The server calls it when it makes a finding, and again only while it is still working
    /// on one that nobody has decided about (the AI's second look, more photos of the room).
    /// </summary>
    /// <param name="f">Its Kind, UnknownLabel and CircleCut must be set.</param>
    /// <param name="aiDoubt">What the AI itself is not sure about; null = it is sure.</param>
    /// <param name="onePhotoOf">"room" or "flat" when a missing or late thing was judged from a single photo of it.</param>
    public static void Set(Finding f, string? aiDoubt = null, string? onePhotoOf = null)
    {
        string?[] all =
        [
            aiDoubt,
            f.UnknownLabel is { } label ? $"the AI used a label this app does not know: \"{label}\"" : null,
            f.CircleCut ? CircleCut : null,
            onePhotoOf is null ? null : $"only 1 photo of this {onePhotoOf}",
        ];
        var why = all.OfType<string>().ToList();
        f.Uncertain = why.Count > 0;
        f.UncertainReason = f.Uncertain ? string.Join("; ", why) : null;
        f.Group = f.Uncertain ? FindingGroup.Uncertain : ByKind(f.Kind);
    }

    /// <summary>The group a report stored. Reports from before the groups get it by the same rule, from what they do say.</summary>
    public static FindingGroup Of(ReportFinding f) => f.Group ?? (f.Uncertain ? FindingGroup.Uncertain : ByKind(f.Kind));

    private static FindingGroup ByKind(FindingKind kind) => kind == FindingKind.Overdue ? FindingGroup.Deadline : FindingGroup.Issue;
}
