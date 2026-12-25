using Inspection.Api.Data;
using Inspection.Api.Photos;
using Inspection.Drawings;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Inspection.Api.DrawingImport;

/// <summary>Wakes the drawing worker when a file is uploaded.</summary>
public sealed class DrawingSignal
{
    private readonly SemaphoreSlim _signal = new(0);
    public void Notify() { if (_signal.CurrentCount == 0) _signal.Release(); }
    public Task WaitAsync(TimeSpan timeout, CancellationToken ct) => _signal.WaitAsync(timeout, ct);
}

/// <summary>Reads uploaded drawings one at a time. Claimed like AI jobs; a run cut off by a restart starts again.</summary>
public sealed class DrawingWorker(IServiceScopeFactory scopes, DrawingSignal signal, ILogger<DrawingWorker> log) : BackgroundService
{
    private const int MaxAttempts = 2;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            var worked = false;
            try { worked = await RunOneAsync(stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
            catch (Exception ex) { log.LogError(ex, "Drawing worker failed; continuing."); }
            if (worked) continue;
            try { await signal.WaitAsync(TimeSpan.FromSeconds(10), stoppingToken); }
            catch (OperationCanceledException) { return; }
        }
    }

    private async Task<bool> RunOneAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var time = scope.ServiceProvider.GetRequiredService<TimeProvider>();
        var timeout = scope.ServiceProvider.GetRequiredService<IOptions<DrawingOptions>>().Value.ReadTimeout;
        var now = time.GetUtcNow();
        var lease = now + timeout + TimeSpan.FromMinutes(2);
        var claimed = await db.Database.SqlQuery<Guid>($"""
            UPDATE drawings SET status = 'Reading', locked_until = {lease}, attempts = attempts + 1
            WHERE id = (
                SELECT id FROM drawings
                WHERE status = 'Waiting' OR (status = 'Reading' AND locked_until < {now})
                ORDER BY uploaded_at LIMIT 1
                FOR UPDATE SKIP LOCKED)
            RETURNING id AS "Value"
            """).ToListAsync(ct);
        if (claimed.Count == 0) return false;

        var drawing = await db.Drawings.SingleAsync(d => d.Id == claimed[0], ct);
        var audit = scope.ServiceProvider.GetRequiredService<AuditLog>();
        try
        {
            if (drawing.Attempts > MaxAttempts) throw new DrawingReadException("The server stopped twice while reading this drawing. It is probably too large.");
            await ReadAsync(scope.ServiceProvider, db, drawing, ct);
            audit.Record(drawing.ProjectId, Actor.System, "drawing.read", "drawing", drawing.Id, after: new { drawing.Revision, drawing.FileName });
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            if (ex is not DrawingReadException) log.LogError(ex, "Drawing {Id} failed", drawing.Id);
            db.ChangeTracker.Clear();
            drawing = await db.Drawings.SingleAsync(d => d.Id == claimed[0], ct);
            drawing.Status = DrawingStatus.Failed;
            var reason = ex is DrawingReadException ? ex.Message : "Internal error while reading: " + ex.Message;
            drawing.StatusReason = reason.Length > 1000 ? reason[..1000] : reason;
            drawing.LockedUntil = null;
            audit.Record(drawing.ProjectId, Actor.System, "drawing.failed", "drawing", drawing.Id, after: new { drawing.Revision, drawing.FileName }, reason: drawing.StatusReason[..Math.Min(500, drawing.StatusReason.Length)]);
        }
        await db.SaveChangesAsync(ct);
        return true;
    }

    private static async Task ReadAsync(IServiceProvider services, AppDbContext db, Drawing drawing, CancellationToken ct)
    {
        var bytes = await services.GetRequiredService<IPhotoStorage>().ReadDrawingAsync(drawing.Id, ct) ?? throw new DrawingReadException("The file is missing.");
        var kind = DrawingFileCheck.Check(bytes).Kind ?? "dwg";

        var layers = await db.DrawingLayers.Where(l => l.DrawingId == drawing.Id).ToListAsync(ct);
        var blocks = await db.DrawingBlocks.Where(b => b.DrawingId == drawing.Id).ToListAsync(ct);
        DrawingMapping? mapping = drawing.FloorsJson is null ? null : new(drawing.UnitToMetres ?? 0.001,
            Json.Deserialize<List<FloorRegion>>(drawing.FloorsJson)!, layers.Select(Mapping).ToList(), blocks.Select(Mapping).ToList());

        // What the supervisor decided for the previous revision is the starting point for this one.
        var previous = mapping is not null ? null : await db.Drawings.AsNoTracking()
            .Where(d => d.ProjectId == drawing.ProjectId && d.Revision < drawing.Revision && d.FloorsJson != null)
            .OrderByDescending(d => d.PublishedAt != null).ThenByDescending(d => d.Revision).Select(d => new { d.Id, d.FloorsJson }).FirstOrDefaultAsync(ct);
        var oldLayers = previous is null ? [] : await db.DrawingLayers.AsNoTracking().Where(l => l.DrawingId == previous.Id).ToListAsync(ct);
        var oldBlocks = previous is null ? [] : await db.DrawingBlocks.AsNoTracking().Where(b => b.DrawingId == previous.Id && (b.ElementType != null || b.Ignored)).ToListAsync(ct);

        var result = await services.GetRequiredService<DrawingReaderHost>().ReadAsync(bytes,
            new(kind, mapping, oldLayers.Select(Mapping).ToList(), oldBlocks.Select(Mapping).ToList(),
                previous is null ? [] : Json.Deserialize<List<FloorRegion>>(previous.FloorsJson!)!), ct);

        db.DrawingLayers.RemoveRange(layers);
        db.DrawingBlocks.RemoveRange(blocks);
        await db.SaveChangesAsync(ct);
        db.DrawingLayers.AddRange(result.Layers.Select(l => new DrawingLayer
        {
            DrawingId = drawing.Id, LayerName = l.Mapping.Layer, Category = l.Mapping.Category, System = l.Mapping.System, Lines = l.Mapping.Lines, InfoJson = Json.Serialize(l.Info),
        }));
        db.DrawingBlocks.AddRange(result.Blocks.Select(b => new DrawingBlock
        {
            DrawingId = drawing.Id, BlockName = b.Block, ElementType = b.Type, Ignored = b.Ignored, Count = b.Count, Systems = string.Join(',', b.Systems),
        }));
        drawing.UnitToMetres = result.UnitToMetres;
        drawing.FloorsJson = Json.Serialize(result.Floors);
        drawing.DraftJson = Json.Serialize(result.Draft with { Floors = result.Draft.Floors.Select(DraftReview.NumberRepeatedRooms).ToList() });
        drawing.DraftVersion++;
        drawing.Status = DrawingStatus.ReadyForReview;
        drawing.StatusReason = null;
        drawing.LockedUntil = null;
        drawing.Attempts = 0;
    }

    private static LayerMapping Mapping(DrawingLayer l) => new(l.LayerName, l.Category, l.System, l.Lines);
    private static BlockMapping Mapping(DrawingBlock b) => new(b.BlockName, b.ElementType, b.Ignored);
}
