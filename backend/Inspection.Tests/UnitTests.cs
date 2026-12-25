using Inspection.Api.Ai;
using Inspection.Api.Data;
using Inspection.Api.Reports;

namespace Inspection.Tests;

public sealed class ProgressServiceTests
{
    [Theory]
    [InlineData(2, 2, 8, 37.5)]
    [InlineData(5, 0, 8, 62.5)]
    [InlineData(0, 1, 3, 16.7)]   // 16.666… → 16.7
    [InlineData(1, 0, 16, 6.3)]   // 6.25 → 6.3 (half away from zero)
    [InlineData(0, 1, 16, 3.1)]   // 3.125 → 3.1
    [InlineData(0, 0, 0, 0)]
    public void Percent_rounds_half_away_from_zero(int done, int inProgress, int count, double expected) =>
        Assert.Equal((decimal)expected, ProgressService.Percent(done, inProgress, count));

    [Fact]
    public void Not_visible_stages_carry_from_previous_or_count_as_not_seen_yet()
    {
        var a = new StageInput(Guid.NewGuid(), "A", 1);
        var b = new StageInput(Guid.NewGuid(), "B", 2);
        var ai = new Dictionary<Guid, AiStage> { [a.StageId] = new(StageStatus.NotVisible, "x", null), [b.StageId] = new(StageStatus.Done, "y", null) };

        var first = ProgressService.Calculate([a, b], ai, null);
        Assert.Equal((StageStatus.NotStarted, "Not seen yet"), (first.Stages[0].Status, first.Stages[0].Label));
        Assert.Equal(50.0m, first.Percent);

        var carried = ProgressService.Calculate([a, b], ai, new CarrySource(new DateOnly(2026, 12, 15), new Dictionary<Guid, StageStatus> { [a.StageId] = StageStatus.InProgress }));
        Assert.Equal((StageStatus.InProgress, "Carried from 2026-12-15"), (carried.Stages[0].Status, carried.Stages[0].Label));
        Assert.Equal(75.0m, carried.Percent);
    }
}

public sealed class AnalysisValidatorTests
{
    private static readonly string[] Stages = ["Structure", "Windows"];

    [Fact]
    public void Valid_output_is_normalised_and_missing_stages_are_not_visible()
    {
        var r = AnalysisValidator.ValidatePhoto("""
            {"findings":[{"title":"Crack","description":"A crack.","ellipse":{"cx":0.98,"cy":0.5,"rx":0.1,"ry":0.1},"uncertain":false}],
             "stages":[{"stage":"windows","status":"done","reason":"Glazed."}]}
            """, Stages);
        Assert.True(r.Ok, string.Join(";", r.Errors));
        var e = r.Value!.Findings[0].Ellipse;
        Assert.True(e.Cx + e.Rx <= 1 && e.Cx - e.Rx >= 0); // circle pulled inside the photo
        Assert.True(r.Value.Findings[0].CircleCut);
        Assert.Equal([("Structure", StageStatus.NotVisible), ("Windows", StageStatus.Done)], r.Value.Stages.Select(s => (s.Stage, s.Status)));
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("""{"findings":[]}""")]
    [InlineData("""{"findings":[{"title":"","description":"d","ellipse":{"cx":0.5,"cy":0.5,"rx":0.1,"ry":0.1},"uncertain":false}],"stages":[]}""")]
    [InlineData("""{"findings":[{"title":"t","description":"d","ellipse":{"cx":1.7,"cy":0.5,"rx":0.1,"ry":0.1},"uncertain":false}],"stages":[]}""")]
    [InlineData("""{"findings":[],"stages":[{"stage":"Roof","status":"done","reason":"r"}]}""")]
    [InlineData("""{"findings":[],"stages":[{"stage":"Windows","status":"finished","reason":"r"}]}""")]
    [InlineData("""{"findings":[{"title":"Unsafe wall","description":"This violates the building code.","ellipse":{"cx":0.5,"cy":0.5,"rx":0.1,"ry":0.1},"uncertain":false}],"stages":[]}""")]
    [InlineData("""{"findings":[{"title":"Damp","description":"There is hidden damage behind the wall.","ellipse":{"cx":0.5,"cy":0.5,"rx":0.1,"ry":0.1},"uncertain":false}],"stages":[]}""")]
    public void Invalid_or_forbidden_output_is_rejected(string json) =>
        Assert.False(AnalysisValidator.ValidatePhoto(json, Stages).Ok);

    [Fact]
    public void Comparison_must_account_for_every_previous_finding_once()
    {
        Assert.False(AnalysisValidator.ValidateComparison("""{"items":[]}""", ["P1"], ["C1"]).Ok);
        Assert.False(AnalysisValidator.ValidateComparison("""{"items":[{"previous":"P1","current":null,"change":"worse","note":""}]}""", ["P1"], []).Ok);
        // One current finding may continue two previous ones, but cannot also be new.
        Assert.True(AnalysisValidator.ValidateComparison("""{"items":[{"previous":"P1","current":"C1","change":"unchanged","note":""},{"previous":"P2","current":"C1","change":"better","note":""}]}""", ["P1", "P2"], ["C1"]).Ok);
        Assert.False(AnalysisValidator.ValidateComparison("""{"items":[{"previous":"P1","current":"C1","change":"unchanged","note":""},{"previous":null,"current":"C1","change":"new","note":""}]}""", ["P1"], ["C1"]).Ok);
        // Recorded on 21 December 2026: still there, but no current finding describes it.
        var still = AnalysisValidator.ValidateComparison("""{"items":[{"previous":"P5","current":null,"change":"still_visible","note":"The red painted circle is still visible in B1."}]}""", ["P5"], ["C1"]);
        Assert.Equal(ComparisonChange.StillVisible, still.Value!.Items.Single(i => i.PreviousRef == "P5").Change);
        Assert.False(AnalysisValidator.ValidateComparison("""{"items":[{"previous":"P5","current":null,"change":"unchanged","note":""}]}""", ["P5"], []).Ok);

        var ok = AnalysisValidator.ValidateComparison("""{"items":[{"previous":"P1","current":"C2","change":"worse","note":"wider"}]}""", ["P1"], ["C1", "C2"]);
        Assert.True(ok.Ok);
        Assert.Contains(ok.Value!.Items, i => i.CurrentRef == "C1" && i.Change == ComparisonChange.New);
    }

    [Fact]
    public void A_previous_finding_whose_place_was_not_photographed_is_not_called_unchanged_or_gone()
    {
        var ok = AnalysisValidator.ValidateComparison("""{"items":[{"previous":"P1","current":"C1","change":"unchanged","note":""},{"previous":"P2","current":null,"change":"not_photographed","note":"No photo of the corridor."}]}""", ["P1", "P2"], ["C1"]);
        Assert.True(ok.Ok, string.Join(" ", ok.Errors));
        Assert.Equal(ComparisonChange.NotPhotographed, ok.Value!.Items.Single(i => i.PreviousRef == "P2").Change);

        Assert.False(AnalysisValidator.ValidateComparison("""{"items":[{"previous":"P1","current":"C1","change":"not_photographed","note":""}]}""", ["P1"], ["C1"]).Ok);
        Assert.False(AnalysisValidator.ValidateComparison("""{"items":[{"previous":"P1","current":null,"change":"unchanged","note":""}]}""", ["P1"], []).Ok);
    }
}
