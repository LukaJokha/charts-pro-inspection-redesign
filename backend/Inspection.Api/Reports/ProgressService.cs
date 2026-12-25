using Inspection.Api.Data;

namespace Inspection.Api.Reports;

public sealed record StageInput(Guid StageId, string Name, int SortOrder);

public sealed record AiStage(StageStatus Status, string Reason, Guid? PhotoId);

/// <summary>Resolved stage statuses of the last submitted visit of the same flat.</summary>
public sealed record CarrySource(DateOnly Date, IReadOnlyDictionary<Guid, StageStatus> Statuses);

public sealed record ResolvedStage(
    Guid StageId, string Name, int SortOrder,
    StageStatus? AiStatus, StageStatus Status, string? Reason, Guid? PhotoId,
    string? Label, DateOnly? CarriedFromDate);

public sealed record ProgressResult(decimal Percent, int DoneCount, int InProgressCount, IReadOnlyList<ResolvedStage> Stages);

/// <summary>
/// The only place progress is calculated:
/// 100 × (Done + 0.5 × In progress) ÷ number of stages, one decimal, rounded half away from zero.
/// A stage the AI marks Not visible takes its status from the last submitted visit ("Carried from &lt;date&gt;"),
/// or counts as Not started ("Not seen yet") when there is none.
/// </summary>
public static class ProgressService
{
    public static ProgressResult Calculate(
        IReadOnlyList<StageInput> stages, IReadOnlyDictionary<Guid, AiStage> ai, CarrySource? carry)
    {
        var resolved = new List<ResolvedStage>(stages.Count);
        foreach (var s in stages.OrderBy(s => s.SortOrder))
        {
            ai.TryGetValue(s.StageId, out var est);
            var aiStatus = est?.Status;
            if (aiStatus is null or StageStatus.NotVisible)
            {
                if (carry is not null && carry.Statuses.TryGetValue(s.StageId, out var carried))
                    resolved.Add(new(s.StageId, s.Name, s.SortOrder, aiStatus, carried, est?.Reason, est?.PhotoId,
                        $"Carried from {carry.Date:yyyy-MM-dd}", carry.Date));
                else
                    resolved.Add(new(s.StageId, s.Name, s.SortOrder, aiStatus, StageStatus.NotStarted, est?.Reason, est?.PhotoId,
                        "Not seen yet", null));
            }
            else
            {
                resolved.Add(new(s.StageId, s.Name, s.SortOrder, aiStatus, aiStatus.Value, est!.Reason, est.PhotoId, null, null));
            }
        }

        var done = resolved.Count(r => r.Status == StageStatus.Done);
        var inProgress = resolved.Count(r => r.Status == StageStatus.InProgress);
        return new ProgressResult(Percent(done, inProgress, resolved.Count), done, inProgress, resolved);
    }

    public static decimal Percent(int done, int inProgress, int stageCount) =>
        stageCount == 0 ? 0m : Math.Round(100m * (done + 0.5m * inProgress) / stageCount, 1, MidpointRounding.AwayFromZero);

    /// <summary>Most advanced visible status wins when several photos show the same stage.</summary>
    public static int Rank(StageStatus s) => s switch
    {
        StageStatus.Done => 3,
        StageStatus.InProgress => 2,
        StageStatus.NotStarted => 1,
        _ => 0,
    };
}
