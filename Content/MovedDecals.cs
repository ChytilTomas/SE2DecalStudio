using System.Numerics;

namespace SE2DecalStudio.Content;

/// <summary>How the blocks of a copied ship were turned and shifted when they were added to another ship. The game turns copies, also for its symmetry, and never mirrors one.</summary>
/// <param name="By">In metres, after turning.</param>
internal readonly record struct Shift(Quaternion Turn, Vector3 By)
{
    private const float Half = 0.70710678f, CellsInMetre = 4f, Near = 0.01f;

    /// <summary>From where one block was and is. Exact: only quarter turns and whole cells are possible. Null if it is anything else.</summary>
    public static Shift? Of(Vector3 was, Quaternion wasTurned, Vector3 now, Quaternion nowTurned)
    {
        Quaternion turn = Quaternion.Normalize(nowTurned * Quaternion.Conjugate(wasTurned));
        var exact = new Quaternion(Snap(turn.X), Snap(turn.Y), Snap(turn.Z), Snap(turn.W));
        Vector3 by = now - Vector3.Transform(was, turn), cells = Round(by * CellsInMetre) / CellsInMetre;
        if (!(MathF.Abs(Quaternion.Dot(turn, exact) - 1f) < 1e-3f && MathF.Abs(exact.LengthSquared() - 1f) < 1e-3f && (by - cells).Length() < Near))
            return null;
        return new(Quaternion.Normalize(exact), cells);

        static float Snap(float value) => new[] { 0f, 0.5f, Half, 1f }.MinBy(v => MathF.Abs(MathF.Abs(value) - v)) * (value < 0f ? -1f : 1f);
        static Vector3 Round(Vector3 v) => new(MathF.Round(v.X), MathF.Round(v.Y), MathF.Round(v.Z));
    }

    /// <summary>Whether another block was moved the same way.</summary>
    public bool Moves(Vector3 was, Vector3 now) => (Point(was) - now).Length() < Near;

    public Vector3 Point(Vector3 at) => Vector3.Transform(at, Turn) + By;

    public float[] Point(float[] at) => Numbers(Point(new Vector3(at[0], at[1], at[2])));
    public float[] Direction(float[] to) => Numbers(Vector3.Transform(new Vector3(to[0], to[1], to[2]), Turn));

    public float[] Turned(float[] orientation)
    {
        Quaternion q = Quaternion.Normalize(Turn * new Quaternion(orientation[0], orientation[1], orientation[2], orientation[3]));
        return [q.X, q.Y, q.Z, q.W];
    }

    private static float[] Numbers(Vector3 v) => [v.X, v.Y, v.Z];
}

/// <summary>Decals that follow their blocks: onto another ship, with a part of one, and away and back with the game's own undo.</summary>
internal static class MovedDecals
{
    /// <summary>That many come along when copies are added at once, for example in a row. The renderer has each of them all the time.</summary>
    public const int MostAtOnce = 2000;

    /// <summary>The blocks that a decal still shows on, by their place in its list. Without those whose cell is not known.</summary>
    public static IEnumerable<(int Index, Cell Cell)> Alive(SavedDecal decal) =>
        from i in Enumerable.Range(0, decal.Blocks.Length)
        where !decal.Gone.Contains(i) && decal.Blocks[i].Length == 3
        select (i, new Cell(decal.Blocks[i][0], decal.Blocks[i][1], decal.Blocks[i][2]));

    public static HashSet<Cell> CellsUnder(IEnumerable<SavedDecal> decals) => decals.SelectMany(Alive).Select(b => b.Cell).ToHashSet();

    /// <summary>
    /// As it is on a copy that has only some of the blocks: cut away where the others were. It must not get onto whatever is there on another ship.
    /// The same one if nothing is missing. Null if no block of it is left.
    /// </summary>
    /// <param name="onlyThese">Blocks whose cell is not known count as missing too.</param>
    public static SavedDecal? On(this SavedDecal decal, IReadOnlySet<Cell> blocks, bool onlyThese)
    {
        int[] there = Alive(decal).Where(b => blocks.Contains(b.Cell)).Select(b => b.Index).ToArray();
        int[] missing = Enumerable.Range(0, decal.Blocks.Length).Where(i => !decal.Gone.Contains(i) && (onlyThese || decal.Blocks[i].Length == 3)).Except(there).ToArray();
        return there.Length == 0 && (onlyThese || missing.Length > 0) ? null : missing.Length == 0 ? decal : decal with { Gone = [.. decal.Gone.Union(missing).Order()] };
    }

