using System.Text.Json;
using Anthropic;
using Anthropic.Exceptions;
using Anthropic.Models.Beta;
using Anthropic.Models.Beta.Messages;
using Microsoft.Extensions.Options;

namespace Inspection.Api.Ai;

/// <summary>
/// Claude through the official Anthropic SDK: images as base64 JPEG, structured JSON output on every call,
/// server-side refusal fallback on. Credentials: `ant auth login` profile or ANTHROPIC_API_KEY.
/// The output is still validated by <see cref="AnalysisValidator"/> before anything is stored.
/// </summary>
public sealed class ClaudeVisionAnalyzer(AnthropicClient client, IOptions<AiOptions> options, ILogger<ClaudeVisionAnalyzer> log)
    : IVisionAnalyzer
{
    public string Provider => "anthropic";
    public bool IsDemo => false;

    private readonly Lazy<RuleCards> _cards = new(() => RuleCards.Load(options.Value.RuleCardsPath, log));
    public bool HasSecondReview => options.Value.SecondReview;
    public IReadOnlySet<string> RuleCodes => _cards.Value.Codes;

    public Task<AiOutput> AnalyzePhotoAsync(PhotoAnalysisInput input, CancellationToken ct)
    {
        List<BetaContentBlockParam> content =
        [
            Image(input.Jpeg),
            new BetaTextBlockParam
            {
                Text = $"The image is {input.Width} by {input.Height} pixels. Stages of this project, in order: " +
                       string.Join(", ", input.StageNames.Select(s => $"\"{s}\"")) + "." +
                       (input.Trades is { Count: > 0 } trades
                           ? " Trades to rate one by one: " + string.Join("; ", trades.Select(t => $"\"{t}\" ({Inspection.Api.Reports.Trades.Looks.GetValueOrDefault(t, t)})")) + "."
                           : "") + " Review it.",
            },
        ];
        return CallAsync(_cards.Value.Version(Prompts.PhotoAnalysisVersion), Prompts.PhotoAnalysis + _cards.Value.For(input.ProjectId),
            Prompts.PhotoSchema(input.StageNames, RuleCodes, input.Trades), content, ct);
    }

    public Task<AiOutput> ReviewVisitAsync(SecondReviewInput input, CancellationToken ct)
    {
        var content = new List<BetaContentBlockParam>();
        foreach (var i in input.Items)
        {
            content.Add(new BetaTextBlockParam
            {
                Text = $"Item {i.Ref} (photo {i.PhotoRef}{(i.RuleCode is null ? "" : $", rule {i.RuleCode}")}): {i.Title}. {i.Description}{(i.Question is null ? "" : $" To check: {i.Question}")}",
            });
            content.Add(Image(i.CloseUp));
        }
        foreach (var p in input.Devices.Count > 0 ? input.Photos : [])
        {
            content.Add(new BetaTextBlockParam { Text = $"Whole photo {p.Ref}:" });
            content.Add(Image(p.PreviewJpeg));
        }
        var ask = input.Items.Count > 0 ? $"These are all {input.Items.Count} items. Decide on each and merge." : "";
        if (input.Devices.Count > 0)
            ask += "\nDevices seen:\n" + string.Join("\n", input.Devices.Select(d =>
                FormattableString.Invariant($"- {d.Ref} on photo {d.PhotoRef}: {d.Count} × {d.Type}, {d.What} (centre {d.Ellipse.Cx:0.00}, {d.Ellipse.Cy:0.00} of the photo)"))) + "\nWhich entries show the same physical device?";
        content.Add(new BetaTextBlockParam { Text = ask.Trim() });
        return CallAsync(_cards.Value.Version(Prompts.SecondReviewVersion), Prompts.SecondReview + _cards.Value.For(input.ProjectId),
            Prompts.SecondReviewSchema(input.Items.Select(i => i.Ref).ToList(), input.Devices.Select(d => d.Ref).ToList()), content, ct, options.Value.SecondReviewEffort);
    }

    public bool HasPlacement => options.Value.Placement;

    public Task<AiOutput> PlacePlannedAsync(PlacementInput input, CancellationToken ct)
    {
        List<BetaContentBlockParam> content =
        [
            new BetaTextBlockParam { Text = $"Picture 1, the photo ({input.Width} by {input.Height} pixels):" },
            Image(input.Jpeg),
            new BetaTextBlockParam { Text = "Picture 2, the plan of the flat:" },
            new BetaImageBlockParam { Source = new BetaBase64ImageSource { Data = Convert.ToBase64String(input.PlanPng), MediaType = MediaType.ImagePng } },
            new BetaTextBlockParam
            {
                Text = (input.RoomName is null ? "The employee did not say which room the photo shows." : $"The employee says the photo was taken in: {input.RoomName} (yellow on the plan).") +
                       "\nPlanned, not found (red on the plan):\n" +
                       string.Join("\n", input.Targets.Select(t => $"- {t.Ref} = number {t.Ref[1..]} on the plan: {t.Label}{(t.Run ? " (a run: thick line)" : "")}")) +
                       "\nMark where each should be on the photo.",
            },
        ];
        return CallAsync(Prompts.PlacementVersion, Prompts.Placement, Prompts.PlacementSchema(input.Targets.Select(t => t.Ref).ToList()), content, ct, options.Value.PlacementEffort);
    }

    public Task<AiOutput> CompareAsync(ComparisonInput input, CancellationToken ct)
    {
        var content = new List<BetaContentBlockParam>();
        foreach (var p in input.PreviousPhotos)
        {
            content.Add(new BetaTextBlockParam { Text = $"Photo {p.Ref} (previous submitted visit):" });
            content.Add(Image(p.PreviewJpeg));
        }
        foreach (var p in input.CurrentPhotos)
        {
            content.Add(new BetaTextBlockParam { Text = $"Photo {p.Ref} (this visit):" });
            content.Add(Image(p.PreviewJpeg));
        }
        content.Add(new BetaTextBlockParam
        {
            Text = "Previous findings (approved by the inspector):\n" + Describe(input.Previous) +
                   "\n\nFindings drafted for this visit:\n" + Describe(input.Current) +
                   "\n\nAccount for every previous finding exactly once, and answer in the required JSON format.",
        });
        return CallAsync(Prompts.ComparisonVersion, Prompts.Comparison, Prompts.ComparisonSchema(), content, ct);
    }

    private async Task<AiOutput> CallAsync(string promptVersion, string system, IReadOnlyDictionary<string, JsonElement> schema,
        List<BetaContentBlockParam> content, CancellationToken ct, string? effort = null)
    {
        var o = options.Value;
        var parameters = new MessageCreateParams
        {
            Model = o.Model,
            MaxTokens = o.MaxTokens,
            System = new List<BetaTextBlockParam> { new() { Text = system, CacheControl = new BetaCacheControlEphemeral() } },
            OutputConfig = new BetaOutputConfig
            {
                Effort = ParseEffort(effort ?? o.Effort),
                Format = new BetaJsonOutputFormat { Schema = schema.ToDictionary() },
            },
            Messages = [new BetaUserMessageParam { Content = content }],
            Betas = [AnthropicBeta.ServerSideFallback2026_07_01],
            Fallbacks = new Default(),
        };

        try
        {
            BetaMessage response = await client.Beta.Messages.Create(parameters, cancellationToken: ct);
            var u = response.Usage;
            var cost = (u.InputTokens * o.PriceInput + (u.CacheCreationInputTokens ?? 0) * o.PriceCacheWrite + (u.CacheReadInputTokens ?? 0) * o.PriceCacheRead + u.OutputTokens * o.PriceOutput) / 1_000_000m;
            if (response.StopReason == "refusal")
                return new(Provider, o.Model, promptVersion, null, $"The model declined ({response.StopDetails?.Category}).", cost);
            if (response.StopReason == "max_tokens")
                return new(Provider, o.Model, promptVersion, null, "The model output was cut off at max_tokens.", cost);
            var json = string.Concat(response.Content
                .Select(b => b.TryPickText(out BetaTextBlock? t) ? t!.Text : null)
                .Where(t => t is not null));
            return new(Provider, o.Model, promptVersion, json, null, cost);
        }
        catch (Exception ex) when (ex is AnthropicApiException or HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            log.LogWarning(ex, "Claude call failed ({Prompt})", promptVersion);
            return new(Provider, o.Model, promptVersion, null, ex.Message);
        }
    }

    private static BetaImageBlockParam Image(byte[] jpeg) => new()
    {
        Source = new BetaBase64ImageSource { Data = Convert.ToBase64String(jpeg), MediaType = MediaType.ImageJpeg },
    };

    private static string Describe(IReadOnlyList<ComparedFinding> findings) => findings.Count == 0
        ? "(none)"
        : string.Join("\n", findings.Select(f =>
            $"- {f.Ref} on photo {f.PhotoRef}: \"{f.Title}\" — {f.Description} (circle centre {f.Ellipse.Cx:0.00},{f.Ellipse.Cy:0.00})"));

    private static Effort ParseEffort(string effort) => effort.ToLowerInvariant() switch
    {
        "low" => Effort.Low,
        "high" => Effort.High,
        "xhigh" => Effort.Xhigh,
        "max" => Effort.Max,
        _ => Effort.Medium,
    };
}
