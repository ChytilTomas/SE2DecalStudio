using System.Text.Json.Serialization;

namespace SE2DecalStudio.Content;

/// <summary>What was known about a ship when its decals were saved, to recognise it and its blocks later.</summary>
internal sealed record SavedShip
{
    public string Name { get; init; } = "";
    public int BlockCount { get; init; }
    /// <summary>Kinds of blocks: the game's number of the block and how it is turned.</summary>
    public string[] Kinds { get; init; } = [];
    /// <summary>Under decals: x, y, z, index of the kind.</summary>
    public int[][] Blocks { get; init; } = [];
    /// <summary>The same for a few blocks from all over the ship.</summary>
    public int[][] Marks { get; init; } = [];
    /// <summary>Of all its blocks, see <see cref="ShipPlan"/>. Only in blueprints.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Fingerprint { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public byte[]? Sketch { get; init; }

    /// <summary>What was where, without entries that make no sense.</summary>
    public Dictionary<Cell, string> KindsUnderDecals() => Read(Blocks);
    public Dictionary<Cell, string> KindsOfMarks() => Read(Marks);

    private Dictionary<Cell, string> Read(int[][] list)
    {
        var kinds = new Dictionary<Cell, string>();
        foreach (int[] b in list ?? [])
            if (b is [int x, int y, int z, int k] && Kinds != null && k >= 0 && k < Kinds.Length && Kinds[k] != null)
                kinds[new(x, y, z)] = Kinds[k];
        return kinds;
    }

    public static SavedShip Of(string name, int count, IReadOnlyDictionary<Cell, string> underDecals, IReadOnlyDictionary<Cell, string> marks)
    {
        List<string> kinds = underDecals.Values.Concat(marks.Values).Distinct().Order(StringComparer.Ordinal).ToList();
        int[][] List(IReadOnlyDictionary<Cell, string> from) =>
            from.OrderBy(b => (b.Key.X, b.Key.Y, b.Key.Z)).Select(b => new[] { b.Key.X, b.Key.Y, b.Key.Z, kinds.BinarySearch(b.Value, StringComparer.Ordinal) }).ToArray();
        return new SavedShip { Name = name, BlockCount = count, Kinds = [.. kinds], Blocks = List(underDecals), Marks = List(marks) };
    }
}

/// <summary>A cell of a grid.</summary>
internal readonly record struct Cell(int X, int Y, int Z)
{
    /// <summary>The same in every run, and without order: the blocks with the lowest ones are spread over a ship and mostly stay the same while it is built on.</summary>
    public uint Scatter
    {
        get
        {
            uint h = (uint)X * 0x9E3779B1u ^ (uint)Y * 0x85EBCA77u ^ (uint)Z * 0xC2B2AE3Du;
            h = (h ^ h >> 15) * 0x2C1B3C6Du;
            h = (h ^ h >> 12) * 0x297A2D39u;
            return h ^ h >> 15;
        }
    }
}

/// <summary>A ship as it is now: only the cells that were asked for.</summary>
internal sealed record ShipNow(string Name, double[] Position, IReadOnlyDictionary<Cell, string> Kinds);

internal enum DecalFit
{
    /// <summary>It is on the ship already.</summary>
    Here,
    Fits,
    /// <summary>Some of its blocks are gone or others now.</summary>
    Partly,
    /// <summary>All of them.</summary>
    BlocksGone,
    ShipGone,
    /// <summary>The number belongs to another ship now.</summary>
    OtherShip,
    /// <summary>From a copy of the world, and too old to say what ship it was on.</summary>
    Unknown,
}

/// <param name="Gone">Which of its blocks are gone or others.</param>
/// <param name="At">Where the ship is that was compared: another one may have the same number.</param>
internal readonly record struct FitResult(DecalFit Fit, int[] Gone, double[]? At = null)
{
    public bool CanRecover => Fit is DecalFit.Fits or DecalFit.Partly;
}

/// <summary>Whether saved decals fit the ships that are there. No game types.</summary>
internal static class ShipCheck
{
    public const int MarkCount = 24;