    /// <summary>
    /// The same decal on the same blocks at another place. Sizes, the picture, text and icon stay as they are, and so does all that is said in fractions
    /// of the picture or as seen from a moving part. Null if none of its blocks is there.
    /// </summary>
    /// <param name="blocks">For each block by which cell it is known now. A turned block of several cells can be known by another one.</param>
    public static SavedDecal? Moved(this SavedDecal decal, Shift shift, IReadOnlyDictionary<Cell, Cell> blocks)
    {
        Dictionary<int, Cell> now = Alive(decal).Where(b => blocks.ContainsKey(b.Cell)).ToDictionary(b => b.Index, b => blocks[b.Cell]);
        if (now.Count == 0)
            return null;
        return decal with
        {
            Position = shift.Point(decal.Position), Orientation = shift.Turned(decal.Orientation),
            Aim = decal.Aim is { Length: 9 } aim ? [.. shift.Point(aim[..3]), .. shift.Direction(aim[3..6]), .. shift.Direction(aim[6..])] : null,
            Patches = decal.Patches?.Select(p => p with { Position = shift.Point(p.Position), Orientation = shift.Turned(p.Orientation) }).ToArray(),
            Blocks = decal.Blocks.Select((_, i) => now.TryGetValue(i, out Cell cell) ? new[] { cell.X, cell.Y, cell.Z } : []).ToArray(),
            Beside = decal.Beside?.Where(b => blocks.ContainsKey(new Cell(b[0], b[1], b[2]))).Select(b => blocks[new Cell(b[0], b[1], b[2])]).Select(c => new[] { c.X, c.Y, c.Z }).ToArray(),
            Gone = [.. decal.Gone.Union(Enumerable.Range(0, decal.Blocks.Length).Where(i => !now.ContainsKey(i))).Order()],
        };
    }

    /// <summary>
    /// With the blocks beside it that were there before, if that is not known yet: from the ship that it is still on. Where it goes there can be others, and it must not show on these.
    /// </summary>
    /// <param name="ship">Its blocks: by which cell each is known, and between which corners it lies, in metres.</param>
    public static SavedDecal KnowBeside(this SavedDecal decal, IReadOnlyList<(Cell Cell, Vector3 Min, Vector3 Max)> ship)
    {
        if (decal.Beside != null)
            return decal;
        BoxReach[] boxes = [.. decal.Boxes()];
        (Vector3 Min, Vector3 Max)[] bounds = Array.ConvertAll(boxes, b => b.Bounds);
        (Vector3 min, Vector3 max) = (bounds.Select(b => b.Min).Aggregate(Vector3.Min), bounds.Select(b => b.Max).Aggregate(Vector3.Max));
        HashSet<Cell> under = decal.Blocks.Where(b => b.Length == 3).Select(b => new Cell(b[0], b[1], b[2])).ToHashSet();
        return decal with
        {
            Beside = ship.Where(b => b.Min.X < max.X && b.Max.X > min.X && b.Min.Y < max.Y && b.Max.Y > min.Y && b.Min.Z < max.Z && b.Max.Z > min.Z
                                     && !under.Contains(b.Cell) && boxes.Any(box => box.Reach(b.Min, b.Max) != null))
                .Take(SavedDecal.MaxBeside).Select(b => new[] { b.Cell.X, b.Cell.Y, b.Cell.Z }).ToArray(),
        };
    }

    /// <summary>The cells of the blocks beside decals.</summary>
    public static IEnumerable<Cell> CellsBeside(IEnumerable<SavedDecal> decals) => decals.SelectMany(d => d.Beside ?? []).Select(b => new Cell(b[0], b[1], b[2]));

    /// <summary>Without the parts on some more of its blocks.</summary>
    public static SavedDecal Without(this SavedDecal decal, IReadOnlyCollection<int> blocks) => decal with { Gone = [.. decal.Gone.Union(blocks).Order()] };
}

/// <summary>Some of the blocks under a decal.</summary>
/// <param name="Mark">Which decal.</param>
/// <param name="Of">All its blocks as they were. If the player changed the decal since, they are others, and it is left alone.</param>
internal sealed record PartOfDecal(object Mark, int[][] Of, int[] Blocks)
{
    public bool Fits(SavedDecal decal) => ReferenceEquals(decal.Mark, Mark) && ReferenceEquals(decal.Blocks, Of);

    /// <summary>With the parts on these blocks again.</summary>
    public SavedDecal Mend(SavedDecal decal) => Fits(decal) && decal.Gone.Any(Blocks.Contains) ? decal with { Gone = decal.Gone.Where(i => !Blocks.Contains(i)).ToArray() } : decal;
}

/// <summary>What the game's own undo or redo took away together with blocks, for when it brings these back. Never changed once made.</summary>
/// <param name="Whole">Decals that were on these blocks only, as they were, oldest first.</param>
/// <param name="Parts">Decals that are on others too.</param>
/// <param name="Cells">The blocks under both.</param>
internal sealed record TakenDecals(IReadOnlyList<SavedDecal> Whole, IReadOnlyList<PartOfDecal> Parts, IReadOnlyDictionary<string, byte[]> Pictures, IReadOnlySet<Cell> Cells)
{
    /// <summary>The marks of all decals of the ship as they lay on each other, the lowest first.</summary>
    public IReadOnlyList<object> Order { get; private init; } = [];

