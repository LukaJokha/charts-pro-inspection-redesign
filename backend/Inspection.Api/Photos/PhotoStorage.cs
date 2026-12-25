using Inspection.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace Inspection.Api.Photos;

public sealed record StoredPhoto(byte[] Bytes, string ContentType, string Sha256);

/// <summary>
/// Where photo and drawing bytes live. The prototype keeps them in PostgreSQL (<see cref="DatabasePhotoStorage"/>);
/// a disk or cloud implementation can replace it without changing callers.
/// </summary>
public interface IPhotoStorage
{
    /// <summary>Stores bytes as part of the current unit of work (committed with the photo row).</summary>
    Task SaveAsync(Guid photoId, PhotoContentKind kind, byte[] bytes, string contentType, string sha256, CancellationToken ct);

    Task<StoredPhoto?> ReadAsync(Guid photoId, PhotoContentKind kind, CancellationToken ct);

    /// <summary>The original DWG/DXF file, unchanged. Same rules as photos.</summary>
    Task SaveDrawingAsync(Guid drawingId, byte[] bytes, CancellationToken ct);

    Task<byte[]?> ReadDrawingAsync(Guid drawingId, CancellationToken ct);
}

public sealed class DatabasePhotoStorage(AppDbContext db) : IPhotoStorage
{
    public Task SaveAsync(Guid photoId, PhotoContentKind kind, byte[] bytes, string contentType, string sha256, CancellationToken ct)
    {
        db.PhotoContents.Add(new PhotoContent
        {
            PhotoId = photoId,
            Kind = kind,
            Bytes = bytes,
            ContentType = contentType,
            Sha256 = sha256,
            SizeBytes = bytes.LongLength,
        });
        return Task.CompletedTask;
    }

    public async Task<StoredPhoto?> ReadAsync(Guid photoId, PhotoContentKind kind, CancellationToken ct)
    {
        var row = await db.PhotoContents.AsNoTracking()
            .Where(c => c.PhotoId == photoId && c.Kind == kind)
            .Select(c => new { c.Bytes, c.ContentType, c.Sha256 })
            .SingleOrDefaultAsync(ct);
        return row is null ? null : new StoredPhoto(row.Bytes, row.ContentType, row.Sha256);
    }

    public Task SaveDrawingAsync(Guid drawingId, byte[] bytes, CancellationToken ct)
    {
        db.DrawingFiles.Add(new DrawingFile { DrawingId = drawingId, Bytes = bytes });
        return Task.CompletedTask;
    }

    public Task<byte[]?> ReadDrawingAsync(Guid drawingId, CancellationToken ct) =>
        db.DrawingFiles.AsNoTracking().Where(f => f.DrawingId == drawingId).Select(f => (byte[]?)f.Bytes).SingleOrDefaultAsync(ct);
}
