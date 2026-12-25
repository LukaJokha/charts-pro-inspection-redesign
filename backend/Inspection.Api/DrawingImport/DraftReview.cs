using Inspection.Api.Data;
using Inspection.Drawings;
using Microsoft.EntityFrameworkCore;

namespace Inspection.Api.DrawingImport;

/// <summary>Kind: Added, Removed, Renamed or Changed. What: Floor, Flat, Room or Element.</summary>
public sealed record DrawingChange(string Kind, string What, string Where, string? Before, string? After);

/// <summary>The project's floors, flats, rooms and planned work as they are now (archived ones included).</summary>
public sealed record CurrentBuilding(IReadOnlyList<Floor> Floors, IReadOnlyList<Flat> Flats, IReadOnlyList<Room> Rooms, IReadOnlyList<ExpectedElement> Elements)
{
    public static async Task<CurrentBuilding> LoadAsync(AppDbContext db, Guid projectId, CancellationToken ct)
    {
        var published = await db.Drawings.Where(d => d.ProjectId == projectId && d.Status == DrawingStatus.Published).Select(d => (Guid?)d.Id).SingleOrDefaultAsync(ct);
        return new(
            await db.Floors.Where(f => f.ProjectId == projectId).OrderBy(f => f.SortOrder).ToListAsync(ct),
            await db.Flats.Where(f => f.ProjectId == projectId).OrderBy(f => f.SortOrder).ToListAsync(ct),
            await db.Rooms.Where(r => r.ProjectId == projectId).OrderBy(r => r.SortOrder).ToListAsync(ct),
            published is null ? [] : await db.ExpectedElements.AsNoTracking().Where(e => e.DrawingId == published).ToListAsync(ct));
    }
}

public sealed record RoomMatch(DraftPlace Draft, Room? Existing);
public sealed record FlatMatch(DraftPlace Draft, Flat? Existing, IReadOnlyList<RoomMatch> Rooms);
public sealed record FloorMatch(DraftFloor Draft, Floor? Existing, IReadOnlyList<FlatMatch> Flats);

/// <summary>Which floors, flats and rooms of a draft are the ones the project already has. Getting this wrong would hand one
/// flat's reports to another, so names decide, then a clear overlap on the plan, and the supervisor can always say otherwise.</summary>
public static class BuildingMatcher
{
    private const double SamePlace = 0.6;

    public static List<FloorMatch> Match(Draft draft, CurrentBuilding now)
    {
        var floors = Pair(draft.Floors, now.Floors.OrderBy(f => f.ArchivedAt != null).ToList(),
            (d, f) => Same(d.Name, f.Name),
            (d, f) => f.ArchivedAt is null && d.Elevation is { } a && f.Elevation is { } b && Math.Abs(a - b) < 0.05 ? 1 : 0);
        return draft.Floors.Select((d, i) => new FloorMatch(d, floors[i], Flats(d, floors[i], now))).ToList();
    }

    private static List<FlatMatch> Flats(DraftFloor floor, Floor? existing, CurrentBuilding now)
    {
        var known = existing is null ? [] : now.Flats.Where(f => f.FloorId == existing.Id).OrderBy(f => f.ArchivedAt != null).ToList();
        var pairs = Linked(floor.Flats, known, f => f.Id, f => f.Name,
            (d, f) => f.ArchivedAt is null && f.OutlineJson is not null ? Overlap(floor, d, existing!, Json.Deserialize<List<double[]>>(f.OutlineJson)!) : 0);
        var roomsOf = floor.Rooms.ToLookup(r => ElementAssigner.FlatOf(floor, r));
        return floor.Flats.Select((d, i) =>
        {
            var rooms = roomsOf[d.Id].ToList();
            var knownRooms = pairs[i] is not { } flat ? [] : now.Rooms.Where(r => r.FlatId == flat.Id).OrderBy(r => r.ArchivedAt != null).ToList();
            var roomPairs = Linked(rooms, knownRooms, r => r.Id, r => r.Name,
                (dr, r) => r.ArchivedAt is null ? Overlap(floor, dr, existing!, Json.Deserialize<List<double[]>>(r.OutlineJson)!) : 0);
            return new FlatMatch(d, pairs[i], rooms.Select((r, k) => new RoomMatch(r, roomPairs[k])).ToList());
        }).ToList();
    }

