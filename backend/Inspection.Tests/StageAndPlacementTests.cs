using Inspection.Api.Ai;
using Inspection.Api.Data;
using Inspection.Api.Jobs;
using Inspection.Api.Reports;

namespace Inspection.Tests;

/// <summary>When the drawing may settle a stage or package as Done, and when placement asks the model again.</summary>
public class StageFromDrawingTests
{
    private static readonly Guid Photo = Guid.NewGuid();
    private static readonly (Guid, Guid?)[] Photos = [(Photo, null)];
    private static readonly HashSet<string> All = ["electrical", "heating", "plumbing", "ventilation", "windows", "fixtures"];

    private static ElementChecks.Seen Seen(string type, string? system, InstalledState state = InstalledState.Installed, int count = 1) =>
        new(Guid.NewGuid(), Photo, type, system, count, state, null);

    private static ElementChecks.Planned Planned(string type, string system = "", string unit = "pcs", double quantity = 1) =>
        new(null, system, type, unit, quantity);

    [Fact]
    public void A_package_is_judged_by_its_own_trade_not_by_the_other_trades_of_its_stage()
    {
        // The flat plans radiators only; they are all there. The "Plumbing" stage also stands for heating.
        ElementChecks.Planned[] planned = [Planned("Radiator", "heating", quantity: 2)];
        ElementChecks.Seen[] seen = [Seen("Radiator", "heating", count: 2)];

        Assert.Equal(StageStatus.Done, StageFromDrawing.Decide(["heating"], StageStatus.InProgress, All, planned, Photos, seen)?.Status);
        // The plumbing package: no plumbing planned here, none seen, the model says not started. Not done.
        Assert.Null(StageFromDrawing.Decide(["plumbing"], StageStatus.NotStarted, All, planned, Photos, seen));
        Assert.Null(StageFromDrawing.Decide(["plumbing"], StageStatus.InProgress, All, planned, Photos, seen));
    }

    [Fact]
    public void A_drawing_without_any_layers_of_a_trade_says_nothing_about_it()
    {
        // The drawing has heating only. The model says electrical is in progress; one fitted socket is seen.
        var covered = StageFromDrawing.Covered([("Radiator", "heating"), ("Pipe", "heating")]);
        Assert.Equal(["heating"], covered.Order());
        ElementChecks.Seen[] seen = [Seen("Socket", "electrical")];

        Assert.Null(StageFromDrawing.Decide(["electrical"], StageStatus.InProgress, covered, [], Photos, seen));
        // A drawing that does plan electrical work elsewhere, but nothing in this flat: what is seen is all there is.
        Assert.Equal(StageStatus.Done, StageFromDrawing.Decide(["electrical"], StageStatus.InProgress, All, [], Photos, seen)?.Status);
    }

    [Fact]
    public void A_stage_of_several_trades_needs_the_drawing_to_cover_all_of_them()
    {
        var mapping = Trades.DefaultStageMapping();
        ElementChecks.Planned[] planned = [Planned("Radiator", "heating")];
        ElementChecks.Seen[] seen = [Seen("Radiator", "heating")];
        // "Plumbing" is plumbing, heating and ventilation. A heating-only drawing cannot say the whole stage is done.
        Assert.Null(StageFromDrawing.Decide("Plumbing", StageStatus.InProgress, mapping, StageFromDrawing.Covered([("Radiator", "heating")]), planned, Photos, seen));
        Assert.Equal(StageStatus.Done, StageFromDrawing.Decide("Plumbing", StageStatus.InProgress, mapping, All, planned, Photos, seen)?.Status);
    }
}

public class PlacementMemoryTests
{
    private static readonly Guid Room = Guid.NewGuid();

    private static Photo NewPhoto(int minute, Guid? room = null) => new()
    {
        Id = Guid.NewGuid(), RoomId = room ?? Room, CapturedAt = new DateTimeOffset(2027, 5, 1, 10, minute, 0, TimeSpan.Zero),
    };

    private static ElementCheck Missing(string type, string system = "", FindingDecision decision = FindingDecision.Pending) => new()
    {
        Id = Guid.NewGuid(), RoomId = Room, Type = type, System = system, Unit = "pcs", Status = CheckStatus.Missing, Decision = decision,
    };

    private static PlacedMark Mark(Photo p, ElementCheck c) =>
        new(p.Id, c.RoomId, CheckKeys.Of(c.System, c.Type, c.Unit), c.Type, new EllipseDto(0.5, 0.5, 0.1, 0.1), "Here.");

    private static List<string> Ids(params ElementCheck[] checks) => [.. checks.Select(Placements.TargetId)];

    [Fact]
    public void A_photo_answered_before_is_not_asked_again_only_the_new_photo_is()
    {
        var radiator = Missing("Radiator", "heating");
        var (first, second) = (NewPhoto(1), NewPhoto(2));
        var earlier = new PlacementStore([Mark(first, radiator)], [new(first.Id, first.RoomId, Ids(radiator))]);
        var memory = new PlacementMemory([earlier]);

        Assert.False(memory.Needs(first, Ids(radiator)));
        Assert.Single(memory.Answer(first, Ids(radiator))!.Value.Marks);
        Assert.True(memory.Needs(second, Ids(radiator)));
        // A new missing thing is a new question; when one of them is found, the rest is still answered.
        var boiler = Missing("Boiler", "heating");
        Assert.True(memory.Needs(first, Ids(radiator, boiler)));
        var both = new PlacementMemory([new([Mark(first, radiator), Mark(first, boiler)], [new(first.Id, first.RoomId, Ids(radiator, boiler))])]);
        Assert.False(both.Needs(first, Ids(radiator)));
        // The photo moved to another room: a different question.
        var moved = new Photo { Id = first.Id, RoomId = Guid.NewGuid(), CapturedAt = first.CapturedAt };
        Assert.True(memory.Needs(moved, Ids(radiator)));
    }

    [Fact]
    public void A_question_is_never_paid_for_more_than_twice_without_an_answer()
    {
        var radiator = Missing("Radiator", "heating");
        var photo = NewPhoto(1);
        PlacementStore Failed(int paid) => new([], [new(photo.Id, photo.RoomId, Ids(radiator), Failed: true, paid)]);

        Assert.True(new PlacementMemory([Failed(1)]).Needs(photo, Ids(radiator)));
        Assert.False(new PlacementMemory([Failed(1), Failed(1)]).Needs(photo, Ids(radiator)));
        Assert.False(new PlacementMemory([Failed(2)]).Needs(photo, Ids(radiator)));
        // The AI was down: nothing was paid, so it is asked again however often that happened.
        Assert.True(new PlacementMemory([Failed(0), Failed(0), Failed(0)]).Needs(photo, Ids(radiator)));
        // Once something changes (another thing goes missing), it is a new question.
        Assert.True(new PlacementMemory([Failed(2)]).Needs(photo, Ids(radiator, Missing("Boiler", "heating"))));
    }

    [Fact]
    public void Work_is_in_a_fixed_order_and_skips_things_the_employee_said_are_there()
    {
        var (late, early) = (NewPhoto(9), NewPhoto(1));
        var there = Missing("Boiler", "heating", FindingDecision.Rejected);
        var radiator = Missing("Radiator", "heating");
        var work = Placements.Work([there, radiator], [late, early]);
        Assert.Equal([early.Id, late.Id], work.Select(w => w.Photo.Id));
        Assert.All(work, w => Assert.Equal([radiator.Id], w.Targets.Select(t => t.Id)));
    }
}
