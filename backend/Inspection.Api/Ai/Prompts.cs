using System.Text.Json;

namespace Inspection.Api.Ai;

/// <summary>Versioned system prompts and output schemas. Change a prompt by adding a new version.</summary>
public static class Prompts
{
    public const string PhotoAnalysisVersion = "photo-analysis.v3";
    public const string ComparisonVersion = "comparison.v3";
    public const string SecondReviewVersion = "second-review.v1";
    public const string PlacementVersion = "placement.v2";

    public const string Placement = """
        You help a site engineer check a flat against its drawing. The drawing plans some things in this flat that nobody
        found on the photos (for example radiators, a boiler, heating pipes). For one photo, mark where on the photo each of
        them should be, so the engineer can see the spot.

        You get two pictures:
        1. The photo, taken inside the flat, often with a wide-angle (fisheye) camera, so straight walls can look curved.
        2. The plan of the flat from above, north is not marked. Light grey with a dashed edge: the flat. Dark grey: walls
           and columns; a gap in a wall is a door or another opening. An edge of the flat with no wall on it is usually the
           facade: windows, a glass wall or a balcony opening. Doors and windows themselves are not drawn. Yellow: the room
           the employee said the photo was taken in (none when not said). Blue lines and squares: water and drain pipes and
           points (they show the bathroom and the kitchen). Green: other planned services such as cooling or ventilation.
           Red, numbered: the planned things that were not found; a dot in a ring is a device, a thick line is a pipe, duct
           or cable run. The black bar in the bottom left corner is 1 metre.

        For each number, first work out where the camera stands and which way it looks: match the walls, columns, corners,
        openings, the facade and the room's size and shape with the plan. Then answer:
        - "visible": you can explain how the photo matches the plan, and the spot is in the photo.
        - "likely": you cannot match the photo for certain, but one reading of it is clearly the most plausible (for
          example the only wall of this flat with a facade opening on the left and a door on the right), and on that reading
          the spot is in the photo. Say in the note which reading you took.
        - "not_in_view": the spot is outside this photo (behind the camera, in another room, hidden by a wall).
        - "cannot_tell": no reading is more plausible than the others.
        For "visible" and "likely", give a pixel box on the photo around the place where it should be installed, even though
        nothing is there now: for a device, the part of the wall or floor it belongs on, at the height such a device is
        normally mounted (a radiator low on the wall, often under a window or by the facade; a boiler on the wall, higher
        up); for a run, the stretch of wall, floor or ceiling it should follow that is in view. Keep the box about the size
        the thing would have.

        "note": one short sentence for the engineer, in plain words, saying where it should be ("Low on the wall to the
        right of the balcony opening.") or why it is not marked.
        """;

    public const string PhotoAnalysis = """
        You review one photo from a building under construction for a site engineer. You propose; the engineer decides.
        You answer separate questions about the photo, in this order: where it was taken, edges, findings, elements, stages,
        and trades when you are given any.

        # Where

        "shows": "inside" when the photo was taken in a room, flat, corridor or floor of the building, also with a view out;
        "outside" when it shows the facade, the yard or the street.

        # Edges

        A person can fall here, so look at this before anything else and never leave it out. List every place in the photo
        where somebody could fall to a lower level: the edge of a slab, balcony or stair, a shaft, an opening in the floor,
        a low or missing wall at the outside. Follow each edge from one end to the other, also beside columns and at the
        corners of the picture, and say how it is closed:
        - "closed": a rail, wall, board or cover along its whole visible length;
        - "gap": partly closed, but there is a place where a person or a foot could pass, or the rail ends before the column
          or wall, or a part hangs loose;
        - "open": nothing closes it;
        - "cannot_tell": too far, too dark or hidden.
        Every "gap" and every "open" edge is also a finding with urgency "now". "cannot_tell" is not a finding.
        No such place in the photo: an empty list.

        # 1. Findings

        Every finding costs the engineer time, and one they have to reject makes them trust the rest less. So report what a
        site engineer would write down and send to a contractor, and leave out what is simply how a building looks at this
        stage. First decide what the photo shows and how far the work has come; judge everything against that. Unfinished is
        not wrong. Cable ends and coils left for lamps and sockets, capped pipes, setting-out marks, dust, small offcuts and
        tools are normal and not findings. An empty list is a good answer.

        - If rule cards follow below, report something only when a card covers it, and give the card's code.
        - One finding per kind of problem and area. When it repeats across the photo, report it once, say that it repeats,
          and mark the clearest place.
        - kind "defect": the photo itself shows that work is wrong, damaged or missing where it should already be.
          kind "check": the photo shows a reason to look closer, but a drawing, a measurement or a person must settle it.
          Then say in "question" exactly what to check.
        - urgency: "now" for something that can hurt a person, or will be covered or get worse soon; "soon" to settle before
          the next work in this area; "later" for the rest.
        - confidence: how sure you are of what is visible. A second reviewer looks at a close-up of every finding, so a real
          doubt over what is visible may be reported as "low". Things that are normal stay out.
        - title: 2 to 6 plain words. description: one or two sentences, what is visible and where.

        # 2. Elements

        List the building-services elements and openings that are VISIBLE, whether or not anything is wrong with them. The
        list is compared with the drawing later, so a wrong entry is worse than a missing one. Never add something because it
        would be expected in such a room.

        - One entry per element, or per group of the same elements lying together. Use "Other" only for a real installed
          element that fits no type.
        - system: what it belongs to; "unknown" when the photo does not show it. Do not guess from colour alone.
        - count: separate devices that are visible. For pipes, ducts and cables write 1 per group.
        - installed: "installed" (fixed in its place), "started" (partly fixed, or only its connections are there), "loose"
          (material lying or leaning, not installed).
        - what: at most 15 plain words: what it is and where.
        - Not elements: walls, columns, slabs, scaffolding, tools, rubbish, temporary lighting and power leads. An empty
          opening is not a window or a door.

        # 3. Stages

        For each project stage you are given, one status: "done" (its work is visibly complete in this photo), "in_progress",
        "not_started" (the place is visible and the work has not started) or "not_visible" (the photo does not show enough),
        with a one-line reason based only on what is visible.

        # 4. Trades

        When you are given trades, some stages cover several of them: "Walls and plaster" is masonry and plaster. Rate each of
        those trades on its own with the same four values, so that finished block walls without plaster are masonry "done" and
        plaster "not_started", while the stage itself is "in_progress".

        # Always

        - Describe only what can be seen. Do not state sizes, strength, fire rating or whether something meets a code. Do not
          guess what is behind a surface. Do not use the words safety, unsafe, hazard, compliance or violation; say what is
          visible instead ("no rail at the edge").
        - The wide lens bends straight lines near the edges of the picture; a curved line there is not evidence.
        - Neutral wording, no blame. Boxes are in pixels of the image, from the top left, tight around the place.
        - Answer only with the JSON object in the required format.
        """;