    private static T?[] Linked<T>(IReadOnlyList<DraftPlace> drafts, List<T> known, Func<T, Guid> id, Func<T, string> name, Func<DraftPlace, T, double> score) where T : class
    {
        var result = new T?[drafts.Count];
        var free = known.ToList();
        for (int i = 0; i < drafts.Count; i++)
            if (drafts[i].LinkSet && drafts[i].Link is { } link && free.FirstOrDefault(k => id(k) == link) is { } k) { result[i] = k; free.Remove(k); }
        var open = Enumerable.Range(0, drafts.Count).Where(i => !drafts[i].LinkSet).ToList();
        var auto = Pair(open.Select(i => drafts[i]).ToList(), free, (d, k) => Same(d.Name, name(k)), score);
        for (int n = 0; n < open.Count; n++) result[open[n]] = auto[n];
        return result;
    }

    private static TKnown?[] Pair<TDraft, TKnown>(IReadOnlyList<TDraft> drafts, List<TKnown> known, Func<TDraft, TKnown, bool> sameName, Func<TDraft, TKnown, double> score) where TKnown : class
    {
        var result = new TKnown?[drafts.Count];
        var free = known.ToList();
        for (int i = 0; i < drafts.Count; i++)
            if (free.FirstOrDefault(k => sameName(drafts[i], k)) is { } k) { result[i] = k; free.Remove(k); }
        var pairs = from i in Enumerable.Range(0, drafts.Count).Where(i => result[i] is null)
                    from k in free
                    let s = score(drafts[i], k)
                    where s >= SamePlace
                    orderby s descending
                    select (i, k);
        foreach (var (i, k) in pairs.ToList())
            if (result[i] is null && free.Remove(k)) result[i] = k;
        return result;
    }

    public static bool Same(string a, string b) => a.Length > 0 && string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);

    /// <summary>0..1: how much of the two outlines is common, in metres on the floor.</summary>
    private static double Overlap(DraftFloor floor, DraftPlace a, Floor existing, List<double[]> b)
    {
        var first = a.Outline.Select(Points).ToList();
        var second = b.Select(r => Points(r.Select((v, i) => v * (i % 2 == 0 ? existing.PlanWidth ?? floor.Width : existing.PlanDepth ?? floor.Depth)).ToArray())).ToList();
        if (Box.Of(first.Concat(second).SelectMany(p => p)) is not { } box) return 0;
        const int n = 40;
        int both = 0, either = 0;
        for (int i = 0; i < n; i++)
            for (int j = 0; j < n; j++)
            {
                var p = new Pt(box.MinX + box.Width * (i + 0.5) / n, box.MinY + box.Height * (j + 0.5) / n);
                bool x = first.Any(r => Geo.Inside(p, r)), y = second.Any(r => Geo.Inside(p, r));
                if (x && y) both++;
                if (x || y) either++;
            }
        return either == 0 ? 0 : (double)both / either;
    }

    private static List<Pt> Points(double[] p) => Enumerable.Range(0, p.Length / 2).Select(i => new Pt(p[2 * i], p[2 * i + 1])).ToList();
}

/// <summary>What the supervisor still has to look at, and what publishing would change.</summary>
public static class DraftReview
{
    /// <summary>Things that stop publishing.</summary>
    public static List<string> Blockers(Draft draft)
    {
        var list = new List<string>();
        if (draft.Floors.Count == 0) list.Add("There is no floor.");
        if (draft.Floors.All(f => f.Flats.Count == 0)) list.Add("No flats were found. Say which layer has the flats.");
        foreach (var f in draft.Floors)
        {
            if (string.IsNullOrWhiteSpace(f.Name)) list.Add("A floor has no name.");
            if (f.Height is null) list.Add($"{f.Name}: fill in the floor height.");
            if (f.Flats.Count(x => x.Name.Length == 0) is > 0 and var n) list.Add($"{f.Name}: {n} flat(s) have no name.");
            foreach (var name in Repeated(f.Flats)) list.Add($"{f.Name}: two flats are named \"{name}\".");
            foreach (var rooms in f.Rooms.GroupBy(r => ElementAssigner.FlatOf(f, r)).Where(g => g.Key is not null))
            {
                var flat = f.Flats.First(x => x.Id == rooms.Key).Name;
                if (rooms.Count(x => x.Name.Length == 0) is > 0 and var m) list.Add($"{f.Name} / {flat}: {m} room(s) have no name.");
                foreach (var name in Repeated(rooms)) list.Add($"{f.Name} / {flat}: two rooms are named \"{name}\".");
            }
        }
        foreach (var name in draft.Floors.GroupBy(f => f.Name.Trim(), StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1 && g.Key.Length > 0)) list.Add($"Two floors are named \"{name.Key}\".");
        return list;
    }

