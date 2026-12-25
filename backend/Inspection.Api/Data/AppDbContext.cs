using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace Inspection.Api.Data;

/// <summary>
/// Identity users (no global roles: roles are per project, in project_members) plus the inspection tables.
/// Table and column names are snake_case.
/// </summary>
public sealed class AppDbContext(DbContextOptions<AppDbContext> options)
    : IdentityUserContext<AppUser, Guid>(options)
{
    public DbSet<Project> Projects => Set<Project>();
    public DbSet<ProjectMember> ProjectMembers => Set<ProjectMember>();
    public DbSet<Floor> Floors => Set<Floor>();
    public DbSet<Flat> Flats => Set<Flat>();
    public DbSet<Room> Rooms => Set<Room>();
    public DbSet<Drawing> Drawings => Set<Drawing>();
    public DbSet<DrawingFile> DrawingFiles => Set<DrawingFile>();
    public DbSet<DrawingLayer> DrawingLayers => Set<DrawingLayer>();
    public DbSet<DrawingBlock> DrawingBlocks => Set<DrawingBlock>();
    public DbSet<ExpectedElement> ExpectedElements => Set<ExpectedElement>();
    public DbSet<Stage> Stages => Set<Stage>();
    public DbSet<Visit> Visits => Set<Visit>();
    public DbSet<Photo> Photos => Set<Photo>();
    public DbSet<PhotoContent> PhotoContents => Set<PhotoContent>();
    public DbSet<Finding> Findings => Set<Finding>();
    public DbSet<Defect> Defects => Set<Defect>();
    public DbSet<SeenElement> SeenElements => Set<SeenElement>();
    public DbSet<ElementCheck> ElementChecks => Set<ElementCheck>();
    public DbSet<StageEstimate> StageEstimates => Set<StageEstimate>();
    public DbSet<ComparisonItem> ComparisonItems => Set<ComparisonItem>();
    public DbSet<AiJob> AiJobs => Set<AiJob>();
    public DbSet<AuditEvent> AuditEvents => Set<AuditEvent>();
    public DbSet<ScheduleRevision> ScheduleRevisions => Set<ScheduleRevision>();
    public DbSet<WorkPackage> WorkPackages => Set<WorkPackage>();
    public DbSet<WorkPackageScope> WorkPackageScopes => Set<WorkPackageScope>();
    public DbSet<WorkPackageDeliverable> WorkPackageDeliverables => Set<WorkPackageDeliverable>();
    public DbSet<WorkPackageDependency> WorkPackageDependencies => Set<WorkPackageDependency>();
    public DbSet<PackageCheck> PackageChecks => Set<PackageCheck>();

    protected override void ConfigureConventions(ModelConfigurationBuilder b)
    {
        b.Properties<Enum>().HaveConversion<string>().HaveMaxLength(32);
    }

    protected override void OnModelCreating(ModelBuilder b)
    {
        base.OnModelCreating(b);

        b.Entity<AppUser>(e =>
        {
            e.ToTable("users");
            e.Property(x => x.DisplayName).HasMaxLength(100);
        });
        b.Entity<IdentityUserClaim<Guid>>().ToTable("user_claims");
        b.Entity<IdentityUserLogin<Guid>>().ToTable("user_logins");
        b.Entity<IdentityUserToken<Guid>>().ToTable("user_tokens");

        b.Entity<Project>(e =>
        {
            e.Property(x => x.Name).HasMaxLength(200);
            e.Property(x => x.TimeZone).HasMaxLength(64);
            e.Property(x => x.ChecksDueJson).HasDefaultValue("[]");
        });

        b.Entity<ProjectMember>(e =>
        {
            e.HasKey(x => new { x.ProjectId, x.UserId });
            e.HasOne<Project>().WithMany().HasForeignKey(x => x.ProjectId);
            e.HasOne(x => x.User).WithMany().HasForeignKey(x => x.UserId);
        });

        b.Entity<Floor>(e =>
        {
            e.Property(x => x.Name).HasMaxLength(100);
            e.HasIndex(x => new { x.ProjectId, x.Name }).IsUnique().HasFilter("archived_at IS NULL");
            e.HasOne<Project>().WithMany().HasForeignKey(x => x.ProjectId);
            e.HasMany(x => x.Flats).WithOne(x => x.Floor).HasForeignKey(x => x.FloorId);
        });

        b.Entity<Flat>(e =>
        {
            e.Property(x => x.Name).HasMaxLength(100);
            e.HasIndex(x => new { x.FloorId, x.Name }).IsUnique().HasFilter("archived_at IS NULL");
            e.HasIndex(x => x.ProjectId);
        });

        b.Entity<Room>(e =>
        {
            e.Property(x => x.Name).HasMaxLength(100);
            e.HasIndex(x => new { x.FlatId, x.Name }).IsUnique().HasFilter("archived_at IS NULL");
            e.HasOne<Flat>().WithMany().HasForeignKey(x => x.FlatId);
            e.HasIndex(x => x.ProjectId);
        });

        b.Entity<Drawing>(e =>
        {
            e.HasIndex(x => new { x.ProjectId, x.Revision }).IsUnique();
            e.HasOne<Project>().WithMany().HasForeignKey(x => x.ProjectId);
            e.Property(x => x.FileName).HasMaxLength(200);
            e.Property(x => x.Sha256).HasMaxLength(64);
            e.Property(x => x.StatusReason).HasMaxLength(1000);
        });

        b.Entity<DrawingFile>(e =>
        {
            e.HasKey(x => x.DrawingId);
            e.HasOne<Drawing>().WithMany().HasForeignKey(x => x.DrawingId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<DrawingLayer>(e =>
        {
            e.HasKey(x => new { x.DrawingId, x.LayerName });
            e.HasOne<Drawing>().WithMany().HasForeignKey(x => x.DrawingId).OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.Category).HasMaxLength(16);
            e.Property(x => x.System).HasMaxLength(32);
            e.Property(x => x.Lines).HasMaxLength(16);
        });

        b.Entity<DrawingBlock>(e =>
        {
            e.HasKey(x => new { x.DrawingId, x.BlockName });
            e.HasOne<Drawing>().WithMany().HasForeignKey(x => x.DrawingId).OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.ElementType).HasMaxLength(32);
            e.Property(x => x.Systems).HasMaxLength(200);
        });

        b.Entity<ExpectedElement>(e =>
        {
            e.HasIndex(x => new { x.DrawingId, x.FloorId });
            e.HasIndex(x => new { x.DrawingId, x.FlatId });
            e.HasOne<Drawing>().WithMany().HasForeignKey(x => x.DrawingId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<Floor>().WithMany().HasForeignKey(x => x.FloorId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<Flat>().WithMany().HasForeignKey(x => x.FlatId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<Room>().WithMany().HasForeignKey(x => x.RoomId).OnDelete(DeleteBehavior.Restrict);
            e.Property(x => x.System).HasMaxLength(32);
            e.Property(x => x.Type).HasMaxLength(32);
            e.Property(x => x.Name).HasMaxLength(300);
            e.Property(x => x.Unit).HasMaxLength(8);
        });

        b.Entity<Stage>(e =>
        {
            e.Property(x => x.Name).HasMaxLength(100);
            e.HasIndex(x => new { x.ProjectId, x.Name }).IsUnique();
            e.HasOne<Project>().WithMany().HasForeignKey(x => x.ProjectId);
        });

        b.Entity<Visit>(e =>
        {
            e.HasIndex(x => new { x.FlatId, x.VisitDate, x.Number }).IsUnique();
            e.Property(x => x.Number).HasDefaultValue(1);
            e.HasIndex(x => new { x.ProjectId, x.Status });
            e.HasOne(x => x.Flat).WithMany().HasForeignKey(x => x.FlatId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<Drawing>().WithMany().HasForeignKey(x => x.DrawingId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<ScheduleRevision>().WithMany().HasForeignKey(x => x.ScheduleRevisionId).OnDelete(DeleteBehavior.Restrict);
            e.Property(x => x.ProgressPercent).HasPrecision(5, 1);
            e.Property(x => x.SecondReviewState).HasDefaultValue(SecondReviewState.NotNeeded);
            e.Property(x => x.SnapshotJson).HasColumnType("text");
        });

        b.Entity<Photo>(e =>
        {
            e.HasIndex(x => new { x.VisitId, x.Sha256 }).IsUnique();
            e.HasIndex(x => x.ProjectId);
            e.HasOne<Visit>().WithMany().HasForeignKey(x => x.VisitId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<Room>().WithMany().HasForeignKey(x => x.RoomId).OnDelete(DeleteBehavior.Restrict);
            e.Property(x => x.Sha256).HasMaxLength(64);
            e.Property(x => x.GoProFileName).HasMaxLength(200);
            e.Property(x => x.CameraModel).HasMaxLength(100);
            e.Property(x => x.CameraSerial).HasMaxLength(100);
        });

        b.Entity<PhotoContent>(e =>
        {
            e.HasKey(x => new { x.PhotoId, x.Kind });
            e.HasOne<Photo>().WithMany().HasForeignKey(x => x.PhotoId).OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.Sha256).HasMaxLength(64);
        });

        b.Entity<Finding>(e =>
        {
            e.HasIndex(x => x.VisitId);
            e.HasIndex(x => x.PhotoId);
            e.HasOne<Visit>().WithMany().HasForeignKey(x => x.VisitId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<Photo>().WithMany().HasForeignKey(x => x.PhotoId).OnDelete(DeleteBehavior.Restrict);
            e.Property(x => x.Title).HasMaxLength(200);
            e.Property(x => x.Description).HasMaxLength(2000);
            e.Property(x => x.DecisionComment).HasMaxLength(500);
            e.Property(x => x.RuleCode).HasMaxLength(16);
            e.Property(x => x.Question).HasMaxLength(500);
            e.Property(x => x.DroppedReason).HasMaxLength(500);
            e.HasIndex(x => x.DefectId);
            e.HasQueryFilter(x => x.DroppedReason == null);
            e.Property(x => x.Kind).HasDefaultValue(FindingKind.Ai);
            e.Property(x => x.Group).HasDefaultValue(FindingGroup.Issue);
            e.Property(x => x.UncertainReason).HasMaxLength(500);
            e.Property(x => x.UnknownLabel).HasMaxLength(200);
            e.HasOne<WorkPackage>().WithMany().HasForeignKey(x => x.WorkPackageId).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<ScheduleRevision>(e =>
        {
            e.HasIndex(x => new { x.ProjectId, x.Number }).IsUnique();
            e.HasOne<Project>().WithMany().HasForeignKey(x => x.ProjectId).OnDelete(DeleteBehavior.Restrict);
        });
        b.Entity<WorkPackage>(e =>
        {
            e.HasIndex(x => new { x.RevisionId, x.Key }).IsUnique();
            e.HasOne<ScheduleRevision>().WithMany().HasForeignKey(x => x.RevisionId).OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.Name).HasMaxLength(100);
            e.Property(x => x.Trade).HasMaxLength(32);
        });
        b.Entity<WorkPackageScope>(e =>
        {
            e.HasIndex(x => x.PackageId);
            e.HasOne<WorkPackage>().WithMany().HasForeignKey(x => x.PackageId).OnDelete(DeleteBehavior.Cascade);
        });
        b.Entity<WorkPackageDeliverable>(e =>
        {
            e.HasIndex(x => x.PackageId);
            e.HasOne<WorkPackage>().WithMany().HasForeignKey(x => x.PackageId).OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.ElementType).HasMaxLength(32);
            e.Property(x => x.LayerName).HasMaxLength(255);
        });
        b.Entity<WorkPackageDependency>(e =>
        {
            e.HasKey(x => new { x.PackageId, x.DependsOnPackageId });
            e.HasOne<WorkPackage>().WithMany().HasForeignKey(x => x.PackageId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<WorkPackage>().WithMany().HasForeignKey(x => x.DependsOnPackageId).OnDelete(DeleteBehavior.Restrict);
        });
        b.Entity<PackageCheck>(e =>
        {
            e.HasIndex(x => x.VisitId);
            e.HasIndex(x => new { x.ProjectId, x.Result });
            e.HasOne<Visit>().WithMany().HasForeignKey(x => x.VisitId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<WorkPackage>().WithMany().HasForeignKey(x => x.PackageId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<Room>().WithMany().HasForeignKey(x => x.RoomId).OnDelete(DeleteBehavior.Restrict);
            e.Property(x => x.Note).HasMaxLength(500);
            e.Property(x => x.MarkersJson).HasColumnType("text");
        });

        b.Entity<Defect>(e =>
        {
            e.HasIndex(x => new { x.FlatId, x.Status });
            e.HasIndex(x => x.ProjectId);
            e.HasOne<Flat>().WithMany().HasForeignKey(x => x.FlatId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<Visit>().WithMany().HasForeignKey(x => x.OpenedVisitId).OnDelete(DeleteBehavior.Restrict);
            e.Property(x => x.ClosedComment).HasMaxLength(500);
        });

        b.Entity<SeenElement>(e =>
        {
            e.HasIndex(x => x.VisitId);
            e.HasIndex(x => x.PhotoId);
            e.HasOne<Visit>().WithMany().HasForeignKey(x => x.VisitId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<Photo>().WithMany().HasForeignKey(x => x.PhotoId).OnDelete(DeleteBehavior.Restrict);
            e.Property(x => x.Type).HasMaxLength(32);
            e.Property(x => x.System).HasMaxLength(32);
            e.Property(x => x.What).HasMaxLength(200);
        });

        b.Entity<ElementCheck>(e =>
        {
            e.HasIndex(x => x.VisitId);
            e.HasOne<Visit>().WithMany().HasForeignKey(x => x.VisitId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<Room>().WithMany().HasForeignKey(x => x.RoomId).OnDelete(DeleteBehavior.Restrict);
            e.Property(x => x.System).HasMaxLength(32);
            e.Property(x => x.Type).HasMaxLength(32);
            e.Property(x => x.Unit).HasMaxLength(8);
            e.Property(x => x.Comment).HasMaxLength(500);
        });

        b.Entity<StageEstimate>(e =>
        {
            e.HasIndex(x => new { x.VisitId, x.StageId }).IsUnique();
            e.HasOne<Visit>().WithMany().HasForeignKey(x => x.VisitId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<Stage>().WithMany().HasForeignKey(x => x.StageId).OnDelete(DeleteBehavior.Restrict);
            e.Property(x => x.Reason).HasMaxLength(500);
        });

        b.Entity<ComparisonItem>(e =>
        {
            e.HasIndex(x => x.VisitId);
            e.HasOne<Visit>().WithMany().HasForeignKey(x => x.VisitId).OnDelete(DeleteBehavior.Restrict);
            e.Property(x => x.Note).HasMaxLength(500);
        });

        b.Entity<AiJob>(e =>
        {
            e.HasIndex(x => new { x.Status, x.CreatedAt });
            e.Property(x => x.CostUsd).HasPrecision(10, 5);
            e.HasIndex(x => x.PhotoId);
            e.HasIndex(x => x.VisitId);
        });

        b.Entity<AuditEvent>(e =>
        {
            e.HasIndex(x => new { x.ProjectId, x.Id });
            e.Property(x => x.Action).HasMaxLength(64);
            e.Property(x => x.Entity).HasMaxLength(64);
            e.Property(x => x.Role).HasMaxLength(32);
            e.Property(x => x.UserName).HasMaxLength(100);
        });
    }
}
