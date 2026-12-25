using Inspection.Api.Data;

namespace Inspection.Api.Ai;

public sealed class AiOptions
{
    public const string Section = "Ai";

    /// <summary>Demo (fixed results for the fixture photos, no key, no cost) or Anthropic.</summary>
    public string Provider { get; set; } = "Demo";

    /// <summary>Folder with the fixture photos and demo-ai.json (demo mode only).</summary>
    public string DemoFixturesPath { get; set; } = "fixtures";

    public string Model { get; set; } = "claude-opus-5-5";
    public string Effort { get; set; } = "medium";
    public int MaxTokens { get; set; } = 16000;
    /// <summary>US dollars per million tokens, for the cost written on each job.</summary>
    public decimal PriceInput { get; set; } = 4m;
    public decimal PriceCacheWrite { get; set; } = 5m;
    public decimal PriceCacheRead { get; set; } = 0.2m;
    public decimal PriceOutput { get; set; } = 20m;

    /// <summary>How long the worker sleeps when the queue is empty (it is also woken on enqueue).</summary>
    public TimeSpan PollInterval { get; set; } = TimeSpan.FromSeconds(2);

    public TimeSpan JobLease { get; set; } = TimeSpan.FromMinutes(10);

    public bool RunWorker { get; set; } = true;

    /// <summary>
    /// Folder with the company's rule cards (*.md): what to report, and what is normal at which stage. They are
    /// confidential, so they live on the server only. "projects/&lt;project id&gt;.md" in it adds facts about one site.
    /// Without it the AI works by the general instructions alone.
    /// </summary>
    public string? RuleCardsPath { get; set; }

    /// <summary>A second look at a close-up of every finding: drops false alarms and merges repeats. One more call per visit.</summary>
    public bool SecondReview { get; set; } = true;
    public string SecondReviewEffort { get; set; } = "high";

    /// <summary>
    /// Planned items that were not found (by a due schedule package) are also marked on the photos of their room, where
    /// they should be. One call per photo that shows such a room; an approximate mark, for the employee to check.
    /// </summary>
    public bool Placement { get; set; } = true;
    public string PlacementEffort { get; set; } = "high";
    /// <summary>When set, each plan picture sent for placement is also saved here (to see what the model saw).</summary>
    public string? PlacementDebugDir { get; set; }

    /// <summary>The model's words → this app's: element types → the drawing's, rule cards → the loaded ones. A word that is not listed stands for itself.</summary>
    public Dictionary<string, string> Mapping { get; set; } = new() { ["Grille"] = "Duct", ["TowelRadiator"] = "TowelRail" };

    /// <summary>
    /// The model's stage names (the project's stage list) → work package trades, comma-separated. Part of the AI mapping:
    /// set e.g. Ai__StageMapping__Electrical=electrical. A trade no stage maps to is judged by the drawing alone.
    /// </summary>
    public Dictionary<string, string> StageMapping { get; set; } = Inspection.Api.Reports.Trades.DefaultStageMapping();
}

public sealed record EllipseDto(double Cx, double Cy, double Rx, double Ry);

/// <param name="Jpeg">The photo, upright, at the size the model sees without shrinking it. Coordinates refer to this size.</param>
/// <param name="Trades">Trades that share a stage with another trade ("Walls and plaster": masonry, plaster): each is also rated on its own.</param>
public sealed record PhotoAnalysisInput(byte[] Jpeg, int Width, int Height, string OriginalSha256, IReadOnlyList<string> StageNames, int Attempt, Guid ProjectId,
    IReadOnlyList<string>? Trades = null);

/// <param name="CloseUp">Cut from the full-size photo, with some surroundings.</param>
public sealed record ReviewItem(string Ref, string PhotoRef, string Title, string Description, string? Question, string? RuleCode, byte[] CloseUp);
public sealed record SeenDevice(string Ref, string PhotoRef, string Type, int Count, string What, EllipseDto Ellipse);
/// <param name="Photos">Only the photos with devices; empty when no device is on two photos.</param>
public sealed record SecondReviewInput(IReadOnlyList<ReviewItem> Items, IReadOnlyList<ComparisonPhoto> Photos, IReadOnlyList<SeenDevice> Devices, Guid ProjectId);

public sealed record ComparedFinding(string Ref, string PhotoRef, string Title, string Description, EllipseDto Ellipse);

public sealed record ComparisonPhoto(string Ref, byte[] PreviewJpeg, string OriginalSha256);

public sealed record ComparisonInput(
    IReadOnlyList<ComparisonPhoto> PreviousPhotos,
    IReadOnlyList<ComparedFinding> Previous,
    IReadOnlyList<ComparisonPhoto> CurrentPhotos,
    IReadOnlyList<ComparedFinding> Current,
    int Attempt);

/// <summary>One planned thing that was not found, as numbered on the plan picture.</summary>
/// <param name="Ref">"M1", "M2", …; the number is the one drawn on the plan.</param>
/// <param name="Label">"Radiator", "Heating pipe".</param>
/// <param name="Run">A pipe, duct or cable: a line on the plan, not a point.</param>
public sealed record PlacementTarget(string Ref, string Label, bool Run);

