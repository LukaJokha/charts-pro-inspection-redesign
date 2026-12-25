using System.Diagnostics;
using Inspection.Drawings;
using Microsoft.Extensions.Options;

namespace Inspection.Api.DrawingImport;

public sealed class DrawingOptions
{
    public const string Section = "Drawings";
    public int MaxMegabytes { get; set; } = 100;
    /// <summary>
    /// Normally the file is read in a separate process: a big drawing needs more than 1 GB for a few seconds, and neither
    /// that memory nor a crash should stay with the API. Tests read in process.
    /// </summary>
    public bool ReadInProcess { get; set; }
    public TimeSpan ReadTimeout { get; set; } = TimeSpan.FromMinutes(8);
    /// <summary>Most memory the reading process may take. 430,000 objects need about 1.2 GB.</summary>
    public int ReaderMegabytes { get; set; } = 3000;
    public bool RunWorker { get; set; } = true;
}

/// <param name="Mapping">The supervisor's answers. Null = the first read: use suggestions and what is remembered.</param>
public sealed record ReadRequest(string Kind, DrawingMapping? Mapping, IReadOnlyList<LayerMapping> RememberedLayers, IReadOnlyList<BlockMapping> RememberedBlocks,
    IReadOnlyList<FloorRegion> RememberedFloors);

/// <summary>What is on a layer, for the review page.</summary>
public sealed record LayerInfo(bool Visible, int Lines, double LengthM, int Blocks, int Texts, int Fills, IReadOnlyList<string> BlockNames, IReadOnlyList<string> SampleTexts);

public sealed record ReadLayer(LayerMapping Mapping, LayerInfo Info);
public sealed record ReadBlock(string Block, string? Type, bool Ignored, int Count, IReadOnlyList<string> Systems);
public sealed record ReadResult(double UnitToMetres, IReadOnlyList<FloorRegion> Floors, IReadOnlyList<ReadLayer> Layers, IReadOnlyList<ReadBlock> Blocks, Draft Draft);

public sealed class DrawingReadException(string message) : Exception(message);

public static class DrawingReading
{
    public const string Command = "read-drawing";

    public static ReadResult Read(string path, ReadRequest request)
    {
        DrawingContentOrError(path, out var content);
        if (content.Shapes.Count == 0)
            throw new DrawingReadException("Nothing could be read from model space. " + string.Join(" ", content.Warnings));

        var summary = DrawingSummary.Of(content);
        var layers = request.Mapping?.Layers ?? summary.Layers.Select(l =>
            request.RememberedLayers.FirstOrDefault(r => r.Layer == l.Layer) ?? l.Suggested).ToList();
        var known = (request.Mapping?.Blocks ?? request.RememberedBlocks).GroupBy(b => b.Block).ToDictionary(g => g.Key, g => g.First());
        var unit = request.Mapping?.UnitToMetres ?? summary.UnitToMetres ?? 0.001;
        var floors = request.Mapping?.Floors ?? summary.Floors.Select(f => Remember(f, summary.Floors.Count, request.RememberedFloors)).ToList();

        var draft = DraftBuilder.Build(content, new(unit, floors, layers, [.. known.Values]));
        var warnings = draft.Warnings.Concat(content.Warnings).ToList();
        if (summary.UnitToMetres is null) warnings.Insert(0, "The drawing does not say its unit; millimetres were assumed. Check the size of the floors.");
        return new(unit, floors,
            summary.Layers.Select(l => new ReadLayer(layers.FirstOrDefault(x => x.Layer == l.Layer) ?? l.Suggested,
                new(l.Visible, l.Lines, l.LengthM, l.Blocks, l.Texts, l.Fills, l.BlockNames, l.SampleTexts))).ToList(),
            draft.Blocks.Select(b => known.TryGetValue(b.Block, out var k)
                ? new ReadBlock(b.Block, k.Type, k.Ignore, b.Count, b.Systems)
                : new ReadBlock(b.Block, b.SuggestedType, b.SuggestIgnore, b.Count, b.Systems)).ToList(),
            draft with { Warnings = warnings });
    }

    /// <summary>The same floor as in the previous revision keeps the name and height the supervisor gave it.</summary>
    private static FloorRegion Remember(FloorRegion floor, int count, IReadOnlyList<FloorRegion> known)
    {
        var same = known.FirstOrDefault(k => k.Elevation is { } a && floor.Elevation is { } b && Math.Abs(a - b) < 0.05)
            ?? known.FirstOrDefault(k => k.Name.Equals(floor.Name, StringComparison.OrdinalIgnoreCase))
            ?? (known.Count == count ? known.FirstOrDefault(k => k.Key == floor.Key) : null);
        return same is null ? floor : floor with { Name = same.Name, Elevation = floor.Elevation ?? same.Elevation, Height = floor.Height ?? same.Height, Skip = same.Skip };
    }