    /// <summary>The cells to ask for.</summary>
    public static Dictionary<int, HashSet<Cell>> Wanted(IEnumerable<SavedWorld> worlds)
    {
        var wanted = new Dictionary<int, HashSet<Cell>>();
        foreach (SavedWorld world in worlds)
            foreach (var ship in world.Decals.GroupBy(d => d.Grid))
            {
                if (!wanted.TryGetValue(ship.Key, out var cells))
                    wanted.Add(ship.Key, cells = []);
                cells.UnionWith(ship.SelectMany(d => d.Blocks).Where(b => b.Length == 3).Select(b => new Cell(b[0], b[1], b[2])));
                if (world.Ships.GetValueOrDefault(ship.Key) is { } saved)
                    cells.UnionWith(saved.KindsOfMarks().Keys);
            }
        return wanted;
    }

    /// <param name="ships">All ships with a number: copies can share one.</param>
    /// <param name="here">The decals that are there already.</param>
    public static FitResult[] Judge(SavedWorld world, WorldRelation relation, ILookup<int, ShipNow> ships, IReadOnlyCollection<SavedDecal> here)
    {
        var judged = new Dictionary<int, (DecalFit? No, ShipNow? Ship, Dictionary<Cell, string>? Kinds)>();
        foreach (int grid in world.Decals.Select(d => d.Grid).Distinct())
        {
            SavedShip? saved = world.Ships.GetValueOrDefault(grid);
            List<ShipNow> candidates = ships[grid].ToList();
            if (candidates.Count == 0)
                judged[grid] = (DecalFit.ShipGone, null, null);
            else if (saved == null)
                judged[grid] = relation == WorldRelation.Same ? (null, Closest(candidates, world.Grids.GetValueOrDefault(grid)), null) : (DecalFit.Unknown, null, null);
            else
            {
                Dictionary<Cell, string> marks = saved.KindsOfMarks();
                List<ShipNow> same = candidates.Where(c => IsSame(marks, c)).ToList();
                judged[grid] = same.Count == 0 ? (DecalFit.OtherShip, null, null) : (null, Closest(same, world.Grids.GetValueOrDefault(grid)), saved.KindsUnderDecals());
            }
        }
        ILookup<(int, string), SavedDecal> present = here.ToLookup(d => (d.Grid, d.Asset));
        return world.Decals.Select(d =>
        {
            if (present[(d.Grid, d.Asset)].Any(h => IsSame(h, d)))
                return new FitResult(DecalFit.Here, []);
            var (no, ship, kinds) = judged[d.Grid];
            return no is { } reason ? new FitResult(reason, []) : Judge(d, ship!, kinds);
        }).ToArray();
    }

    private static FitResult Judge(SavedDecal decal, ShipNow ship, Dictionary<Cell, string>? before)
    {
        var gone = new List<int>();
        int there = 0;
        for (int i = 0; i < decal.Blocks.Length; i++)
        {
            if (decal.Gone.Contains(i) || decal.Blocks[i] is not [int x, int y, int z])
                continue;
            var cell = new Cell(x, y, z);
            if (ship.Kinds.TryGetValue(cell, out string? now) && (before == null || !before.TryGetValue(cell, out string? was) || was == now))
                there++;
            else
                gone.Add(i);
        }
        return new(there == 0 ? DecalFit.BlocksGone : gone.Count > 0 ? DecalFit.Partly : DecalFit.Fits, [.. gone], ship.Position);
    }

    /// <summary>At least half of what was remembered is still there. A ship that was rebuilt further than that counts as another one.</summary>
    private static bool IsSame(Dictionary<Cell, string> marks, ShipNow ship) =>
        marks.Count > 0 && marks.Count(m => ship.Kinds.TryGetValue(m.Key, out string? now) && now == m.Value) * 2 >= marks.Count;

    private static ShipNow Closest(List<ShipNow> ships, double[]? position) =>
        ships.Count == 1 || position is not { Length: 3 } ? ships[0]
            : ships.MinBy(s => s.Position.Zip(position, (a, b) => (a - b) * (a - b)).Sum())!;

    /// <summary>The same picture in the same place.</summary>
    public static bool IsSame(SavedDecal a, SavedDecal b) =>
        a.Grid == b.Grid && a.Asset == b.Asset && Near(a.Position, b.Position, 0.002f) && Near(a.Size, b.Size, 0.002f)
        && MathF.Abs(a.Orientation.Zip(b.Orientation, (x, y) => x * y).Sum()) > 0.9999f;

    private static bool Near(float[] a, float[] b, float by) => a.Zip(b, (x, y) => MathF.Abs(x - y)).All(d => d < by);
}
