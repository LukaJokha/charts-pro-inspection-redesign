using Microsoft.AspNetCore.Identity;

namespace Inspection.Api.Data;

// ---------- users (Identity) ----------

public sealed class AppUser : IdentityUser<Guid>
{
    public string DisplayName { get; set; } = "";

    /// <summary>May create projects (and becomes their supervisor). Set by the seed step only.</summary>
    public bool CanCreateProjects { get; set; }
}

// ---------- enums: stored as text so new values (e.g. ReportStatus.Approved) need no data migration ----------

public enum ProjectRole { Supervisor, Employee }

/// <summary>Report status of a visit. A list of values that can grow, for example Approved or Returned later.</summary>
public enum ReportStatus { Draft, Submitted }

public enum PhotoStatus { Waiting, Analyzing, Done, NoIssuesFound, Failed, Dismissed }

public enum PhotoContentKind { Original, Preview }

public enum CaptureTimeSource { Exif, Upload }

public enum FindingDecision { Pending, Approved, Rejected }

public enum StageStatus { NotStarted, InProgress, Done, NotVisible }

/// <summary>
/// Ai: drafted by the model from a photo. Overdue: made by the server from the schedule (work that should be done by now).
/// Missing: made by the server from the drawing (planned, but not seen on the photos).
/// </summary>
public enum FindingKind { Ai, Overdue, Missing }

/// <summary>Where a finding is shown, in this order. Decided by <see cref="Reports.FindingGroups"/> alone.</summary>
public enum FindingGroup { Issue, Deadline, Uncertain }

public enum ScheduleStatus { Draft, Published }

/// <summary>How the supervisor typed a date: "2027" (Year), "2027-03" (Month) or "2027-03-31" (Day).</summary>
public enum DatePrecision { Day, Month, Year }

/// <summary>What the schedule expects on a visit date.</summary>
public enum ExpectedState { NotDue, InProgress, Done }

/// <summary>What the photos show of a work package in one place.</summary>
public enum SeenState { NotChecked, NotStarted, InProgress, Done }

/// <summary>Expected compared with seen. NotChecked: the place was not photographed, or the photos do not show the work.</summary>
public enum ScheduleResult { OnTrack, Late, NotDue, NotChecked }

/// <summary>NotPhotographed: the previous finding's place is not in this visit's photos, so nothing can be said about it.
/// StillVisible: the photos show that it is still there, but no finding of this visit describes it.</summary>
public enum ComparisonChange { New, Worse, Unchanged, Better, Gone, NotPhotographed, StillVisible }

public enum ComparisonState { NotNeeded, Pending, Done, Failed }

/// <summary>Placement: where planned items that are missing should be, marked on a photo of their room.</summary>
public enum AiJobKind { PhotoAnalysis, Comparison, SecondReview, Placement }

/// <summary>Now: can hurt a person, or will be covered or get worse soon. Soon: before the next work here.</summary>
public enum Urgency { Now, Soon, Later }

/// <summary>Started: partly fixed, or only its connections are there. Loose: material lying around.</summary>
public enum InstalledState { Installed, Started, Loose }

/// <summary>The second look at the findings. Failed: the findings were kept as the first look made them.</summary>
public enum SecondReviewState { NotNeeded, Pending, Done, Failed }

/// <summary>
/// Present: planned and seen. Missing: planned, the place was photographed, not (all) seen. NotChecked: the place was not
/// photographed. Unclear: something like it was seen, but not which system. NotDue: the supervisor does not check it yet.
/// </summary>
public enum CheckStatus { Present, Missing, NotChecked, Unclear, NotDue }

public enum CheckSource { Ai, Employee }

public enum DefectStatus { Open, Closed }

public enum AiJobStatus { Queued, Running, Succeeded, Failed }

/// <summary>Waiting → Reading → ReadyForReview → Published → Superseded (a newer revision was published), or Failed.</summary>
public enum DrawingStatus { Waiting, Reading, ReadyForReview, Published, Superseded, Failed }

// ---------- project structure ----------