    private static void DrawingContentOrError(string path, out DrawingContent content)
    {
        try { content = DrawingReader.Read(path); }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            throw new DrawingReadException($"The file is damaged or uses something the reader does not know ({ex.Message}). Open it in AutoCAD, run AUDIT, save it as \"AutoCAD 2018 Drawing\" and upload it again.");
        }
    }

    /// <summary>Entry point of the separate process: input file, request file, output file.</summary>
    public static int RunCommand(string input, string request, string output)
    {
        // If the server does run out of memory, Linux stops this process first, not the API or the database.
        if (OperatingSystem.IsLinux())
            try { File.WriteAllText("/proc/self/oom_score_adj", "1000"); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        try
        {
            var result = Read(input, Json.Deserialize<ReadRequest>(File.ReadAllText(request))!);
            using var stream = File.Create(output);
            System.Text.Json.JsonSerializer.Serialize(stream, result, Json.Options);
            return 0;
        }
        catch (DrawingReadException ex)
        {
            Console.Error.WriteLine(ex.Message);
            return 2;
        }
    }
}

/// <summary>Reads a drawing in a separate process (or in this one, for tests).</summary>
public sealed class DrawingReaderHost(IOptions<DrawingOptions> options, ILogger<DrawingReaderHost> log)
{
    public async Task<ReadResult> ReadAsync(byte[] bytes, ReadRequest request, CancellationToken ct)
    {
        var dir = Directory.CreateTempSubdirectory("drawing-");
        try
        {
            string input = Path.Combine(dir.FullName, "input." + request.Kind), ask = Path.Combine(dir.FullName, "request.json"), output = Path.Combine(dir.FullName, "result.json");
            await File.WriteAllBytesAsync(input, bytes, ct);
            if (options.Value.ReadInProcess) return await Task.Run(() => DrawingReading.Read(input, request), ct);

            await File.WriteAllTextAsync(ask, Json.Serialize(request), ct);
            await RunAsync([DrawingReading.Command, input, ask, output], ct);
            await using var stream = File.OpenRead(output);
            return (await System.Text.Json.JsonSerializer.DeserializeAsync<ReadResult>(stream, Json.Options, ct))!;
        }
        finally
        {
            try { dir.Delete(true); } catch (IOException ex) { log.LogWarning(ex, "Temporary drawing files were not deleted."); }
        }
    }

    private async Task RunAsync(string[] args, CancellationToken ct)
    {
        var host = Environment.ProcessPath!;
        var start = new ProcessStartInfo(host) { RedirectStandardError = true, RedirectStandardOutput = true };
        if (Path.GetFileNameWithoutExtension(host).Equals("dotnet", StringComparison.OrdinalIgnoreCase)) start.ArgumentList.Add(typeof(Program).Assembly.Location);
        foreach (var a in args) start.ArgumentList.Add(a);
        // The reader handles files from outside: it gets no secrets, and as little memory as possible.
        foreach (var key in start.Environment.Keys.Where(k => k.Contains("KEY", StringComparison.OrdinalIgnoreCase) || k.Contains("PASSWORD", StringComparison.OrdinalIgnoreCase)
            || k.StartsWith("ConnectionStrings", StringComparison.OrdinalIgnoreCase) || k.StartsWith("ANTHROPIC", StringComparison.OrdinalIgnoreCase)).ToList())
            start.Environment.Remove(key);
        start.Environment["DOTNET_gcServer"] = "0";
        start.Environment["DOTNET_gcConcurrent"] = "0";
        start.Environment["DOTNET_GCConserveMemory"] = "9";
        // In a container .NET stops at 75% of the memory limit; the reader may use swap for its few seconds instead.
        start.Environment["DOTNET_GCHeapHardLimit"] = $"0x{options.Value.ReaderMegabytes * 1024L * 1024L:X}";

        using var process = Process.Start(start)!;
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(options.Value.ReadTimeout);
        var errors = process.StandardError.ReadToEndAsync(CancellationToken.None);
        _ = process.StandardOutput.ReadToEndAsync(CancellationToken.None);
        try { await process.WaitForExitAsync(limit.Token); }
        catch (OperationCanceledException)
        {
            process.Kill(true);
            if (ct.IsCancellationRequested) throw;
            throw new DrawingReadException($"Reading took longer than {options.Value.ReadTimeout.TotalMinutes:0} minutes. Remove what is not needed (PURGE) or split the drawing.");
        }
        if (process.ExitCode == 0) return;
        var text = (await errors).Trim();
        if (process.ExitCode == 2) throw new DrawingReadException(text);
        log.LogError("Drawing reader stopped with code {Code}: {Error}", process.ExitCode, text);
        throw new DrawingReadException("The server could not read this drawing; it is probably too large for its memory. Remove what is not needed (PURGE) or split the drawing, and upload it again.");
    }
}