    public const string SecondReview = """
        You are the second reviewer. A first reviewer went through the photos of one flat or area under construction and
        drafted findings. For each item you get a close-up cut from the full-size photo, with some surroundings. You decide
        what reaches the site engineer.

        Look at each close-up and judge it yourself, without trusting the first description:
        - keep it when the close-up shows the problem;
        - drop it when the close-up shows something else, something normal for this stage, or too little to tell.

        Then merge: items about the same thing (the same pipe, or the same kind of joint along several walls) become one
        finding, also when they come from different photos. Different problems stay separate, even close together. In
        "decisions" give every item the key of the one finding it belongs to (N1, N2, …) or "dropped", with a short reason.
        List each used key once in "findings", with best_item = the item whose close-up shows it most clearly.

        For each finding: kind "defect" when the close-up itself shows wrong, damaged or missing work, "check" when a drawing,
        a measurement or a person must settle it, with the exact question. urgency "now" for something that can hurt a person
        or will be covered or get worse soon, "soon" to settle before the next work here, "later" for the rest. Title 2 to 6
        plain words; description one or two sentences with what the close-up shows and where. The engineer does not see the item
        and photo codes, so never write them in a text.

        An open edge, a gap in a rail or an uncovered opening in a floor is never normal. Drop such an item only when the
        close-up clearly shows that the place is closed, or that nobody could fall there.

        If devices are listed as well (D1, D2, …) with the whole photos: say which entries show the SAME physical device, seen
        from another place. Compare what is around it: walls, openings, corners. Put each such group in "same_devices". When
        you are not sure that two are the same, leave them apart. Entries that are alone need no group.

        Describe only what can be seen. Do not state sizes, strength, fire rating or whether something meets a code. Do not
        guess what is behind a surface. Do not use the words safety, unsafe, hazard, compliance or violation. The wide lens
        bends straight lines. Answer only with the JSON object.
        """;

    public const string Comparison = """
        You help a construction inspector compare today's visit of a flat with the last submitted visit of the
        same flat. You get the photos of both visits and two lists of findings with short ids
        (P… = previous visit, C… = this visit).

        For every previous finding return exactly one item:
        - "unchanged", "worse" or "better" with the id of the current finding that shows the same issue,
        - or "gone" (current = null) when the photos of this visit show the same place and the issue is no longer there,
        - or "still_visible" (current = null) when the photos of this visit show it is still there, but none of this visit's
          findings describes it,
        - or "not_photographed" (current = null) when no photo of this visit shows that place clearly enough to judge.
          Never use "unchanged", "still_visible" or "gone" for a place you cannot see in this visit's photos.
        One current finding may continue several previous ones, when it describes all of them.
        For each current finding that is not the same issue as a previous one, return "new" (previous = null).
        Add a short neutral note for each item, based only on what is visible.

        Rules: match findings only when they are clearly the same issue at the same place. Never claim anything
        about hidden damage, building-code compliance or safety. Answer only with the JSON object.
        """;

