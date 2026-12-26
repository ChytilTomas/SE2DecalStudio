using System.Text.Json.Serialization;

namespace SE2DecalStudio.Content;

/// <summary>A decal that waits until its blocks are built, as it is saved.</summary>
/// <param name="Kinds">For each of its blocks which one it must be and how it is turned, see <see cref="ShipPlan.Kinds"/>. Null for those that do not count.</param>
internal sealed record PlannedDecal(SavedDecal Decal, string?[] Kinds)
{
    [JsonIgnore]
    public bool IsUsable => Decal is { IsUsable: true } && Kinds != null && Kinds.Length == Decal.Blocks.Length;
}

/// <summary>What waits at one hologram. Never changed once made.</summary>
/// <param name="Number">The game's own number of the hologram, from the same row as those of ships. It keeps it in the save.</param>
/// <param name="Ship">The ship that its blocks are built on. Null: there is none yet.</param>
/// <param name="Order">See <see cref="HologramPlan.Order"/>.</param>
internal sealed record HologramDecals(int Number, int? Ship, IReadOnlyList<PlannedDecal> Decals, IReadOnlyList<object> Order);

/// <summary>
/// Decals of a blueprint that is placed in survival: the game shows a hologram, and the player builds one block of it after the other. A decal shows once none of its blocks is still to be
/// built, on those that were: if the player takes some out of the hologram, it is cut there. Blocks have the same cells in the hologram and on the ship.
/// One hologram is always the same plan, also if the game's undo takes it away and brings it back with a new number.
/// </summary>
internal sealed class HologramPlan
{
    private enum State { Planned, Built, Gone }

    private sealed class Entry(SavedDecal decal, Dictionary<Cell, string> kinds)
    {
        public readonly SavedDecal Decal = decal;
        public readonly Dictionary<Cell, string> Kinds = kinds;
        public readonly Dictionary<Cell, State> Blocks = kinds.Keys.ToDictionary(c => c, _ => State.Planned);
        /// <summary>It is on the ship. From then on it is a decal like any other.</summary>
        public bool Shown;
        /// <summary>Built after that: the game's undo had brought them back into the hologram.</summary>
        public readonly HashSet<Cell> Late = [];

        public bool Any(State state) => Blocks.ContainsValue(state);
        public HashSet<Cell> Where(Func<State, bool> which) => Blocks.Where(b => which(b.Value)).Select(b => b.Key).ToHashSet();
    }

    private readonly List<Entry> _entries = [];
    private readonly Dictionary<string, byte[]> _pictures = [];
    private readonly List<object> _order = [];

    /// <summary>-1: not looked at yet.</summary>
    public int Number { get; set; } = -1;
    public int? Ship { get; set; }
    /// <summary>How often the ship was looked for and not found.</summary>
    public int Missed { get; set; }
    /// <summary>The marks of the decals that were on the ship before and of those that wait, as they lie on each other, the lowest first. Any other decal is newer.</summary>
    public IReadOnlyList<object> Order => _order;
    public IReadOnlyDictionary<string, byte[]> Pictures => _pictures;
    /// <summary>One of them could show if the player had not removed it.</summary>
    public bool Holds => _entries.Exists(e => !e.Shown && !e.Any(State.Planned) && e.Any(State.Built));

    /// <summary>More of them come. Each becomes a decal of its own.</summary>
    /// <param name="kindAt">Which block of the hologram is known by this cell, null if there is none.</param>
    /// <param name="below">The marks of the decals that are on the ship now, the lowest first.</param>
    /// <returns>How many wait.</returns>
    public int Add(ShipDecals decals, Func<Cell, string?> kindAt, IEnumerable<object> below)
    {
        LieBelow(below);
        int before = _entries.Count;
        foreach (SavedDecal decal in decals.For(Number))
        {
            var kinds = new Dictionary<Cell, string>();
            foreach (var (_, cell) in MovedDecals.Alive(decal))
                if (kindAt(cell) is { } kind)
                    kinds[cell] = kind;
            if (kinds.Count == 0 || !decals.Pictures.TryGetValue(decal.Asset, out byte[]? png) || decal.On(kinds.Keys.ToHashSet(), false) is not { } on)
                continue;
            _pictures[decal.Asset] = png;
            _entries.Add(new(on, kinds));
            _order.Add(on.Mark);
        }
        return _entries.Count - before;
    }

    private void LieBelow(IEnumerable<object> marks)
    {
        var known = new HashSet<object>(_order, ReferenceEqualityComparer.Instance);
        _order.AddRange(marks.Where(known.Add));
    }

    /// <summary>From a save. What was built meanwhile is found out by <see cref="Look"/>.</summary>
    public static HologramPlan From(HologramDecals saved, IReadOnlyDictionary<string, byte[]> pictures)
    {
        var plan = new HologramPlan { Number = saved.Number, Ship = saved.Ship };
        foreach (var (decal, kinds) in saved.Decals)
        {
            var known = new Dictionary<Cell, string>();
            foreach (var (i, cell) in MovedDecals.Alive(decal))
                if (kinds[i] is { } kind)
                    known[cell] = kind;
            if (known.Count == 0 || !pictures.TryGetValue(decal.Asset, out byte[]? png))
                continue;
            plan._pictures[decal.Asset] = png;
            plan._entries.Add(new(decal, known));
        }
        plan._order.AddRange(saved.Order);
        return plan;
    }