    private static IEnumerable<string> Repeated(IEnumerable<DraftPlace> places) =>
        places.Where(p => p.Name.Length > 0).GroupBy(p => p.Name.Trim(), StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1).Select(g => g.Key);

    /// <summary>Things worth a look that do not stop publishing.</summary>
    public static List<string> Flags(Draft draft, IReadOnlyList<DrawingBlock> blocks)
    {
        var list = new List<string>(draft.Warnings);
        foreach (var f in draft.Floors)
        {
            var off = f.Flats.Where(p => p.DrawnArea is { } d && Math.Abs(p.Area - d) > Math.Max(5, d * 0.12)).ToList();
            foreach (var p in off) list.Add(FormattableString.Invariant($"{f.Name} / {(p.Name.Length == 0 ? "unnamed flat" : p.Name)}: the outline has {p.Area:0} m², but the drawing says {p.DrawnArea:0} m². Check its borders."));
            if (f.Rooms.Count(r => ElementAssigner.FlatOf(f, r) is null) is > 0 and var n) list.Add($"{f.Name}: {n} room(s) are outside every flat and will be left out.");
            if (f.Elevation is null) list.Add($"{f.Name}: the drawing does not give its elevation.");
        }
        if (blocks.Where(b => b.ElementType is null && !b.Ignored).ToList() is { Count: > 0 } open)
            list.Add($"{open.Count} block name(s), {open.Sum(b => b.Count)} pieces, have no type yet. They are left out until you choose one.");
        return list;
    }

    /// <summary>"Bedroom", "Bedroom" in one flat → "Bedroom", "Bedroom (2)".</summary>
    public static DraftFloor NumberRepeatedRooms(DraftFloor floor)
    {
        var seen = new HashSet<(Guid?, string)>();
        return floor with
        {
            Rooms = floor.Rooms.OrderBy(r => r.LabelY).ThenBy(r => r.LabelX).Select(r =>
            {
                if (r.Name.Length == 0) return r;
                var flat = ElementAssigner.FlatOf(floor, r);
                var name = r.Name;
                for (int i = 2; !seen.Add((flat, name.ToLowerInvariant())); i++) name = $"{r.Name} ({i})";
                return r with { Name = name };
            }).ToList(),
        };
    }

    public static List<DrawingChange> Changes(IReadOnlyList<FloorMatch> match, CurrentBuilding now)
    {
        var list = new List<DrawingChange>();
        void Place(string what, string where, string? before, bool archived, string after)
        {
            if (before is null || archived) list.Add(new("Added", what, where, null, after));
            else if (before != after) list.Add(new("Renamed", what, where, before, after));
        }

        foreach (var f in match)
        {
            Place("Floor", "", f.Existing?.Name, f.Existing?.ArchivedAt is not null, f.Draft.Name);
            foreach (var flat in f.Flats)
            {
                Place("Flat", f.Draft.Name, flat.Existing?.Name, flat.Existing?.ArchivedAt is not null, flat.Draft.Name);
                foreach (var room in flat.Rooms) Place("Room", $"{f.Draft.Name} / {flat.Draft.Name}", room.Existing?.Name, room.Existing?.ArchivedAt is not null, room.Draft.Name);
            }
        }
        var floors = match.Select(m => m.Existing?.Id).ToHashSet();
        var flats = match.SelectMany(m => m.Flats).Select(m => m.Existing?.Id).ToHashSet();
        var rooms = match.SelectMany(m => m.Flats).SelectMany(m => m.Rooms).Select(m => m.Existing?.Id).ToHashSet();
        var floorName = now.Floors.ToDictionary(f => f.Id, f => f.Name);
        var flatById = now.Flats.ToDictionary(f => f.Id);
        foreach (var f in now.Floors.Where(f => f.ArchivedAt is null && !floors.Contains(f.Id))) list.Add(new("Removed", "Floor", "", f.Name, null));
        foreach (var f in now.Flats.Where(f => f.ArchivedAt is null && !flats.Contains(f.Id))) list.Add(new("Removed", "Flat", floorName[f.FloorId], f.Name, null));
        foreach (var r in now.Rooms.Where(r => r.ArchivedAt is null && !rooms.Contains(r.Id) && flats.Contains(r.FlatId)))
            list.Add(new("Removed", "Room", $"{floorName[flatById[r.FlatId].FloorId]} / {flatById[r.FlatId].Name}", r.Name, null));
        if (now.Elements.Count > 0) list.AddRange(ElementChanges(match, now));
        return list;
    }

