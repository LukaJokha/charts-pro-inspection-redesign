using System.Globalization;
using MetadataExtractor;
using MetadataExtractor.Formats.Exif;
using SkiaSharp;

namespace Inspection.Api.Photos;

public sealed class InvalidPhotoException(string message, int statusCode) : Exception(message)
{
    public int StatusCode { get; } = statusCode;
}

public sealed record ExifInfo(DateTime? DateTimeOriginal, TimeSpan? Offset, string? Make, string? Model, string? Serial);

public sealed record InspectedPhoto(int Width, int Height, byte[] Preview, int PreviewWidth, int PreviewHeight, ExifInfo Exif);

/// <summary>Checks that an upload is a readable JPEG, reads its EXIF and makes the review preview.</summary>
public static class PhotoInspector
{
    public const int PreviewLongEdge = 1600;

    /// <summary>Plain-language name of a non-JPEG file type, or null when the bytes start like a JPEG.</summary>
    public static string? DescribeNonJpeg(ReadOnlySpan<byte> b)
    {
        if (b.Length >= 3 && b[0] == 0xFF && b[1] == 0xD8 && b[2] == 0xFF) return null;
        if (b.StartsWith("%PDF"u8)) return "a PDF document";
        if (b.Length >= 4 && b[0] == 0x89 && b[1..4].SequenceEqual("PNG"u8)) return "a PNG image";
        if (b.StartsWith("II*\0"u8) || b.StartsWith("MM\0*"u8)) return "a RAW/TIFF file (GoPro RAW .GPR is not supported; set the photo preset to save JPEG)";
        if (b.Length > 12 && b[4..8].SequenceEqual("ftyp"u8)) return "a HEIC/MP4 file";
        if (b.StartsWith("GIF8"u8)) return "a GIF image";
        return "not an image this app accepts";
    }

    public static InspectedPhoto Inspect(byte[] bytes)
    {
        var kind = DescribeNonJpeg(bytes);
        if (kind is not null)
            throw new InvalidPhotoException($"Only JPEG photos are accepted; this file is {kind}.", 415);

        using var data = SKData.CreateCopy(bytes);
        using var codec = SKCodec.Create(data)
            ?? throw new InvalidPhotoException("The file starts like a JPEG but cannot be read as an image.", 415);
        if (codec.EncodedFormat != SKEncodedImageFormat.Jpeg)
            throw new InvalidPhotoException("Only JPEG photos are accepted.", 415);

        var origin = codec.EncodedOrigin;
        using var bitmap = SKBitmap.Decode(codec)
            ?? throw new InvalidPhotoException("The JPEG could not be decoded; it may be truncated.", 415);

        var swap = origin is SKEncodedOrigin.LeftTop or SKEncodedOrigin.RightTop or SKEncodedOrigin.RightBottom or SKEncodedOrigin.LeftBottom;
        int w = bitmap.Width, h = bitmap.Height;
        int ow = swap ? h : w, oh = swap ? w : h;
        var scale = Math.Min(1.0, (double)PreviewLongEdge / Math.Max(ow, oh));
        int pw = Math.Max(1, (int)Math.Round(ow * scale)), ph = Math.Max(1, (int)Math.Round(oh * scale));

        using var surface = SKSurface.Create(new SKImageInfo(pw, ph, SKColorType.Rgba8888, SKAlphaType.Premul));
        var canvas = surface.Canvas;
        canvas.Clear(SKColors.Black);
        canvas.Scale((float)scale);
        canvas.Concat(OrientationMatrix(origin, w, h));
        using (var image = SKImage.FromBitmap(bitmap))
        {
            canvas.DrawImage(image, 0, 0, new SKSamplingOptions(SKCubicResampler.Mitchell));
        }
        canvas.Flush();
        using var snapshot = surface.Snapshot();
        using var encoded = snapshot.Encode(SKEncodedImageFormat.Jpeg, 85);

        return new InspectedPhoto(ow, oh, encoded.ToArray(), pw, ph, ReadExif(bytes));
    }

    /// <summary>The largest size a Claude model looks at without shrinking the picture, so its pixel coordinates are ours.</summary>
    public static (int Width, int Height) ModelSize(int width, int height)
    {
        const double longEdge = 2576, tokens = 4784, patch = 28;
        var scale = Math.Min(1, Math.Min(longEdge / Math.Max(width, height), Math.Sqrt(tokens * patch * patch / ((double)width * height))));
        for (; ; scale *= 0.99)
        {
            int w = Math.Max(1, (int)(width * scale)), h = Math.Max(1, (int)(height * scale));
            if (Math.Ceiling(w / patch) * Math.Ceiling(h / patch) <= tokens) return (w, h);
        }
    }