    /// <summary>The player has built this block of the hologram.</summary>
    public void Built(Cell cell, string kind, int ship)
    {
        Ship = ship;
        foreach (Entry entry in _entries)
            if (entry.Blocks.TryGetValue(cell, out State state) && state == State.Planned && entry.Kinds[cell] == kind)
            {
                entry.Blocks[cell] = State.Built;
                if (entry.Shown)
                    entry.Late.Add(cell);
            }
    }

    /// <summary>The game's undo has brought blocks back into the hologram.</summary>
    /// <param name="cells">Null: all that are in it.</param>
    public void Back(IReadOnlySet<Cell>? cells, Func<Cell, string?> kindAt)
    {
        foreach (Entry entry in _entries)
            foreach (Cell cell in entry.Where(s => s == State.Gone))
                if (cells?.Contains(cell) != false && kindAt(cell) == entry.Kinds[cell])
                    entry.Blocks[cell] = State.Planned;
    }

    /// <summary>Notes which blocks are not in the hologram any more without having been built.</summary>
    /// <param name="kindAt">Null: the hologram is gone.</param>
    /// <param name="onShip">Only right after loading: the plugin may have been off while some were built. The same block in the same place on the ship of this very hologram is that one.</param>
    public void Look(Func<Cell, string?>? kindAt, Func<Cell, string?>? onShip = null)
    {
        foreach (Entry entry in _entries)
            foreach (Cell cell in entry.Where(s => s == State.Planned))
                if (kindAt?.Invoke(cell) != entry.Kinds[cell])
                    entry.Blocks[cell] = onShip?.Invoke(cell) == entry.Kinds[cell] ? State.Built : State.Gone;
    }

    /// <summary>The decals that can show now, as something that happens to their ship. Null if there are none.</summary>
    /// <param name="onShip">Which block of the ship is known by this cell. One that was built can be gone again, or on a part that broke off.</param>
    /// <param name="unwanted">The player has removed it, although it does not show yet.</param>
    public DecalStep? Ready(Func<Cell, string?> onShip, Func<object, bool> unwanted)
    {
        if (Ship is not { } ship)
            return null;
        var (come, late) = (new List<SavedDecal>(), new List<PartOfDecal>());
        foreach (Entry entry in _entries)
        {
            if (entry.Shown ? entry.Late.Count == 0 : entry.Any(State.Planned) || !entry.Any(State.Built) || unwanted(entry.Decal.Mark))
                continue;
            foreach (Cell cell in entry.Where(s => s == State.Built))
                if (onShip(cell) != entry.Kinds[cell])
                    entry.Blocks[cell] = State.Gone;
            if (!entry.Shown)
            {
                if (entry.Decal.On(entry.Where(s => s == State.Built), false) is not { } decal)
                    continue;
                entry.Shown = true;
                come.Add(decal with { Grid = ship });
            }
            else
            {
                int[] blocks = MovedDecals.Alive(entry.Decal).Where(b => entry.Late.Contains(b.Cell) && entry.Blocks[b.Cell] == State.Built).Select(b => b.Index).ToArray();
                entry.Late.Clear();
                if (blocks.Length > 0)
                    late.Add(new(entry.Decal.Mark, entry.Decal.Blocks, blocks));
            }
        }
        return come.Count + late.Count == 0 ? null
            : new() { Come = come, Back = late, Order = _order.ToArray(), Pictures = come.Select(d => d.Asset).Distinct().ToDictionary(a => a, a => _pictures[a]), OntoOther = true };
    }

    /// <summary>For a copy of the hologram: what lies on the blocks that are still in it.</summary>
    public ShipDecals OnPlanned(Func<object, bool> unwanted) => ShipDecals.Of(_entries.Where(e => e.Any(State.Planned) && !unwanted(e.Decal.Mark)).Select(e => e.Decal.On(e.Where(s => s == State.Planned), true)).OfType<SavedDecal>(), _pictures);

    /// <summary>For a save. Null if nothing waits.</summary>
    public HologramDecals? ToSave()
    {
        var waiting = new List<PlannedDecal>();
        foreach (Entry entry in _entries.Where(e => !e.Shown))
            if (entry.Decal.On(entry.Where(s => s != State.Gone), false) is { } decal && (entry.Any(State.Planned) || entry.Any(State.Built)))
                waiting.Add(new(decal with { Grid = Number }, KindsOf(decal, entry.Kinds)));
        return waiting.Count == 0 ? null : new(Number, Ship, waiting, _order.ToArray());

        static string?[] KindsOf(SavedDecal decal, Dictionary<Cell, string> known)
        {
            var kinds = new string?[decal.Blocks.Length];
            foreach (var (i, cell) in MovedDecals.Alive(decal))
                kinds[i] = known.GetValueOrDefault(cell);
            return kinds;
        }
    }
}