    /// <summary>One of these is back and lies on top of all. Those that lay above it, and what lies on these, must be put on top again: these ones, the lowest first.</summary>
    /// <param name="drawn">What else is on the ship, the lowest first.</param>
    public static List<SavedDecal> Above(SavedDecal back, IReadOnlyList<object> order, IEnumerable<SavedDecal> drawn)
    {
        var place = new Dictionary<object, int>(ReferenceEqualityComparer.Instance);
        for (int i = 0; i < order.Count; i++)
            place[order[i]] = i;
        int own = place.GetValueOrDefault(back.Mark, int.MaxValue);
        HashSet<Cell> under = All(back).ToHashSet();
        var above = new List<SavedDecal>();
        foreach (SavedDecal decal in drawn)
        {
            // One that is not known there was placed since, so it is newer. Only on the same block can one hide the other.
            if (ReferenceEquals(decal.Mark, back.Mark) || place.TryGetValue(decal.Mark, out int at) && at < own)
                continue;
            List<Cell> cells = All(decal).ToList();
            if (!cells.Any(under.Contains))
                continue;
            above.Add(decal);
            under.UnionWith(cells);
        }
        return above;

        // Also where it is cut: that part may just be on its way back.
        static IEnumerable<Cell> All(SavedDecal decal) => decal.Blocks.Where(b => b.Length == 3).Select(b => new Cell(b[0], b[1], b[2]));
    }

    /// <param name="on">All decals of the ship.</param>
    /// <param name="blocks">The first cells of the blocks that go.</param>
    public static TakenDecals? Of(IEnumerable<SavedDecal> on, IReadOnlySet<Cell> blocks, IReadOnlyDictionary<string, byte[]> pictures)
    {
        var whole = new List<SavedDecal>();
        var parts = new List<PartOfDecal>();
        var cells = new HashSet<Cell>();
        var order = new List<object>();
        foreach (SavedDecal decal in on)
        {
            order.Add(decal.Mark);
            List<(int Index, Cell Cell)> alive = MovedDecals.Alive(decal).ToList(), go = alive.Where(b => blocks.Contains(b.Cell)).ToList();
            if (go.Count == 0)
                continue;
            if (go.Count < alive.Count)
                parts.Add(new(decal.Mark, decal.Blocks, go.Select(b => b.Index).ToArray()));
            else if (pictures.ContainsKey(decal.Asset))
                whole.Add(decal);
            else
                continue;
            cells.UnionWith(go.Select(b => b.Cell));
        }
        return whole.Count + parts.Count == 0 ? null : new(whole, parts, whole.Select(d => d.Asset).Distinct().ToDictionary(a => a, a => pictures[a]), cells) { Order = order };
    }
}

/// <summary>Something that happened to ships on the server and concerns their decals. The client's tick does the same to those that are drawn, a little later.</summary>
internal sealed record DecalStep
{
    /// <summary>A ship went and is back with a new number.</summary>
    public (int Was, int Now)? Number { get; init; }
    /// <summary>These went with their blocks on this ship.</summary>
    public (int Grid, TakenDecals Decals)? Gone { get; init; }
    /// <summary>These come, on top of all others. Some can be there still: the client may not have noticed yet that they had gone.</summary>
    public IReadOnlyList<SavedDecal> Come { get; init; } = [];
    public IReadOnlyDictionary<string, byte[]> Pictures { get; init; } = new Dictionary<string, byte[]>();
    /// <summary>For those that come back: see <see cref="TakenDecals.Order"/>.</summary>
    public IReadOnlyList<object> Order { get; init; } = [];
    /// <summary>The blocks under these parts are back.</summary>
    public IReadOnlyList<PartOfDecal> Back { get; init; } = [];
    /// <summary>They come onto a ship that is there already: its blocks take longer to come than a new ship.</summary>
    public bool OntoOther { get; init; }

    /// <summary>All decals after these steps. The same again if the steps were done already: whoever asks may be late.</summary>
    /// <param name="decals">From this place on: those whose ship may not be there any more.</param>
    /// <param name="unsure">The same for the result.</param>
    public static List<SavedDecal> After(IReadOnlyList<SavedDecal> decals, ref int unsure, IEnumerable<DecalStep> steps)
    {
        List<SavedDecal> sure = decals.Take(unsure).ToList(), others = decals.Skip(unsure).ToList();
        foreach (DecalStep step in steps)
        {
            if (step.Number is var (was, now))
            {
                others.InsertRange(0, sure.Where(d => d.Grid == was));
                sure.RemoveAll(d => d.Grid == was);
                Each(others, d => d.Grid == was ? d with { Grid = now } : d);
            }
            HashSet<object> go = step.Come.Concat(step.Gone?.Decals.Whole ?? []).Select(d => d.Mark).ToHashSet();
            foreach (List<SavedDecal> list in new[] { sure, others })
            {
                if (go.Count > 0)
                    list.RemoveAll(d => go.Contains(d.Mark));
                foreach (PartOfDecal part in step.Gone?.Decals.Parts ?? [])
                    Each(list, d => part.Fits(d) ? d.Without(part.Blocks) : d);
                foreach (PartOfDecal part in step.Back)
                    Each(list, part.Mend);
            }
            others.AddRange(step.Come);
        }
        unsure = sure.Count;
        return [.. sure, .. others];

        static void Each(List<SavedDecal> list, Func<SavedDecal, SavedDecal> change)
        {
            for (int i = 0; i < list.Count; i++)
                list[i] = change(list[i]);
        }
    }
}