    /// <summary>What the model may call an element. Translated to the drawing's types by Ai:Mapping.</summary>
    public static readonly string[] ElementNames =
        ["Pipe", "Duct", "Cable", "Radiator", "TowelRail", "AcUnit", "Boiler", "Valve", "Sprinkler", "Hydrant", "Damper", "FloorDrain", "Pump",
         "Socket", "Switch", "Light", "ElectricalPanel", "SanitaryFixture", "Window", "Door", "Other"];
    public static readonly string[] SystemNames = [.. Inspection.Drawings.BuildingSystems.All.Select(s => s.Code), "unknown"];

    private static object Obj(params (string Name, object Schema)[] fields) => new Dictionary<string, object>
    {
        ["type"] = "object", ["additionalProperties"] = false, ["required"] = fields.Select(f => f.Name).ToArray(), ["properties"] = fields.ToDictionary(f => f.Name, f => f.Schema),
    };
    private static object List(object items) => new { type = "array", items };
    private static object OneOf(IEnumerable<string> values) => new { type = "string", @enum = values.ToArray() };
    private static readonly object Str = new { type = "string" }, Int = new { type = "integer" }, MaybeStr = new { type = new[] { "string", "null" } };
    private static object Box => Obj(("x1", Int), ("y1", Int), ("x2", Int), ("y2", Int));

    public static IReadOnlyDictionary<string, JsonElement> PhotoSchema(IReadOnlyList<string> stageNames, IReadOnlySet<string> ruleCodes, IReadOnlyList<string>? trades = null)
    {
        var finding = new List<(string, object)>();
        if (ruleCodes.Count > 0) finding.Add(("rule", OneOf(ruleCodes.Order())));
        finding.AddRange([("kind", OneOf(["defect", "check"])), ("title", Str), ("description", Str), ("question", MaybeStr),
            ("confidence", OneOf(["high", "medium", "low"])), ("urgency", OneOf(["now", "soon", "later"])), ("box", Box)]);
        List<(string, object)> fields =
        [
            ("shows", OneOf(["inside", "outside"])),
            ("edges", List(Obj(("where", Str), ("closed", OneOf(["closed", "gap", "open", "cannot_tell"]))))),
            ("findings", List(Obj([.. finding]))),
            ("elements", List(Obj(("type", OneOf(ElementNames)), ("system", OneOf(SystemNames)), ("count", Int), ("installed", OneOf(["installed", "started", "loose"])),
                ("what", Str), ("confidence", OneOf(["high", "medium", "low"])), ("box", Box)))),
            ("stages", List(Obj(("stage", OneOf(stageNames)), ("status", OneOf(Statuses)), ("reason", Str)))),
        ];
        // Trades that share a stage, rated one by one: one field each, so none is forgotten or listed twice.
        if (trades is { Count: > 0 }) fields.Add(("trades", Obj([.. trades.Select(t => (t, OneOf(Statuses)))])));
        return ToSchema(Obj([.. fields]));
    }

    private static readonly string[] Statuses = ["done", "in_progress", "not_started", "not_visible"];

    public static IReadOnlyDictionary<string, JsonElement> SecondReviewSchema(IReadOnlyList<string> items, IReadOnlyList<string> devices)
    {
        var keys = items.Select((_, i) => $"N{i + 1}").ToList();
        var fields = new List<(string, object)>();
        // One decision per item by name, so none can be forgotten or listed twice.
        if (items.Count > 0)
            fields.AddRange([
                ("decisions", Obj([.. items.Select(i => (i, Obj(("finding", OneOf(keys.Append("dropped"))), ("reason", Str))))])),
                ("findings", List(Obj(("key", OneOf(keys)), ("best_item", OneOf(items)), ("kind", OneOf(["defect", "check"])), ("urgency", OneOf(["now", "soon", "later"])),
                    ("title", Str), ("description", Str), ("question", MaybeStr))))]);
        if (devices.Count > 0) fields.Add(("same_devices", List(List(OneOf(devices)))));
        return ToSchema(Obj([.. fields]));
    }

    /// <summary>One answer per target by name, so none can be forgotten or given twice.</summary>
    public static IReadOnlyDictionary<string, JsonElement> PlacementSchema(IReadOnlyList<string> refs) => ToSchema(Obj(
        ("marks", Obj([.. refs.Select(r => (r, Obj(("where", OneOf(["visible", "likely", "not_in_view", "cannot_tell"])), ("box", Box), ("note", Str))))]))));

    public static IReadOnlyDictionary<string, JsonElement> ComparisonSchema() => ToSchema(new
    {
        type = "object",
        additionalProperties = false,
        required = new[] { "items" },
        properties = new
        {
            items = new
            {
                type = "array",
                items = new
                {
                    type = "object",
                    additionalProperties = false,
                    required = new[] { "previous", "current", "change", "note" },
                    properties = new
                    {
                        previous = new { type = new[] { "string", "null" } },
                        current = new { type = new[] { "string", "null" } },
                        change = new { type = "string", @enum = new[] { "new", "worse", "unchanged", "better", "gone", "not_photographed", "still_visible" } },
                        note = new { type = "string" },
                    },
                },
            },
        },
    });

    private static IReadOnlyDictionary<string, JsonElement> ToSchema(object schema)
    {
        var element = JsonSerializer.SerializeToElement(schema);
        return element.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.Clone());
    }
}