    /// <summary>Parts of the stored original, upright. Each part is [x, y, width, height] in 0–1 coordinates and comes out at most maxEdge wide or high.</summary>
    public static List<byte[]> Render(byte[] original, IReadOnlyList<(double X, double Y, double W, double H)> parts, Func<int, int, (int, int)> outputSize)
    {
        using var data = SKData.CreateCopy(original);
        using var codec = SKCodec.Create(data) ?? throw new InvalidOperationException("The stored photo cannot be read.");
        using var bitmap = SKBitmap.Decode(codec) ?? throw new InvalidOperationException("The stored photo cannot be decoded.");
        using var image = SKImage.FromBitmap(bitmap);
        var origin = codec.EncodedOrigin;
        var swap = origin is SKEncodedOrigin.LeftTop or SKEncodedOrigin.RightTop or SKEncodedOrigin.RightBottom or SKEncodedOrigin.LeftBottom;
        double ow = swap ? bitmap.Height : bitmap.Width, oh = swap ? bitmap.Width : bitmap.Height;
        return parts.Select(p =>
        {
            int w = Math.Max(1, (int)(p.W * ow)), h = Math.Max(1, (int)(p.H * oh));
            var (tw, th) = outputSize(w, h);
            using var surface = SKSurface.Create(new SKImageInfo(tw, th, SKColorType.Rgba8888, SKAlphaType.Premul));
            surface.Canvas.Scale((float)tw / w, (float)th / h);
            surface.Canvas.Translate((float)(-p.X * ow), (float)(-p.Y * oh));
            surface.Canvas.Concat(OrientationMatrix(origin, bitmap.Width, bitmap.Height));
            surface.Canvas.DrawImage(image, 0, 0, new SKSamplingOptions(SKCubicResampler.Mitchell));
            using var snapshot = surface.Snapshot();
            using var encoded = snapshot.Encode(SKEncodedImageFormat.Jpeg, 88);
            return encoded.ToArray();
        }).ToList();
    }

    /// <summary>Maps source pixels to the upright (oriented) photo.</summary>
    private static SKMatrix OrientationMatrix(SKEncodedOrigin origin, int w, int h) => origin switch
    {
        SKEncodedOrigin.TopRight => new SKMatrix(-1, 0, w, 0, 1, 0, 0, 0, 1),
        SKEncodedOrigin.BottomRight => new SKMatrix(-1, 0, w, 0, -1, h, 0, 0, 1),
        SKEncodedOrigin.BottomLeft => new SKMatrix(1, 0, 0, 0, -1, h, 0, 0, 1),
        SKEncodedOrigin.LeftTop => new SKMatrix(0, 1, 0, 1, 0, 0, 0, 0, 1),
        SKEncodedOrigin.RightTop => new SKMatrix(0, -1, h, 1, 0, 0, 0, 0, 1),
        SKEncodedOrigin.RightBottom => new SKMatrix(0, -1, h, -1, 0, w, 0, 0, 1),
        SKEncodedOrigin.LeftBottom => new SKMatrix(0, 1, 0, -1, 0, w, 0, 0, 1),
        _ => SKMatrix.Identity,
    };

    public static ExifInfo ReadExif(byte[] bytes)
    {
        try
        {
            using var stream = new MemoryStream(bytes, writable: false);
            var dirs = ImageMetadataReader.ReadMetadata(stream);
            var ifd0 = dirs.OfType<ExifIfd0Directory>().FirstOrDefault();
            var sub = dirs.OfType<ExifSubIfdDirectory>().FirstOrDefault();

            DateTime? taken = null;
            var raw = sub?.GetString(ExifDirectoryBase.TagDateTimeOriginal) ?? ifd0?.GetString(ExifDirectoryBase.TagDateTime);
            if (raw is not null && DateTime.TryParseExact(raw.Trim('\0', ' '), "yyyy:MM:dd HH:mm:ss",
                    CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
                taken = DateTime.SpecifyKind(parsed, DateTimeKind.Unspecified);

            TimeSpan? offset = null;
            var off = sub?.GetString(ExifDirectoryBase.TagTimeZoneOriginal)?.Trim('\0', ' ');
            if (!string.IsNullOrEmpty(off) && TimeSpan.TryParseExact(off.TrimStart('+', '-'), @"hh\:mm",
                    CultureInfo.InvariantCulture, out var span))
                offset = off.StartsWith('-') ? -span : span;

            return new ExifInfo(taken, offset,
                Clean(ifd0?.GetString(ExifDirectoryBase.TagMake)),
                Clean(ifd0?.GetString(ExifDirectoryBase.TagModel)),
                Clean(sub?.GetString(ExifDirectoryBase.TagBodySerialNumber)));
        }
        catch (Exception ex) when (ex is ImageProcessingException or IOException)
        {
            return new ExifInfo(null, null, null, null, null);
        }
    }

    private static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim('\0', ' ');
}