    /// <summary>Planned work that differs, in floors, flats and rooms that exist in both revisions.</summary>
    private static IEnumerable<DrawingChange> ElementChanges(IReadOnlyList<FloorMatch> match, CurrentBuilding now)
    {
        static string Key(string system, string type, string name, string unit) => $"{system}|{type}|{name}|{unit}";
        var before = now.Elements.ToLookup(e => (e.FloorId, e.FlatId, e.RoomId));
        foreach (var f in match.Where(m => m.Existing is { ArchivedAt: null }))
        {
            var planned = ElementAssigner.Assign(f.Draft).ToLookup(e => (e.FlatId, e.RoomId));
            var places = new List<(string Where, Guid? DraftFlat, Guid? DraftRoom, Guid? Flat, Guid? Room)> { ($"{f.Draft.Name} / Common area", null, null, null, null) };
            foreach (var flat in f.Flats.Where(x => x.Existing is { ArchivedAt: null }))
            {
                places.Add(($"{f.Draft.Name} / {flat.Draft.Name}", flat.Draft.Id, null, flat.Existing!.Id, null));
                places.AddRange(flat.Rooms.Where(r => r.Existing is { ArchivedAt: null }).Select(r =>
                    ($"{f.Draft.Name} / {flat.Draft.Name} / {r.Draft.Name}", (Guid?)flat.Draft.Id, (Guid?)r.Draft.Id, (Guid?)flat.Existing.Id, (Guid?)r.Existing!.Id)));
            }
            foreach (var p in places)
            {
                var old = before[(f.Existing!.Id, p.Flat, p.Room)].ToDictionary(e => Key(e.System, e.Type, e.Name, e.Unit));
                foreach (var e in planned[(p.DraftFlat, p.DraftRoom)])
                {
                    if (!old.Remove(e.Key, out var o)) { yield return new("Added", "Element", p.Where, null, Describe(e.Name, e.Quantity, e.Unit)); continue; }
                    double tolerance = e.Unit == "m" ? Math.Max(0.5, o.Quantity * 0.02) : 0;
                    if (Math.Abs(o.Quantity - e.Quantity) > tolerance) yield return new("Changed", "Element", p.Where, Describe(o.Name, o.Quantity, o.Unit), Describe(e.Name, e.Quantity, e.Unit));
                }
                foreach (var o in old.Values) yield return new("Removed", "Element", p.Where, Describe(o.Name, o.Quantity, o.Unit), null);
            }
        }
    }

    private static string Describe(string name, double quantity, string unit) => FormattableString.Invariant($"{name}: {quantity:0.#} {unit}");
}

