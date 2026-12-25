using Inspection.Api.Ai;
using Inspection.Api.Data;

namespace Inspection.Api.Reports;

public sealed record NamedRef(Guid Id, string Name);

public sealed record PersonRef(Guid Id, string Name);

/// <summary>
/// A report as the employee reviews it and, once submitted, exactly as frozen in visits.snapshot_json.
/// </summary>
public sealed record ReportDocument(
    int SchemaVersion,
    Guid VisitId,
    ReportStatus Status,
    NamedRef Project,
    NamedRef Floor,
    NamedRef Flat,
    DateOnly VisitDate,
    string TimeZone,
    PersonRef? SubmittedBy,
    DateTimeOffset? SubmittedAt,
    IReadOnlyList<ReportPhoto> Photos,
    IReadOnlyList<ReportFinding> Findings,
    ReportProgress Progress,
    ReportComparison Comparison,
    ReportAi Ai,
    // Added after the first reports were saved: snapshots without it are the first visit of their day.
    int VisitNumber = 1,
    // The drawing revision the visit was made with; null without a drawing.
    int? DrawingRevision = null,
    // The comparison with the drawing; null without a drawing or when nothing is planned in the flat.
    ReportDrawingCheck? DrawingCheck = null,
    // What the photos show is there, drawing or not; null in reports from before this list existed.
    ReportInstalled? Installed = null,
    // The comparison with the work schedule; null when the visit has no schedule.
    ReportSchedule? Schedule = null);

public sealed record ReportPhoto(
    Guid Id,
    string? GoProFileName,
    DateTimeOffset CapturedAt,
    CaptureTimeSource CaptureTimeSource,
    string? CameraModel,
    string? CameraSerial,
    string Sha256,
    long SizeBytes,
    int Width,
    int Height,
    int PreviewWidth,
    int PreviewHeight,
    PhotoStatus Status,
    string? StatusReason,
    PersonRef UploadedBy,
    DateTimeOffset UploadedAt,
    // The room chosen on the plan; null = whole flat.
    NamedRef? Room = null);

/// <summary>Another place where the same problem is seen, on this or another photo.</summary>
public sealed record FindingSpot(Guid PhotoId, EllipseDto Ellipse);

public sealed record ReportFinding(
    Guid Id,
    Guid PhotoId,
    string Title,
    string Description,
    // Null: nothing marks it on the photo (late work the model did not locate).
    EllipseDto? Ellipse,
    bool Uncertain,
    FindingDecision Decision,
    string? Comment,
    PersonRef? DecidedBy,
    DateTimeOffset? DecidedAt,
    bool DecidedInBulk,
    Urgency? Urgency = null,
    // What a person has to find out on site.
    string? Question = null,
    FindingKind Kind = FindingKind.Ai,
    // Overdue findings: the late work package.
    string? Package = null,
    // Null in reports from before the groups: read it through FindingGroups.Of.
    FindingGroup? Group = null,
    // Why it is Uncertain; null in the other groups.
    string? UncertainReason = null,
    // Where it is: the photo's room, or the room a missing or late thing was checked in. Null = the whole flat.
    NamedRef? Room = null,
    // Overdue findings: the date the work was due, and how late it is.
    string? Due = null,
    int? DaysLate = null,
    // Missing findings: the row in DrawingCheck.Items.
    Guid? CheckId = null,
    // The other places the AI joined into this finding. Null when there are none, and in older reports.
    IReadOnlyList<FindingSpot>? AlsoOn = null);

public sealed record ReportProgress(
    bool Ready,
    decimal? Percent,
    int StageCount,
    int DoneCount,
    int InProgressCount,
    IReadOnlyList<ReportStage> Stages);

public sealed record ReportStage(
    Guid StageId,
    string Name,
    int SortOrder,
    StageStatus? AiStatus,
    StageStatus Status,
    string? Reason,
    Guid? PhotoId,
    string? Label,
    DateOnly? CarriedFromDate);

/// <summary>Kind: FirstInspection, Compared, Pending (AI still working) or Failed.</summary>
public sealed record ReportComparison(
    string Kind,
    string? Message,
    Guid? BaseVisitId,
    DateOnly? BaseVisitDate,
    IReadOnlyList<string> NotSubmittedNotices,
    decimal? PreviousPercent,
    decimal? CurrentPercent,
    decimal? ChangePoints,
    IReadOnlyList<string> StagesDoneSince,
    IReadOnlyList<string> StagesRemaining,
    IReadOnlyList<ReportComparisonItem> Findings,
    // The base visit's number within its day (2 for the second visit that day); null for a first inspection.
    int? BaseVisitNumber = null);

/// <param name="DefectId">The flat's defect this is about. Null for something new until the report is submitted, and in old reports.</param>
/// <param name="OpenSince">The visit that found it first.</param>
/// <param name="Closed">A person said that it is fixed.</param>
/// <param name="Group">Of this visit's finding; without one, of the earlier finding. Null in reports from before the groups.</param>
public sealed record ReportComparisonItem(ComparisonChange Change, ComparedSide? Previous, ComparedSide? Current, string Note,
    Guid? DefectId = null, DateOnly? OpenSince = null, bool Closed = false, FindingGroup? Group = null);

public sealed record ComparedSide(Guid FindingId, Guid PhotoId, string Title, string Description, EllipseDto Ellipse, bool Uncertain, FindingDecision Decision,
    // The visit this photo is from; it can be older than the compared one.
    DateOnly? SeenOn = null);