/// <param name="Jpeg">The photo, upright, at the size the model sees. Pixel boxes refer to this size.</param>
/// <param name="PlanPng">The flat from above: walls, the photo's room highlighted, the targets numbered in red.</param>
/// <param name="RoomName">The room the employee chose for the photo; null = not chosen.</param>
public sealed record PlacementInput(byte[] Jpeg, int Width, int Height, byte[] PlanPng, string? RoomName, IReadOnlyList<PlacementTarget> Targets, Guid ProjectId);

/// <summary>What a provider returned: raw JSON text (not yet trusted) or an error.</summary>
public sealed record AiOutput(string Provider, string Model, string PromptVersion, string? RawJson, string? Error, decimal? CostUsd = null);

/// <summary>A vision model. Implementations only call the model; validation is done by <see cref="AnalysisValidator"/>.</summary>
public interface IVisionAnalyzer
{
    string Provider { get; }
    bool IsDemo { get; }
    Task<AiOutput> AnalyzePhotoAsync(PhotoAnalysisInput input, CancellationToken ct);
    Task<AiOutput> CompareAsync(ComparisonInput input, CancellationToken ct);

    /// <summary>False: findings go to the employee as they are (demo mode).</summary>
    bool HasSecondReview => false;
    Task<AiOutput> ReviewVisitAsync(SecondReviewInput input, CancellationToken ct) => throw new NotSupportedException();
    /// <summary>False: missing planned items are shown on the plan only, not marked on photos (demo mode).</summary>
    bool HasPlacement => false;
    Task<AiOutput> PlacePlannedAsync(PlacementInput input, CancellationToken ct) => throw new NotSupportedException();
    /// <summary>Codes of the loaded rule cards; empty without cards.</summary>
    IReadOnlySet<string> RuleCodes => EmptyCodes;
    private static readonly IReadOnlySet<string> EmptyCodes = new HashSet<string>();
}

// ----- validated results -----

/// <param name="Uncertain">The model said that it is not sure.</param>
/// <param name="ToCheck">The photo gives a reason to look closer; a drawing, a measurement or a person must settle it.</param>
/// <param name="UnknownLabel">A rule card or kind the model named that this app does not know.</param>
/// <param name="CircleCut">The model's circle went over the edge of the photo and was cut there.</param>
public sealed record ValidFinding(string Title, string Description, EllipseDto Ellipse, bool Uncertain,
    string? RuleCode = null, Urgency? Urgency = null, string? Question = null, bool ToCheck = false, string? UnknownLabel = null, bool CircleCut = false);

/// <summary>Something of the building that the model saw in the photo, in the drawing's types.</summary>
/// <param name="System">Null when the photo does not show what it belongs to.</param>
public sealed record ValidElement(string Type, string? System, int Count, InstalledState Installed, string What, bool Certain, EllipseDto Ellipse, bool CircleCut = false);

public sealed record ValidStage(string Stage, StageStatus Status, string Reason);

/// <param name="Outside">The photo shows the facade, the yard or the street: it says nothing about the inside of a flat.</param>
/// <param name="OpenEdges">Places where a person could fall that the model called open or with a gap.</param>
/// <param name="Notes">What was ignored in the model's answer, and why.</param>
/// <param name="Trades">Status of each trade asked about on its own (see PhotoAnalysisInput.Trades); missing for older results.</param>
public sealed record PhotoAnalysisResult(IReadOnlyList<ValidFinding> Findings, IReadOnlyList<ValidStage> Stages,
    IReadOnlyList<ValidElement>? Elements = null, IReadOnlyList<string>? Notes = null, bool Outside = false, IReadOnlyList<string>? OpenEdges = null,
    IReadOnlyDictionary<string, StageStatus>? Trades = null);

/// <param name="Items">The refs that are this finding; the first one is shown.</param>
public sealed record ReviewedFinding(IReadOnlyList<string> Items, string Title, string Description, bool Uncertain, Urgency Urgency, string? Question);
public sealed record DroppedItem(string Ref, string Reason);
/// <param name="SameDevices">Groups of refs that show the same physical device.</param>
public sealed record SecondReviewResult(IReadOnlyList<ReviewedFinding> Findings, IReadOnlyList<DroppedItem> Dropped, IReadOnlyList<IReadOnlyList<string>> SameDevices);

/// <param name="Ellipse">Where on the photo it should be; null when that place is not in the photo or cannot be told.</param>
/// <param name="Likely">The best reading of the photo, not a sure match.</param>
public sealed record PlacementMark(string Ref, EllipseDto? Ellipse, string Note, bool Likely = false);
public sealed record PlacementResult(IReadOnlyList<PlacementMark> Marks);

public sealed record ValidComparisonItem(string? PreviousRef, string? CurrentRef, ComparisonChange Change, string Note);

public sealed record ComparisonResult(IReadOnlyList<ValidComparisonItem> Items);

public sealed record Validated<T>(T? Value, IReadOnlyList<string> Errors) where T : class
{
    public bool Ok => Value is not null && Errors.Count == 0;
}