/// <summary>Makes a reviewed draft the project's building. Runs inside the caller's transaction, with the project locked.</summary>
public static class DrawingPublisher
{
    public static async Task ApplyAsync(AppDbContext db, Drawing drawing, Draft draft, IReadOnlyList<FloorMatch> match, CurrentBuilding now, DateTimeOffset at, CancellationToken ct)
    {
        // Archive first and park the old names, so that a name can move from one flat to another.
        var keptFloors = match.Where(m => m.Existing is not null).Select(m => m.Existing!).ToHashSet();
        var flatMatches = match.SelectMany(m => m.Flats).ToList();
        var keptFlats = flatMatches.Where(m => m.Existing is not null).Select(m => m.Existing!).ToHashSet();
        var roomMatches = flatMatches.SelectMany(m => m.Rooms).ToList();
        var keptRooms = roomMatches.Where(m => m.Existing is not null).Select(m => m.Existing!).ToHashSet();
        foreach (var f in now.Floors.Where(f => !keptFloors.Contains(f))) f.ArchivedAt ??= at;
        foreach (var f in now.Flats.Where(f => !keptFlats.Contains(f))) f.ArchivedAt ??= at;
        foreach (var r in now.Rooms.Where(r => !keptRooms.Contains(r))) r.ArchivedAt ??= at;
        foreach (var m in match.Where(m => m.Existing is { } e && e.Name != m.Draft.Name)) m.Existing!.Name = $"~{m.Existing.Id}";
        foreach (var m in flatMatches.Where(m => m.Existing is { } e && e.Name != m.Draft.Name)) m.Existing!.Name = $"~{m.Existing.Id}";
        foreach (var m in roomMatches.Where(m => m.Existing is { } e && e.Name != m.Draft.Name)) m.Existing!.Name = $"~{m.Existing.Id}";
        await db.SaveChangesAsync(ct);

        var order = 0;
        foreach (var m in match)
        {
            var d = m.Draft;
            var floor = m.Existing;
            if (floor is null) db.Floors.Add(floor = new Floor { Id = Guid.CreateVersion7(), ProjectId = drawing.ProjectId, CreatedAt = at });
            (floor.Name, floor.SortOrder, floor.ArchivedAt, floor.DrawingId) = (d.Name.Trim(), ++order, null, drawing.Id);
            (floor.Elevation, floor.Height, floor.PlanWidth, floor.PlanDepth) = (d.Elevation, d.Height, d.Width, d.Depth);
            floor.PlanJson = Json.Serialize(Plans.Walls(d));

            var ids = new Dictionary<Guid, Guid>();   // draft id → flat or room id
            var flatOrder = 0;
            foreach (var fm in m.Flats.OrderBy(x => x.Draft.Name, NaturalOrder.Instance))
            {
                var flat = fm.Existing;
                if (flat is null) db.Flats.Add(flat = new Flat { Id = Guid.CreateVersion7(), ProjectId = drawing.ProjectId, CreatedAt = at });
                (flat.FloorId, flat.Name, flat.SortOrder, flat.ArchivedAt) = (floor.Id, fm.Draft.Name.Trim(), ++flatOrder, null);
                flat.OutlineJson = Json.Serialize(fm.Draft.Outline.Select(r => Plans.Scale(d, r)));
                (flat.LabelX, flat.LabelY, flat.AreaM2) = (fm.Draft.LabelX / d.Width, fm.Draft.LabelY / d.Depth, fm.Draft.Area);
                ids[fm.Draft.Id] = flat.Id;

                var roomOrder = 0;
                foreach (var rm in fm.Rooms.OrderBy(x => x.Draft.Name, NaturalOrder.Instance))
                {
                    var room = rm.Existing;
                    if (room is null) db.Rooms.Add(room = new Room { Id = Guid.CreateVersion7(), ProjectId = drawing.ProjectId, CreatedAt = at });
                    (room.FlatId, room.Name, room.SortOrder, room.ArchivedAt) = (flat.Id, rm.Draft.Name.Trim(), ++roomOrder, null);
                    room.OutlineJson = Json.Serialize(rm.Draft.Outline.Select(r => Plans.Scale(d, r)));
                    (room.LabelX, room.LabelY) = (rm.Draft.LabelX / d.Width, rm.Draft.LabelY / d.Depth);
                    ids[rm.Draft.Id] = room.Id;
                }
            }
            db.ExpectedElements.AddRange(ElementAssigner.Assign(d).Select(e => new ExpectedElement
            {
                Id = Guid.CreateVersion7(),
                ProjectId = drawing.ProjectId,
                DrawingId = drawing.Id,
                FloorId = floor.Id,
                FlatId = e.FlatId is { } f ? ids[f] : null,
                RoomId = e.RoomId is { } r && ids.TryGetValue(r, out var rid) ? rid : null,
                System = e.System, Type = e.Type, Name = e.Name.Length > 300 ? e.Name[..300] : e.Name, Unit = e.Unit, Quantity = e.Quantity,
                GeometryJson = Json.Serialize(new Plans.ElementGeometry(e.Lines.Select(l => Plans.Scale(d, l)).ToList(), Plans.Scale(d, e.Points))),
            }));
        }
        await db.SaveChangesAsync(ct);
    }
}

/// <summary>"2" before "10", "2A" before "2B".</summary>
public sealed class NaturalOrder : IComparer<string>
{
    public static readonly NaturalOrder Instance = new();
    private static readonly StringComparer Text = StringComparer.Create(System.Globalization.CultureInfo.InvariantCulture, System.Globalization.CompareOptions.NumericOrdering | System.Globalization.CompareOptions.IgnoreCase);
    public int Compare(string? a, string? b) => Text.Compare(a, b);
}