public sealed record ReportAi(string Provider, bool Demo, string Notice);

/// <param name="Plan">The flat as drawn in that revision, kept in the report so that it can always be shown as it was.</param>
/// <param name="ComparedWith">The visit the changes refer to; null when there is no earlier comparison.</param>
/// <param name="Placed">Missing items marked on photos where they should be (an AI estimate); empty in older reports.</param>
/// <param name="Placing">The marks are being made now.</param>
public sealed record ReportDrawingCheck(int Revision, IReadOnlyList<ReportCheck> Items, IReadOnlyList<SeenNotPlanned> NotInDrawing,
    Inspection.Api.DrawingImport.FloorPlan Plan, DateOnly? ComparedWith, IReadOnlyList<ReportPlacedMark>? Placed = null, bool Placing = false);

/// <summary>Where on a photo a missing item should be. <paramref name="CheckId"/> is the row in Items it belongs to.</summary>
/// <param name="Likely">The AI's best reading of the photo, not a sure match: "probably here".</param>
public sealed record ReportPlacedMark(Guid CheckId, Guid PhotoId, string Label, EllipseDto Ellipse, string Note, bool Likely = false);

/// <param name="Key">Matches the plan's elements: "heating|Pipe" for pipes and cables, "|Radiator" for devices.</param>
/// <param name="Room">Null = the whole flat.</param>
/// <param name="Seen">Devices: how many different ones. Pipes and cables: 1 when seen.</param>
/// <param name="Present">The final word: seen, or the employee says that it is there.</param>
/// <param name="Change">Compared with the last submitted visit: InstalledSince, StillMissing, NotCheckedNow (missing then, not photographed or
/// not clear now) or NewlyMissing. What a person rejected was there.</param>
/// <param name="FindingId">The Missing finding a person decides about.</param>
/// <param name="Group">Of that finding, or of the earlier visit's when this report has none. Null when there was none.</param>
public sealed record ReportCheck(Guid Id, string Key, NamedRef? Room, string System, string Type, string Label, string Unit, double Planned, int Seen,
    CheckStatus Status, CheckSource Source, FindingDecision Decision, bool Present, string? Comment, bool FewPhotos, Guid? PhotoId, string? Change,
    Guid? FindingId = null, FindingGroup? Group = null);

/// <summary>Seen, but not planned in this flat. For information; not an error by itself.</summary>
public sealed record SeenNotPlanned(string Label, int Count, Guid PhotoId);

/// <param name="ComparedWith">The visit the changes refer to; null for the first visit of the flat.</param>
public sealed record ReportInstalled(IReadOnlyList<ReportSeenItem> Items, DateOnly? ComparedWith);

/// <summary>How many were seen in each state. Pipes, ducts and cables: 1 = seen in that state.</summary>
public sealed record ReportSeenState(int Installed, int Started, int Loose);

/// <param name="Key">"heating|Pipe", "|Pipe" (kind not visible) or "|Radiator".</param>
/// <param name="Run">A pipe, duct or cable: seen or not, never counted.</param>
/// <param name="What">The AI's words about the most finished one, on <paramref name="PhotoId"/>.</param>
/// <param name="Before">The state at the compared visit; null when it was not seen then or there is nothing to compare with.</param>
public sealed record ReportSeenItem(string Key, string Label, string Type, bool Run, ReportSeenState State, Guid PhotoId, string What,
    ReportSeenState? Before, SeenChange? Change,
    // The least finished one, when it is less finished than the one above: a loose pipe next to fixed ones is what people look for.
    ReportSeenOther? Unfinished = null);

public sealed record ReportSeenOther(InstalledState State, string What, Guid PhotoId);

/// <summary>Since the compared visit. NotSeenNow can also mean that nobody photographed it this time.</summary>
public enum SeenChange { New, Progress, Same, Less, NotSeenNow }

/// <param name="Revision">The schedule revision the visit was judged against.</param>
/// <param name="Plan">The flat as drawn, for the markers; null without a drawing.</param>
/// <param name="ComparedWith">The visit the changes refer to; null when there is none with a schedule.</param>
public sealed record ReportSchedule(int Revision, IReadOnlyList<ReportPackageCheck> Items, Inspection.Api.DrawingImport.FloorPlan? Plan, DateOnly? ComparedWith);

/// <param name="Room">Null = the whole flat.</param>
/// <param name="DueLabel">The date the result refers to: the finish when it should be done, the start when it should be in progress.</param>
/// <param name="Markers">Where the expected work is on the floor plan, [x, y] in 0–1 coordinates of the floor.</param>
/// <param name="Change">Since the compared visit. Late then: DoneLate, StartedLate, DateMoved (the schedule gives it more time now), StillLate or
/// NotCheckedNow (not photographed now). Not late then, or a person rejected it: NewlyLate.</param>
/// <param name="DoneDaysLate">DoneLate, StartedLate: how many days after the due date it was seen done or started.</param>
/// <param name="Group">Of its Overdue finding, or of the earlier visit's when this report has none. Null when there was none.</param>
public sealed record ReportPackageCheck(Guid Id, Guid PackageKey, string Package, string Trade, NamedRef? Room, string StartLabel, string FinishLabel,
    string DueLabel, ExpectedState Expected, SeenState Seen, ScheduleResult Result, int? DaysLate, string Note, Guid? FindingId,
    IReadOnlyList<double[]> Markers, string? Change, int? DoneDaysLate, FindingGroup? Group = null);