public sealed class Project
{
    public Guid Id { get; set; }
    public string Name { get; set; } = "";
    /// <summary>IANA time zone. Visit dates are calendar dates in this zone.</summary>
    public string TimeZone { get; set; } = "Asia/Tbilisi";
    public DateTimeOffset CreatedAt { get; set; }
    public Guid CreatedById { get; set; }
    /// <summary>What the supervisor wants compared with the drawing now: JSON list of check keys ("heating|Pipe", "|Radiator").</summary>
    public string ChecksDueJson { get; set; } = "[]";
}

public sealed class ProjectMember
{
    public Guid ProjectId { get; set; }
    public Guid UserId { get; set; }
    public ProjectRole Role { get; set; }
    public DateTimeOffset AddedAt { get; set; }
    public Guid AddedById { get; set; }
    public AppUser? User { get; set; }
}

public sealed class Floor
{
    public Guid Id { get; set; }
    public Guid ProjectId { get; set; }
    public string Name { get; set; } = "";
    public int SortOrder { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public List<Flat> Flats { get; set; } = [];

    /// <summary>The published drawing revision this floor comes from. Null = typed in by hand.</summary>
    public Guid? DrawingId { get; set; }
    /// <summary>Metres, from the drawing or filled in by the supervisor.</summary>
    public double? Elevation { get; set; }
    public double? Height { get; set; }
    /// <summary>Size of the plan in metres: 0–1 coordinates are fractions of these.</summary>
    public double? PlanWidth { get; set; }
    public double? PlanDepth { get; set; }
    /// <summary>Walls in 0–1 coordinates (JSON list of <see cref="DrawingImport.PlanWall"/>).</summary>
    public string? PlanJson { get; set; }
    /// <summary>No longer in the published drawing. Never deleted: visits and reports refer to it.</summary>
    public DateTimeOffset? ArchivedAt { get; set; }
}

public sealed class Flat
{
    public Guid Id { get; set; }
    public Guid ProjectId { get; set; }
    public Guid FloorId { get; set; }
    public string Name { get; set; } = "";
    public int SortOrder { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public Floor? Floor { get; set; }

    /// <summary>Outline in 0–1 coordinates of the floor: JSON list of rings [x, y, x, y, …]. Null = typed in by hand.</summary>
    public string? OutlineJson { get; set; }
    public double? LabelX { get; set; }
    public double? LabelY { get; set; }
    public double? AreaM2 { get; set; }
    public DateTimeOffset? ArchivedAt { get; set; }
}

/// <summary>A room inside a flat, from the published drawing.</summary>
public sealed class Room
{
    public Guid Id { get; set; }
    public Guid ProjectId { get; set; }
    public Guid FlatId { get; set; }
    public string Name { get; set; } = "";
    public int SortOrder { get; set; }
    public string OutlineJson { get; set; } = "[]";
    public double LabelX { get; set; }
    public double LabelY { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? ArchivedAt { get; set; }
}

// ---------- drawings ----------

/// <summary>One uploaded DWG/DXF file: a revision of the project's drawing.</summary>
public sealed class Drawing
{
    public Guid Id { get; set; }
    public Guid ProjectId { get; set; }
    public int Revision { get; set; }
    public string FileName { get; set; } = "";
    public string Sha256 { get; set; } = "";
    public long SizeBytes { get; set; }
    public DrawingStatus Status { get; set; }
    public string? StatusReason { get; set; }
    public Guid UploadedById { get; set; }
    public DateTimeOffset UploadedAt { get; set; }
    public DateTimeOffset? LockedUntil { get; set; }
    public int Attempts { get; set; }
    public Guid? PublishedById { get; set; }
    public DateTimeOffset? PublishedAt { get; set; }
    public double? UnitToMetres { get; set; }
    /// <summary>The floor areas on the sheet (JSON list of FloorRegion). Null until the first read.</summary>
    public string? FloorsJson { get; set; }
    /// <summary>Everything read from the file, with the supervisor's corrections (JSON Draft). Kept after publishing, so an
    /// old revision can always be shown again.</summary>
    public string? DraftJson { get; set; }
    /// <summary>Raised with every correction, so two open browser tabs cannot overwrite each other.</summary>
    public int DraftVersion { get; set; }
}

/// <summary>The original file, kept apart from <see cref="Drawing"/> so lists never load it.</summary>
public sealed class DrawingFile
{
    public Guid DrawingId { get; set; }
    public byte[] Bytes { get; set; } = [];
}

public sealed class DrawingLayer
{
    public Guid DrawingId { get; set; }
    public string LayerName { get; set; } = "";
    /// <summary>Walls, Flats, Rooms, Pipes, Cables, Other or Ignore.</summary>
    public string Category { get; set; } = "";
    public string? System { get; set; }
    public string Lines { get; set; } = "";
    /// <summary>What is on the layer, to help the supervisor decide (JSON).</summary>
    public string InfoJson { get; set; } = "{}";
}

public sealed class DrawingBlock
{
    public Guid DrawingId { get; set; }
    public string BlockName { get; set; } = "";
    /// <summary>Null and not ignored = not decided yet.</summary>
    public string? ElementType { get; set; }
    public bool Ignored { get; set; }
    public int Count { get; set; }
    public string Systems { get; set; } = "";
}

/// <summary>
/// Planned work from one published revision: one kind of thing in one place ("Heating pipe Ø32, flat 12, 18.4 m").
/// Rows of older revisions stay, for the reports made with them.
/// </summary>
public sealed class ExpectedElement
{
    public Guid Id { get; set; }
    public Guid ProjectId { get; set; }
    public Guid DrawingId { get; set; }
    public Guid FloorId { get; set; }
    /// <summary>Null = common area.</summary>
    public Guid? FlatId { get; set; }
    public Guid? RoomId { get; set; }
    public string System { get; set; } = "";
    public string Type { get; set; } = "";
    public string Name { get; set; } = "";
    /// <summary>"m" or "pcs".</summary>
    public string Unit { get; set; } = "";
    public double Quantity { get; set; }
    /// <summary>{"lines":[[x,y,…]],"points":[x,y,…]} in 0–1 coordinates of the floor.</summary>
    public string GeometryJson { get; set; } = "{}";
}

public sealed class Stage
{
    public Guid Id { get; set; }
    public Guid ProjectId { get; set; }
    public string Name { get; set; } = "";
    public int SortOrder { get; set; }
}

// ---------- visits and photos ----------

/// <summary>
/// One inspection of a flat. Photos taken on a date go into that date's open (draft) visit; once it is submitted,
/// later photos the same day start the next visit (Number 2, 3, ...), which is compared with the earlier one.
/// Holds the report status and, once submitted, the frozen snapshot.
/// </summary>
public sealed class Visit
{
    public Guid Id { get; set; }
    public Guid ProjectId { get; set; }
    public Guid FlatId { get; set; }
    public DateOnly VisitDate { get; set; }
    /// <summary>1 for the first visit of the flat on VisitDate, 2 for the next one that day, and so on.</summary>
    public int Number { get; set; } = 1;
    public ReportStatus Status { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public Guid CreatedById { get; set; }
    public DateTimeOffset? SubmittedAt { get; set; }
    public Guid? SubmittedById { get; set; }
    /// <summary>Saved at submission only; computed by ProgressService.</summary>
    public decimal? ProgressPercent { get; set; }
    public Guid? ComparisonBaseVisitId { get; set; }
    public ComparisonState ComparisonState { get; set; }
    /// <summary>The report exactly as submitted (JSON text). Never changed afterwards.</summary>
    public string? SnapshotJson { get; set; }
    public string? SnapshotSha256 { get; set; }
    /// <summary>The drawing revision in force when the visit started. Null = the project had none.</summary>
    public Guid? DrawingId { get; set; }
    public SecondReviewState SecondReviewState { get; set; }
    /// <summary>Planned things confirmed missing, saved at submission.</summary>
    public int? MissingCount { get; set; }
    /// <summary>When this submitted report's findings were added to the flat's list of defects.</summary>
    public DateTimeOffset? DefectsAppliedAt { get; set; }
    /// <summary>The schedule revision the visit is judged against. Null = the project had no schedule.</summary>
    public Guid? ScheduleRevisionId { get; set; }
    /// <summary>Work packages found late (and not rejected), saved at submission.</summary>
    public int? LateCount { get; set; }
    public Flat? Flat { get; set; }
}

public sealed class Photo
{
    public Guid Id { get; set; }
    public Guid ProjectId { get; set; }
    public Guid VisitId { get; set; }
    /// <summary>The room the employee chose on the plan. Null = whole flat.</summary>
    public Guid? RoomId { get; set; }
    /// <summary>The AI says it shows the facade, the yard or the street: no evidence about what is inside the flat.</summary>
    public bool Outside { get; set; }
    public Guid UploadedById { get; set; }
    public DateTimeOffset UploadedAt { get; set; }
    public string Sha256 { get; set; } = "";
    public long SizeBytes { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
    public int PreviewWidth { get; set; }
    public int PreviewHeight { get; set; }
    public DateTimeOffset CapturedAt { get; set; }
    public CaptureTimeSource CaptureTimeSource { get; set; }
    public string? CameraModel { get; set; }
    public string? CameraSerial { get; set; }
    /// <summary>Path on the GoPro card, e.g. 100GOPRO/GOPR0042.JPG.</summary>
    public string? GoProFileName { get; set; }
    public PhotoStatus Status { get; set; }
    public string? StatusReason { get; set; }
}

/// <summary>Photo bytes, kept apart from <see cref="Photo"/> so photo lists never load them. Temporary storage.</summary>
public sealed class PhotoContent
{
    public Guid PhotoId { get; set; }
    public PhotoContentKind Kind { get; set; }
    public string ContentType { get; set; } = "image/jpeg";
    public string Sha256 { get; set; } = "";
    public long SizeBytes { get; set; }
    public byte[] Bytes { get; set; } = [];
}

// ---------- AI output and review ----------

public sealed class Finding
{
    public Guid Id { get; set; }
    public Guid ProjectId { get; set; }
    public Guid VisitId { get; set; }
    public Guid PhotoId { get; set; }
    public Guid AiJobId { get; set; }
    public int SortOrder { get; set; }
    public string Title { get; set; } = "";
    public string Description { get; set; } = "";
    /// <summary>Ellipse in 0–1 coordinates of the oriented photo.</summary>
    public double Cx { get; set; }
    public double Cy { get; set; }
    public double Rx { get; set; }
    public double Ry { get; set; }
    /// <summary>The same as Group == Uncertain. Draws the circle dashed.</summary>
    public bool Uncertain { get; set; }
    /// <summary>Set by the server when it makes the finding (<see cref="Reports.FindingGroups.Set"/>); no request can change it.</summary>
    public FindingGroup Group { get; set; }
    /// <summary>Why it is Uncertain, in plain words. Null in the other groups.</summary>
    public string? UncertainReason { get; set; }
    /// <summary>The model gave a label (a rule card, a kind) that this app does not know.</summary>
    public string? UnknownLabel { get; set; }
    /// <summary>The model's circle went over the edge of the photo and was cut there.</summary>
    public bool CircleCut { get; set; }
    public FindingDecision Decision { get; set; }
    public Guid? DecidedById { get; set; }
    public DateTimeOffset? DecidedAt { get; set; }
    public string? DecisionComment { get; set; }
    public bool DecidedInBulk { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public string? RuleCode { get; set; }
    public Urgency? Urgency { get; set; }
    /// <summary>What a person has to find out on site.</summary>
    public string? Question { get; set; }
    public DateTimeOffset? SecondReviewedAt { get; set; }
    /// <summary>Set when the second look dropped or merged it. Kept for checking the AI, left out of every list and report.</summary>
    public string? DroppedReason { get; set; }
    /// <summary>The second look joined it with this finding: the same problem, on this photo too. The report circles both places.</summary>
    public Guid? MergedIntoId { get; set; }
    /// <summary>The flat's defect this finding shows. Set when the report is submitted, for approved findings only.</summary>
    public Guid? DefectId { get; set; }
    public FindingKind Kind { get; set; }
    /// <summary>Overdue findings: the late work package.</summary>
    public Guid? WorkPackageId { get; set; }
    /// <summary>Nothing marks the place on the photo (a missing thing, or late work the model gave no location for).</summary>
    public bool NoCircle { get; set; }
}

/// <summary>
/// A problem in a flat that lives longer than one visit. It opens with the first approved finding and stays open, also
/// when nobody photographs the place again, until a person closes it. The AI never closes one.
/// </summary>
public sealed class Defect
{
    public Guid Id { get; set; }
    public Guid ProjectId { get; set; }
    public Guid FlatId { get; set; }
    public DefectStatus Status { get; set; }
    public Guid OpenedVisitId { get; set; }
    public DateOnly OpenedOn { get; set; }
    /// <summary>The newest approved finding that shows it: what it looked like last.</summary>
    public Guid LatestFindingId { get; set; }
    public DateOnly LastSeenOn { get; set; }
    public Guid? ClosedById { get; set; }
    public DateTimeOffset? ClosedAt { get; set; }
    /// <summary>The draft visit during which it was closed, so that this visit's report still shows it.</summary>
    public Guid? ClosedInVisitId { get; set; }
    public string? ClosedComment { get; set; }
}

/// <summary>A part of the building that the AI saw in one photo, in the drawing's types.</summary>
public sealed class SeenElement
{
    public Guid Id { get; set; }
    public Guid ProjectId { get; set; }
    public Guid VisitId { get; set; }
    public Guid PhotoId { get; set; }
    public Guid AiJobId { get; set; }
    public string Type { get; set; } = "";
    /// <summary>Null when the photo does not show what it belongs to.</summary>
    public string? System { get; set; }
    public int Count { get; set; }
    public InstalledState Installed { get; set; }
    public string What { get; set; } = "";
    public bool Certain { get; set; }
    public double Cx { get; set; }
    public double Cy { get; set; }
    public double Rx { get; set; }
    public double Ry { get; set; }
    /// <summary>The model's circle went over the edge of the photo and was cut there.</summary>
    public bool CircleCut { get; set; }
    /// <summary>The same device on another photo of the visit; its own id when it was compared and is alone. Null = not compared yet.</summary>
    public Guid? SameAsId { get; set; }
}

/// <summary>One line of the comparison with the drawing: one kind of planned work in one place of the visit's flat.</summary>
public sealed class ElementCheck
{
    public Guid Id { get; set; }
    public Guid ProjectId { get; set; }
    public Guid VisitId { get; set; }
    /// <summary>Null = the whole flat.</summary>
    public Guid? RoomId { get; set; }
    public string System { get; set; } = "";
    public string Type { get; set; } = "";
    public string Unit { get; set; } = "";
    public double Planned { get; set; }
    /// <summary>Devices: how many different ones were seen. Pipes and cables: 1 when seen.</summary>
    public int Seen { get; set; }
    public CheckStatus Status { get; set; }
    public CheckSource Source { get; set; }
    /// <summary>For Missing: Approved = really missing, Rejected = it is there, the AI missed it. Always the same as its finding's.</summary>
    public FindingDecision Decision { get; set; }
    public Guid? DecidedById { get; set; }
    public DateTimeOffset? DecidedAt { get; set; }
    public string? Comment { get; set; }
    /// <summary>Fewer than two photos of the place.</summary>
    public bool FewPhotos { get; set; }
    public Guid? PhotoId { get; set; }
    /// <summary>The Missing finding a person decides about; null for every other status, and in reports from before Missing items were findings.</summary>
    public Guid? FindingId { get; set; }
}

/// <summary>The AI's status for one stage on one visit (merged over the visit's photos).</summary>
public sealed class StageEstimate
{
    public Guid Id { get; set; }
    public Guid VisitId { get; set; }
    public Guid StageId { get; set; }
    public StageStatus Status { get; set; }
    public string Reason { get; set; } = "";
    public Guid? PhotoId { get; set; }
    public Guid? AiJobId { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

public sealed class ComparisonItem
{
    public Guid Id { get; set; }
    public Guid VisitId { get; set; }
    public Guid BaseVisitId { get; set; }
    public Guid? PreviousFindingId { get; set; }
    public Guid? CurrentFindingId { get; set; }
    public ComparisonChange Change { get; set; }
    public string Note { get; set; } = "";
    public Guid AiJobId { get; set; }
}

public sealed class AiJob
{
    public Guid Id { get; set; }
    public AiJobKind Kind { get; set; }
    public Guid ProjectId { get; set; }
    public Guid VisitId { get; set; }
    public Guid? PhotoId { get; set; }
    public Guid? BaseVisitId { get; set; }
    public AiJobStatus Status { get; set; }
    /// <summary>1 for the first run; each retry is a new row with the next number.</summary>
    public int Attempt { get; set; }
    public string? Provider { get; set; }
    public string? Model { get; set; }
    public string? PromptVersion { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? StartedAt { get; set; }
    public DateTimeOffset? FinishedAt { get; set; }
    public DateTimeOffset? LockedUntil { get; set; }
    public Guid? RequestedById { get; set; }
    /// <summary>What the call(s) of this job cost, from the tokens the provider reported. Null when unknown (demo).</summary>
    public decimal? CostUsd { get; set; }
    /// <summary>Raw model output (validated or not) for diagnosis.</summary>
    public string? RawOutput { get; set; }
    /// <summary>Validated, normalised result.</summary>
    public string? ResultJson { get; set; }
    public string? Error { get; set; }
}

// ---------- history ----------

public sealed class AuditEvent
{
    public long Id { get; set; }
    public DateTimeOffset At { get; set; }
    public Guid? ProjectId { get; set; }
    public Guid? UserId { get; set; }
    public string UserName { get; set; } = "";
    /// <summary>Supervisor, Employee, AI or System.</summary>
    public string Role { get; set; } = "";
    public bool IsAi { get; set; }
    public string Action { get; set; } = "";
    public string Entity { get; set; } = "";
    public Guid? EntityId { get; set; }
    public string? BeforeJson { get; set; }
    public string? AfterJson { get; set; }
    public string? Reason { get; set; }
}

// ---------- schedule ----------

/// <summary>One version of the project's work schedule. Editing a published schedule makes a new Draft; publishing it
/// makes it the one in force. Old revisions stay, for the reports judged against them.</summary>
public sealed class ScheduleRevision
{
    public Guid Id { get; set; }
    public Guid ProjectId { get; set; }
    public int Number { get; set; }
    public ScheduleStatus Status { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public Guid CreatedById { get; set; }
    public Guid? PublishedById { get; set; }
    public DateTimeOffset? PublishedAt { get; set; }
}

/// <summary>Work that must be done in a part of the building between two dates ("Blocks, Floor 2, by March 2027").</summary>
public sealed class WorkPackage
{
    public Guid Id { get; set; }
    public Guid RevisionId { get; set; }
    /// <summary>The same package in every revision: copied along, so visits can be compared across revisions.</summary>
    public Guid Key { get; set; }
    public string Name { get; set; } = "";
    /// <summary>One of <see cref="Reports.Trades.All"/>; the model's stages are mapped to trades.</summary>
    public string Trade { get; set; } = "";
    /// <summary>The first day of what was typed.</summary>
    public DateOnly StartOn { get; set; }
    public DatePrecision StartPrecision { get; set; }
    /// <summary>The last day of what was typed: "2027" is 31 December 2027.</summary>
    public DateOnly FinishOn { get; set; }
    public DatePrecision FinishPrecision { get; set; }
    public int SortOrder { get; set; }
}

/// <summary>Where a package applies. Both null = the whole building.</summary>
public sealed class WorkPackageScope
{
    public Guid Id { get; set; }
    public Guid PackageId { get; set; }
    public Guid? FloorId { get; set; }
    public Guid? FlatId { get; set; }
}

/// <summary>What a package delivers in the drawing: an element type ("Socket") or a layer ("ELECTRIC CABLE").</summary>
public sealed class WorkPackageDeliverable
{
    public Guid Id { get; set; }
    public Guid PackageId { get; set; }
    public string? ElementType { get; set; }
    public string? LayerName { get; set; }
}

public sealed class WorkPackageDependency
{
    public Guid PackageId { get; set; }
    public Guid DependsOnPackageId { get; set; }
}

/// <summary>One package in one place of a visit: what the schedule expects, what the photos show, and the result.</summary>
public sealed class PackageCheck
{
    public Guid Id { get; set; }
    public Guid ProjectId { get; set; }
    public Guid VisitId { get; set; }
    public Guid PackageId { get; set; }
    public Guid FlatId { get; set; }
    /// <summary>Null = the whole flat.</summary>
    public Guid? RoomId { get; set; }
    public ExpectedState Expected { get; set; }
    public SeenState Seen { get; set; }
    public ScheduleResult Result { get; set; }
    public int? DaysLate { get; set; }
    /// <summary>The Overdue finding of a Late check.</summary>
    public Guid? FindingId { get; set; }
    /// <summary>Why the photos say so, in plain words.</summary>
    public string Note { get; set; } = "";
    /// <summary>Where the expected work is on the floor plan: JSON list of [x, y] in 0–1 coordinates of the floor.</summary>
    public string MarkersJson { get; set; } = "[]";
}
