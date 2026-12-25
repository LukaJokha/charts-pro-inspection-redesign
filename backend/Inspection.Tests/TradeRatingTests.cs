using System.Text.Json;
using Inspection.Api;
using Inspection.Api.Ai;
using Inspection.Api.Data;
using Inspection.Api.Endpoints;
using Inspection.Api.Reports;

namespace Inspection.Tests;

/// <summary>
/// A stage shared by several trades ("Walls and plaster" is masonry and plaster) cannot say that the blocks are done while
/// plaster has not started. The model rates those trades one by one as well.
/// </summary>
public class TradeRatingTests
{
    private static readonly string[] Stages = ["Structure", "Walls and plaster"];

    [Fact]
    public void The_trades_that_share_a_default_stage_are_rated_one_by_one()
    {
        Assert.Equal(["masonry", "plaster", "plumbing", "heating", "ventilation"], Trades.Shared(ProjectEndpoints.DefaultStages, Trades.DefaultStageMapping()));
        // A stage of its own needs no second rating; a project with other stage names gets none.
        Assert.Empty(Trades.Shared(["Structure", "Electrical"], Trades.DefaultStageMapping()));
        Assert.Empty(Trades.Shared(["Masonry", "Plaster"], Trades.DefaultStageMapping()));
    }

    [Fact]
    public void The_schema_asks_for_each_trade_by_name_only_when_there_are_trades()
    {
        var with = JsonSerializer.Serialize(Prompts.PhotoSchema(Stages, new HashSet<string>(), ["masonry", "plaster"]));
        using var doc = JsonDocument.Parse(with);
        var trades = doc.RootElement.GetProperty("properties").GetProperty("trades");
        Assert.Equal(["masonry", "plaster"], trades.GetProperty("required").EnumerateArray().Select(e => e.GetString()));
        var without = JsonSerializer.Serialize(Prompts.PhotoSchema(Stages, new HashSet<string>()));
        Assert.DoesNotContain("\"trades\"", without);
    }

    private const string Answer = """
        {"findings":[],"elements":[],
         "stages":[{"stage":"Structure","status":"done","reason":"Frame complete."},
                   {"stage":"Walls and plaster","status":"in_progress","reason":"Block walls built; no plaster yet."}],
         "trades":{"masonry":"done","plaster":"not_started","painting":"done","heating":"half"}}
        """;

    [Fact]
    public void Trade_ratings_are_kept_for_the_trades_asked_about()
    {
        var r = AnalysisValidator.ValidatePhoto(Answer, Stages, trades: ["masonry", "plaster", "heating"]);
        Assert.True(r.Ok, string.Join(" ", r.Errors));
        // "painting" was not asked for and "half" is not a status: both left out, the photo still counts.
        Assert.Equal(new Dictionary<string, StageStatus> { ["masonry"] = StageStatus.Done, ["plaster"] = StageStatus.NotStarted }, r.Value!.Trades);
        Assert.Equal(StageStatus.InProgress, r.Value.Stages.Single(s => s.Stage == "Walls and plaster").Status);
    }

    [Fact]
    public void Without_trades_the_answer_is_read_as_before()
    {
        Assert.Null(AnalysisValidator.ValidatePhoto(Answer, Stages).Value!.Trades);
        const string noTrades = """{"findings":[],"elements":[],"stages":[{"stage":"Structure","status":"done","reason":"Frame complete."}]}""";
        var old = AnalysisValidator.ValidatePhoto(noTrades, Stages, trades: ["masonry"]);
        Assert.True(old.Ok);
        Assert.Null(old.Value!.Trades);
    }

    [Fact]
    public void An_older_stored_result_without_trades_still_reads()
    {
        var stored = Json.Serialize(new PhotoAnalysisResult([], [new ValidStage("Structure", StageStatus.Done, "ok")]));
        Assert.Null(Json.Deserialize<PhotoAnalysisResult>(stored)!.Trades);
        var withTrades = Json.Serialize(new PhotoAnalysisResult([], [], Trades: new Dictionary<string, StageStatus> { ["plaster"] = StageStatus.NotStarted }));
        Assert.Equal(StageStatus.NotStarted, Json.Deserialize<PhotoAnalysisResult>(withTrades)!.Trades!["plaster"]);
    }
}
