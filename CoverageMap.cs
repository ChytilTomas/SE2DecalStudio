using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Buffers.Binary;
using System.IO.Compression;

namespace SE2DecalStudio;

/// <summary>A rectangle of texels, from the top left.</summary>
internal readonly record struct Texels(int X, int Y, int Width, int Height);

/// <summary>The cut-away cells of a coverage map at one moment, for use on another thread.</summary>
/// <param name="strength">How much of the picture is left in each cell, 0..1; null: all.</param>
/// <param name="clear">What is cut away besides, much finer; null: nothing.</param>
internal sealed class CutMap(bool[] cells, int side, float[]? strength = null, ClearArea? clear = null)
{
    /// <summary>All that it consists of.</summary>
    public void AddTo(IncrementalHash sum)
    {
        sum.AppendData([(byte)(strength != null ? 1 : 0), (byte)(clear is { Any: true } ? 1 : 0)]);
        sum.AppendData(MemoryMarshal.AsBytes(cells.AsSpan()));
        if (strength != null)
            sum.AppendData(MemoryMarshal.AsBytes(strength.AsSpan()));
        for (int y = 0; clear is { Any: true } && y < clear.Side; y++)
            sum.AppendData(MemoryMarshal.AsBytes(clear.Row(y)));
    }

    /// <summary>For each texel, row by row from the top left, how much of it is left. Null: all.</summary>
    public byte[]? Faded(int width, int height) => Faded(width, height, new(0, 0, width, height));

    /// <param name="part">Only these texels of a picture of that size; can reach beyond it.</param>
    public byte[]? Faded(int width, int height, Texels part)
    {
        if (strength == null)
            return null;
        var left = new byte[part.Width * part.Height];
        for (int row = 0; row < part.Height; row++)
        {
            var (y, ty) = Between(0.5f - (row + part.Y + 0.5f) / height);
            for (int column = 0; column < part.Width; column++)
            {
                var (x, tx) = Between((column + part.X + 0.5f) / width - 0.5f);
                int i = y * side + x;
                left[row * part.Width + column] = (byte)(((strength[i] * (1f - tx) + strength[i + 1] * tx) * (1f - ty) + (strength[i + side] * (1f - tx) + strength[i + side + 1] * tx) * ty) * 255f + 0.5f);
            }
        }
        return left;
    }

    /// <summary>For each texel, row by row from the top left, whether it is cut away.</summary>
    /// <param name="smooth">Straight lines between cells instead of steps, for an edge that can be seen.</param>
    public bool[] Texels(int width, int height, bool smooth = false) => Texels(width, height, smooth, new(0, 0, width, height));

    /// <param name="part">Only these texels of a picture of that size; can reach beyond it.</param>
    public bool[] Texels(int width, int height, bool smooth, Texels part)
    {
        var cut = new bool[part.Width * part.Height];
        if (smooth)
        {
            for (int row = 0; row < part.Height; row++)
            {
                var (y, ty) = Between(0.5f - (row + part.Y + 0.5f) / height);
                for (int column = 0; column < part.Width; column++)
                {
                    var (x, tx) = Between((column + part.X + 0.5f) / width - 0.5f);
                    int i = y * side + x;
                    cut[row * part.Width + column] = (At(i) * (1f - tx) + At(i + 1) * tx) * (1f - ty) + (At(i + side) * (1f - tx) + At(i + side + 1) * tx) * ty > 0.5f;
                }
            }
            Clear();
            return cut;
        }
        for (int row = 0; row < part.Height; row++)
        {
            int y = Nearest(0.5f - (row + part.Y + 0.5f) / height, side) * side;
            for (int column = 0; column < part.Width; column++)
                cut[row * part.Width + column] = cells[y + Nearest((column + part.X + 0.5f) / width - 0.5f, side)];
        }
        Clear();
        return cut;

        // Every texel that reaches over it: a small picture must not miss a narrow lamp.
        void Clear()
        {
            if (clear is not { Any: true })
                return;
            var columns = new (int First, int Last)[part.Width];
            for (int column = 0; column < part.Width; column++)
                columns[column] = ClearArea.Reached((column + part.X) / (double)width, (column + part.X + 1.0) / width, clear.Side);
            var bits = new ulong[clear.Side / 64];
            for (int row = 0; row < part.Height; row++)
            {
                Array.Clear(bits);
                var (first, last) = ClearArea.Reached(1.0 - (row + part.Y + 1.0) / height, 1.0 - (row + part.Y) / (double)height, clear.Side);
                for (int y = first; y <= last; y++)
                    for (int word = 0; word < bits.Length; word++)
                        bits[word] |= clear.Row(y)[word];
                if (!bits.AsSpan().ContainsAnyExcept(0ul))
                    continue;
                for (int column = 0; column < part.Width; column++)
                    cut[row * part.Width + column] |= ClearArea.AnyOf(bits, columns[column].First, columns[column].Last);
            }
        }
    }

    /// <summary>Whether anything is left between two cells, both included, apart from what is cut away much finer. They can lie beyond the picture.</summary>
    public bool AnyLeft(int x1, int y1, int x2, int y2)
    {
        for (int y = Math.Max(y1, 0); y <= Math.Min(y2, side - 1); y++)
            for (int x = Math.Max(x1, 0); x <= Math.Min(x2, side - 1); x++)
                if (!cells[y * side + x])
                    return true;
        return false;
    }

    /// <summary>What is left, as few rectangles that touch without a gap, in whole pixels of a square picture from its top left.</summary>
    /// <param name="size">A multiple of twice the number of steps between cells and of the clear area's side, so that every edge is on a pixel.</param>
    /// <param name="finest">No edges closer than this part of the picture; then more is left out around what is clear.</param>
    /// <param name="most">The same if there would be more rectangles than this.</param>
    public List<(int X1, int Y1, int X2, int Y2)> Shown(int size, int finest = int.MaxValue, int most = int.MaxValue)
    {
        int halves = (side - 1) * 2;
        ClearArea? free = clear is { Any: true } ? clear : null;
        while (free != null && free.Side > finest && free.Side > ClearArea.Coarsest)
            free = free.Halved();
        int units = Math.Max(free?.Side ?? 0, halves);
        if (size % units != 0 || units % halves != 0)
            throw new ArgumentException("edges between pixels", nameof(size));
        int pixels = size / units, half = units / halves;
        ulong[] blocks = new ulong[(units + 63) / 64], row = new ulong[blocks.Length], before = new ulong[blocks.Length];
        var areas = new List<(int, int, int, int)>();
        var open = new Dictionary<(int From, int To), int>();       // the runs of the row below, and where each began
        for (int y = 0, of = -1; y <= units; y++)
        {
            if (y < units && (y / half + 1) / 2 is var cell && cell != of)
            {
                of = cell;
                Array.Clear(blocks);
                for (int x = 0; x < side; x++)
                    if (cells[cell * side + x])
                        ClearArea.Mark(blocks, Math.Max((x * 2 - 1) * half, 0), Math.Min((x * 2 + 1) * half, units) - 1);
            }
            blocks.CopyTo(row, 0);
            if (free != null && y < units)
                for (int word = 0; word < row.Length; word++)
                    row[word] |= free.Row(y)[word];
            if (y > 0 && y < units && row.AsSpan().SequenceEqual(before))
                continue;
            row.CopyTo(before, 0);
            var runs = new Dictionary<(int, int), int>();
            for (int x = y < units ? Next(0, false) : units, end; x < units; x = Next(end, false))
            {
                end = Next(x, true);
                runs.Add((x, end), open.Remove((x, end), out int since) ? since : y);
            }
            foreach (var ((from, to), since) in open)
                areas.Add((from * pixels, size - y * pixels, to * pixels, size - since * pixels));
            open = runs;
        }
        return areas.Count > most && free is { Side: > ClearArea.Coarsest } ? new CutMap(cells, side, null, free.Halved()).Shown(size, finest, most) : areas;

        // The next one that is cut away, or that is not.
        int Next(int from, bool cut)
        {
            for (int word = from / 64; word < row.Length; word++)
            {
                ulong bits = (cut ? row[word] : ~row[word]) & (word == from / 64 ? ulong.MaxValue << from % 64 : ulong.MaxValue);
                if (bits != 0)
                    return Math.Min(word * 64 + System.Numerics.BitOperations.TrailingZeroCount(bits), units);
            }
            return units;
        }
    }

    private float At(int cell) => cells[cell] ? 1f : 0f;

    private (int Cell, float Part) Between(float offset)
    {
        float at = Math.Clamp((offset + 0.5f) * (side - 1), 0f, side - 1.001f);
        return ((int)at, at - (int)at);
    }

    public static int Nearest(float offset, int side) => Math.Clamp((int)MathF.Round((offset + 0.5f) * (side - 1)), 0, side - 1);
}

/// <summary>
/// Which block each part of a decal lies on, so that the part on a removed block can be cut away instead
/// of landing on whatever was behind it. Coordinates are fractions of the decal, -0.5..0.5, x to the
/// decal's right and y up. A decal wrapped over edges consists of several patches, one per face: then each part also knows
/// its patch, and a block that carries two patches is listed twice. No game types, so it can be tested offline.
/// </summary>
internal sealed class CoverageMap<TBlock> where TBlock : class
{
    private const int Coarse = 16;              // cells between the first samples: 1/8 of the decal
    private const int Cells = 128;              // finest step: 8 mm on a 1 m decal
    public const int Side = Cells + 1;
    private const int Unknown = -2, None = -1;
    // Slightly inside the edge, so a neighbour that only touches it does not keep an invisible decal alive.
    private const float MaxOffset = 0.49f;

    private readonly int[] _cells = new int[Side * Side];
    private readonly List<TBlock?> _blocks = new();
    private readonly List<int> _patches = new();        // for each of the blocks
    private readonly HashSet<int> _gone = new();
    // For each patch the screens and lamps in its box, whichever patch shows there: every box paints on all that is in it, and one lamp often lies deeper than the surface around it.
    private readonly Dictionary<int, ClearArea> _clear = new();
    // The same for blocks that came later and carry nothing of the picture. Not saved: they can go again, and are found again after loading.
    private readonly Dictionary<int, (ClearArea Others, ClearArea Both, ClearArea? Gone, ClearArea? Hidden)> _others = new();
    private readonly Dictionary<int, float> _faded = new();     // blocks that are damaged or not finished, and how much is left on them
    private Func<float, float, (TBlock? Block, int Patch)> _blockAt;
    private readonly Stack<(int X, int Y, int Size)> _open = new();      // squares that are not measured yet
    private readonly bool[] _measured = new bool[Side * Side];      // not only filled in
    private readonly bool _exact;       // holes are measured as well: a mask must not show anything in them

    public int Samples { get; private set; }
    /// <summary>Of memory, about; for the log.</summary>
    public long Bytes => _cells.Length * sizeof(int) + _measured.Length + _clear.Values.Concat(_others.Values.Select(o => o.Both)).Sum(c => (long)c.Side * c.Side / 8);
    /// <summary>Every block it was placed on, by index. Null if it could not be found again after loading.</summary>
    public IReadOnlyList<TBlock?> AllBlocks => _blocks;
    /// <summary>The patch of each of these.</summary>
    public IReadOnlyList<int> Patches => _patches;
    /// <summary>The blocks that are still there.</summary>
    public IReadOnlyList<TBlock> Blocks => _blocks.Where((b, i) => b != null && !_gone.Contains(i)).Select(b => b!).Distinct().ToList();
    public IReadOnlyCollection<int> Gone => _gone;
    public bool HasCuts => _gone.Count > 0;
    /// <summary>Some patch must keep clear of a screen or a lamp.</summary>
    public bool HasClear => _clear.Count > 0;

    /// <param name="blockAt">The block the decal shows on at (x, y), or null. Only used in here.</param>
    public CoverageMap(Func<float, float, TBlock?> blockAt) : this((x, y) => (blockAt(x, y), 0)) { }

    /// <param name="blockAt">The block and the patch at (x, y).</param>
    /// <param name="known">Places where that is known already, so that nothing narrow is missed.</param>
    public CoverageMap(Func<float, float, (TBlock? Block, int Patch)> blockAt, IEnumerable<(float X, float Y, TBlock Block, int Patch)>? known = null)
        : this(blockAt, known, true)
    {
    }

    /// <summary>One that is measured little by little, see <see cref="Work"/>. Until that is done it must not be used.</summary>
    public static CoverageMap<TBlock> Begin(Func<float, float, (TBlock? Block, int Patch)> blockAt, IEnumerable<(float X, float Y, TBlock Block, int Patch)>? known = null) =>
        new(blockAt, known, false);

    private CoverageMap(Func<float, float, (TBlock? Block, int Patch)> blockAt, IEnumerable<(float X, float Y, TBlock Block, int Patch)>? known, bool atOnce)
    {
        _blockAt = blockAt;
        _exact = known != null;
        Array.Fill(_cells, Unknown);
        foreach (var (x, y, block, patch) in known ?? [])
            (_cells[Index(Nearest(x), Nearest(y))], _measured[Index(Nearest(x), Nearest(y))]) = (Register(block, patch), true);
        // The last one first: a stack.
        for (int y = Cells - Coarse; y >= 0; y -= Coarse)
            for (int x = Cells - Coarse; x >= 0; x -= Coarse)
                _open.Push((x, y, Coarse));
        if (atOnce)
            Work(static () => false);
    }

    /// <summary>The same parts under other names.</summary>
    /// <param name="names">For each of <see cref="AllBlocks"/> the block and the patch it is now.</param>
    /// <param name="boxes">For each further patch, after those there were: the one it is a piece of. It keeps clear of the same places.</param>
    public CoverageMap<TBlock> Renamed(IReadOnlyList<(TBlock? Block, int Patch)> names, int patches, IReadOnlyList<int> boxes) => new(this, names, patches, boxes);

    private CoverageMap(CoverageMap<TBlock> other, IReadOnlyList<(TBlock? Block, int Patch)> names, int patches, IReadOnlyList<int> boxes)
    {
        if (names.Count != other._blocks.Count || other._open.Count > 0)
            throw new InvalidOperationException("not measured yet, or not all blocks are named");
        _blockAt = static (_, _) => default;
        (_exact, Samples) = (other._exact, other.Samples);
        other._cells.CopyTo(_cells, 0);
        other._measured.CopyTo(_measured, 0);
        _blocks.AddRange(names.Select(n => n.Block));
        _patches.AddRange(names.Select(n => n.Patch));
        _gone.UnionWith(other._gone);
        foreach (var (patch, cells) in other._clear)
            _clear.Add(patch, cells);
        for (int i = 0; i < boxes.Count; i++)
            if (other._clear.TryGetValue(boxes[i], out ClearArea? same))
                _clear[patches + i] = same;
        foreach (var (block, strength) in other._faded)
            _faded.Add(block, strength);
    }

    /// <summary>Goes on measuring until all is done, then true, or until it is told to pause. The result does not depend on the pauses.</summary>
    public bool Work(Func<bool> pause)
    {
        while (_open.TryPop(out var square))
        {
            Fill(square.X, square.Y, square.Size);
            if (_open.Count > 0 && pause())
                return false;
        }
        _blockAt = static (_, _) => default;
        return true;
    }

    /// <summary>As it was saved.</summary>
    /// <param name="cells">What <see cref="SaveCells"/> returned.</param>
    /// <param name="gone">Indices of the blocks whose part is cut away.</param>
    /// <param name="patches">The patch of each block; null: there is only one.</param>
    /// <param name="clear">What <see cref="SaveClear"/> returned. Damaged ones are left out: then the decal only shows more.</param>
    /// <exception cref="InvalidDataException">The cells are damaged.</exception>
    public CoverageMap(string cells, IEnumerable<TBlock?> blocks, IEnumerable<int> gone, IEnumerable<int>? patches = null, IReadOnlyList<string?>? clear = null)
    {
        _blockAt = static (_, _) => default;
        _blocks.AddRange(blocks);
        _patches.AddRange(patches ?? _blocks.Select(_ => 0));
        if (_patches.Count != _blocks.Count)
            throw new InvalidDataException("damaged coverage");
        _gone.UnionWith(gone.Where(i => i >= 0 && i < _blocks.Count));
        for (int patch = 0; patch < clear?.Count; patch++)
            if (clear[patch] is { } packed && LoadClear(packed) is { } area)
                _clear.Add(patch, area);
        byte[] bytes = Unpack(cells, _cells.Length * 2) ?? throw new InvalidDataException("damaged coverage");
        for (int i = 0; i < _cells.Length; i++)
        {
            int block = BinaryPrimitives.ReadInt16LittleEndian(bytes.AsSpan(i * 2));
            _cells[i] = block >= 0 && block < _blocks.Count ? block : None;
        }
    }

    public string SaveCells()
    {
        var bytes = new byte[_cells.Length * 2];
        for (int i = 0; i < _cells.Length; i++)
            BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(i * 2), (short)Math.Max(_cells[i], None));
        return Pack(bytes);
    }

    /// <summary>For each of the first patches the places it keeps clear of, or null.</summary>
    public string?[]? SaveClear(int patches) => !HasClear ? null : Enumerable.Range(0, patches).Select(patch =>
        _clear.TryGetValue(patch, out ClearArea? area) ? $"{area.Side}:{Pack(area.ToBytes())}" : null).ToArray();

    private static ClearArea? LoadClear(string saved)
    {
        if (saved.Split(':') is [var side, var packed])
            return int.TryParse(side, out int cells) && ClearArea.IsSide(cells) && Unpack(packed, cells * cells / 8) is { } area ? ClearArea.FromBytes(cells, area) : null;
        // From before they were finer: one bit for each cell of the map.
        return Unpack(saved, (Side * Side + 7) / 8) is { } bits ? ClearArea.FromCells((x, y) => (bits[Index(x, y) / 8] >> Index(x, y) % 8 & 1) != 0, Cells) : null;
    }

    private static byte[]? Unpack(string packed, int length)
    {
        var bytes = new byte[length];
        try
        {
            using var inflate = new DeflateStream(new MemoryStream(Convert.FromBase64String(packed)), CompressionMode.Decompress);
            inflate.ReadExactly(bytes);
            return bytes;
        }
        catch (Exception ex) when (ex is FormatException or EndOfStreamException or InvalidDataException) { return null; }
    }

    private static string Pack(byte[] bytes)
    {
        using var output = new MemoryStream();
        using (var deflate = new DeflateStream(output, CompressionLevel.Optimal))
            deflate.Write(bytes);
        return Convert.ToBase64String(output.ToArray());
    }

    /// <summary>This patch must not show on a shape, also where it is not the one that is said to show.</summary>
    /// <param name="shape">See <see cref="ClearArea.Add"/>.</param>
    /// <param name="size">The longer side of the picture in metres.</param>
    public void KeepClear(int patch, IReadOnlyList<System.Numerics.Vector2> shape, float size)
    {
        bool known = _clear.TryGetValue(patch, out ClearArea? area);
        area ??= ClearArea.For(size);
        area.Add(shape);
        if (!known && area.Any)
            _clear.Add(patch, area);
    }

    public bool HasClearIn(int patch) => _clear.ContainsKey(patch);

    /// <summary>A patch must not show there now, because other blocks came in front of it or beside it. False if nothing changes.</summary>
    /// <param name="area">With <see cref="FineIn"/> cells along each side; null: nothing any more.</param>
    /// <param name="gone">The part of it where nothing of the decal shows; in the rest another box shows it. See <see cref="DepthSearch"/>.</param>
    public bool SetOthers(int patch, ClearArea? area, ClearArea? gone)
    {
        if (area is not { Any: true })
            return _others.Remove(patch);
        if (_others.TryGetValue(patch, out var known) && known.Others.SameAs(area) && (known.Gone == null ? gone == null : gone != null && known.Gone.SameAs(gone)))
            return false;
        _others[patch] = (area, With(patch, area), gone, gone == null ? _clear.GetValueOrDefault(patch) : With(patch, gone));
        return true;
    }

    /// <summary>With the screens and lamps.</summary>
    private ClearArea With(int patch, ClearArea area) => _clear.TryGetValue(patch, out ClearArea? own) ? own.With(area) : area;

    public bool HasOthersIn(int patch) => _others.ContainsKey(patch);
    public (ClearArea Area, ClearArea? Gone)? OthersIn(int patch) => _others.TryGetValue(patch, out var others) ? (others.Others, others.Gone) : null;

    /// <summary>How fine the places are that a patch keeps clear of.</summary>
    /// <param name="size">The longer side of the picture in metres.</param>
    public int FineIn(int patch, float size) => _clear.TryGetValue(patch, out ClearArea? own) ? own.Side : ClearArea.For(size).Side;

    /// <summary>Whether a patch has anything to show in a part of the picture, whatever lies on it now.</summary>
    public Func<float, float, float, float, bool> Shown(int patch, bool masked)
    {
        CutMap cuts = Cuts(patch, masked);
        return (x1, y1, x2, y2) => cuts.AnyLeft(Nearest(x1) - 1, Nearest(y1) - 1, Nearest(x2) + 1, Nearest(y2) + 1);
    }

    /// <summary>All that a patch keeps clear of, without what is shown there in another way.</summary>
    private ClearArea? Free(int patch) => _others.TryGetValue(patch, out var others) ? others.Hidden : _clear.GetValueOrDefault(patch);
    /// <summary>Whether the patch that shows in a cell keeps clear of something there, and whether of all of it.</summary>
    private (bool Any, bool All) ClearIn(int cell) => _cells[cell] is >= 0 and var i && Free(_patches[i]) is { } area ? area.In(cell % Side, cell / Side, Cells) : default;

    /// <summary>The block is gone: its part no longer shows. False if the decal was not on it.</summary>
    public bool Remove(TBlock block)
    {
        bool removed = false;
        for (int i = 0; i < _blocks.Count; i++)
            if (ReferenceEquals(_blocks[i], block))
                removed |= _gone.Add(i);
        return removed;
    }

    /// <summary>The block is damaged, or repaired. False if nothing changes.</summary>
    /// <param name="strength">How much of the picture is left on it, 0..1.</param>
    public bool Fade(TBlock block, float strength)
    {
        bool changed = false;
        for (int i = 0; i < _blocks.Count; i++)
        {
            if (!ReferenceEquals(_blocks[i], block) || _faded.GetValueOrDefault(i, 1f) == strength)
                continue;
            changed = true;
            if (strength >= 1f)
                _faded.Remove(i);
            else
                _faded[i] = strength;
        }
        return changed;
    }

    /// <summary>Whether a block under this patch is damaged or not finished.</summary>
    public bool IsFadedIn(int patch) => _faded.Keys.Any(i => _patches[i] == patch && !_gone.Contains(i));

    /// <summary>The patches that have a part on this block, whether it is still there or not.</summary>
    public IEnumerable<int> PatchesOn(TBlock block) => _patches.Where((_, i) => ReferenceEquals(_blocks[i], block));

    /// <summary>The same parts on the same blocks.</summary>
    public bool SameAs(CoverageMap<TBlock> other) =>
        _cells.AsSpan().SequenceEqual(other._cells) && _patches.SequenceEqual(other._patches) && _gone.SetEquals(other._gone)
        && _clear.Count == other._clear.Count && _clear.All(c => other._clear.TryGetValue(c.Key, out ClearArea? area) && area.SameAs(c.Value))
        && _blocks.Count == other._blocks.Count && !_blocks.Where((b, i) => !ReferenceEquals(b, other._blocks[i])).Any();

    /// <summary>The same blocks under the same patches, though the edges between them may have been measured a little differently.</summary>
    public bool OnSameBlocks(CoverageMap<TBlock> other)
    {
        return _blocks.Count == other._blocks.Count && _blocks.Select((b, i) => (b, i)).All(x => other.Has(x.b, _patches[x.i]));
    }

    private bool Has(TBlock? block, int patch) => _blocks.Where((b, i) => ReferenceEquals(b, block) && _patches[i] == patch).Any();

    /// <summary>Where (x, y) is in a square of <see cref="Side"/> cells such as Raster.Ink.</summary>
    public static int CellAt(float x, float y) => Index(Nearest(x), Nearest(y));

    /// <summary>The patch at (x, y), or -1.</summary>
    public int PatchAt(float x, float y) => _cells[Index(Nearest(x), Nearest(y))] is >= 0 and var i ? _patches[i] : -1;

    /// <summary>One point for each block and patch, away from the edges of its part if it has such a point. Only for one that was measured, not loaded.</summary>
    public IEnumerable<(float X, float Y, TBlock? Block, int Patch)> Examples()
    {
        var cell = new int[_blocks.Count];
        var inside = new bool[_blocks.Count];
        Array.Fill(cell, None);
        for (int y = 0; y < Side; y++)
            for (int x = 0; x < Side; x++)
            {
                int at = Index(x, y), i = _cells[at];
                if (i < 0 || inside[i] || !_measured[at])
                    continue;
                cell[i] = at;
                inside[i] = x > 0 && y > 0 && x < Cells && y < Cells && _cells[at - 1] == i && _cells[at + 1] == i && _cells[at - Side] == i && _cells[at + Side] == i;
            }
        for (int i = 0; i < cell.Length; i++)
            if (cell[i] != None)
                yield return (Offset(cell[i] % Side), Offset(cell[i] / Side), _blocks[i], _patches[i]);
    }

    /// <summary>Whether this patch still shows on any block.</summary>
    public bool IsAlive(int patch) => _patches.Where((p, i) => p == patch && !_gone.Contains(i)).Any();

    /// <summary>Whether anything of the decal shows: not if there are only screens and lamps under it.</summary>
    public bool ShowsAnything() => Enumerable.Range(0, _cells.Length).Any(cell => _cells[cell] >= 0 && !IsGone(cell) && !ClearIn(cell).All);

    /// <summary>Whether a block under this patch is gone.</summary>
    public bool HasCutsIn(int patch) => _gone.Any(i => _patches[i] == patch);

    /// <summary>Nothing can be seen there: the block is gone or bare.</summary>
    public bool IsHidden(float x, float y) => IsCut(x, y) || IsBare(Index(Nearest(x), Nearest(y)));
    private bool IsBare(int cell) => _faded.TryGetValue(_cells[cell], out float left) && left <= 0f;

    public bool IsCut(float x, float y) => Index(Nearest(x), Nearest(y)) is var cell && (IsGone(cell) || _cells[cell] is >= 0 and var i && Free(_patches[i]) is { } area && area.At(x, y));
    private bool IsGone(int cell) => _gone.Contains(_cells[cell]);

    /// <summary>Everything that still shows, as few rectangles, each on one patch.</summary>
    /// <param name="ink">Only where the picture has something, see Raster.Ink; null: everywhere.</param>
    public List<(int Patch, float X1, float Y1, float X2, float Y2)> Areas(bool[]? ink = null)
    {
        var areas = new List<(int, float, float, float, float)>();
        var open = new Dictionary<(int Patch, int From, int To), int>();       // the runs of the row below, and where each began
        for (int y = 0; y <= Side; y++)
        {
            var row = new Dictionary<(int, int, int), int>();
            for (int x = 0, next; y < Side && x < Side; x = next)
            {
                int patch = Shows(x, y);
                for (next = x + 1; next < Side && Shows(next, y) == patch; next++) { }
                if (patch != None)
                    row.Add((patch, x, next), open.Remove((patch, x, next), out int since) ? since : y);
            }
            foreach (var ((patch, from, to), since) in open)
                areas.Add((patch, Edge(from), Edge(since), Edge(to), Edge(y)));
            open = row;
        }
        return areas;

        int Shows(int x, int y) => Index(x, y) is var cell && _cells[cell] is >= 0 and var i && !IsGone(cell) && !IsBare(cell) && !ClearIn(cell).Any && ink?[cell] != false ? _patches[i] : None;
        static float Edge(int cell) => Math.Clamp((cell - 0.5f) / Cells - 0.5f, -0.5f, 0.5f);
    }

    /// <summary>For each of the first patches what a mask of it can show at the most, whatever happens to its blocks: from left, bottom to right, top. All 0 if nothing.</summary>
    public (float X1, float Y1, float X2, float Y2)[] Extents(int patches)
    {
        if (_extents?.Length == patches)
            return _extents;
        var most = new (int X1, int Y1, int X2, int Y2)?[patches];
        for (int y = 0; y < Side; y++)
            for (int x = 0; x < Side; x++)
                if (_cells[Index(x, y)] is >= 0 and var block && _patches[block] is var patch && patch < patches)
                    most[patch] = most[patch] is var (x1, y1, x2, y2) ? (Math.Min(x1, x), y1, Math.Max(x2, x), y) : (x, y, x, y);
        // A mask shows one cell more, and its edge lies between that and the next.
        return _extents = Array.ConvertAll(most, m => m is var (x1, y1, x2, y2) ? (Edge(x1 - 2), Edge(y1 - 2), Edge(x2 + 2), Edge(y2 + 2)) : default);
        static float Edge(int cell) => Math.Clamp((float)cell / Cells - 0.5f, -0.5f, 0.5f);
    }

    private (float, float, float, float)[]? _extents;

    public CutMap Cuts() => new(Enumerable.Range(0, _cells.Length).Select(IsGone).ToArray(), Side);

    private float[]? Strengths(int patch)
    {
        if (!IsFadedIn(patch))
            return null;
        var strength = new float[_cells.Length];
        for (int y = 0; y < Side; y++)
            for (int x = 0; x < Side; x++)
            {
                int i = Index(x, y);
                if (Of(i) is { } own)
                {
                    strength[i] = own;
                    continue;
                }
                // Beside its part as in it: a mask shows one cell more, and its edge lies between two cells.
                float most = -1f;
                for (int ny = Math.Max(y - 2, 0); ny <= Math.Min(y + 2, Cells); ny++)
                    for (int nx = Math.Max(x - 2, 0); nx <= Math.Min(x + 2, Cells); nx++)
                        most = MathF.Max(most, Of(Index(nx, ny)) ?? -1f);
                strength[i] = most < 0f ? 1f : most;
            }
        return strength;

        float? Of(int cell) => _cells[cell] is >= 0 and var block && _patches[block] == patch && !IsGone(cell) ? _faded.GetValueOrDefault(block, 1f) : null;
    }

    /// <summary>What must not show of one patch: its part on removed blocks, every screen and lamp and, if masked, everything that belongs to others. And how much is left on damaged ones.</summary>
    /// <param name="keep">For a slice of it, see <see cref="Slice"/>: what that keeps clear of.</param>
    public CutMap Cuts(int patch, bool masked, ClearArea? keep = null)
    {
        float[]? strength = Strengths(patch);
        ClearArea? clear = keep != null ? With(patch, keep) : _others.TryGetValue(patch, out var others) ? others.Both : _clear.GetValueOrDefault(patch);
        var cut = new bool[_cells.Length];
        Span<bool> own = new bool[_blocks.Count], gone = new bool[_blocks.Count];
        for (int b = 0; b < own.Length; b++)
            (own[b], gone[b]) = (_patches[b] == patch, _gone.Contains(b));
        if (masked)
            Array.Fill(cut, true);
        for (int y = 0; y < Side; y++)
            for (int x = 0; x < Side; x++)
            {
                if (_cells[Index(x, y)] is not (>= 0 and var b) || !own[b])
                    continue;
                if (!masked)
                    cut[Index(x, y)] = gone[b];
                else if (!gone[b])
                    // One cell further than its own part: at an edge both patches must meet for sure.
                    for (int ny = Math.Max(y - 1, 0); ny <= Math.Min(y + 1, Cells); ny++)
                        for (int nx = Math.Max(x - 1, 0); nx <= Math.Min(x + 1, Cells); nx++)
                            if (_cells[Index(nx, ny)] is not (>= 0 and var n) || !own[n] || !gone[n])
                                cut[Index(nx, ny)] = false;
            }
        return new(cut, Side, strength, clear);
    }

    public bool[] CutTexels(int width, int height) => Cuts().Texels(width, height);

    /// <summary>Samples the corners of a square and splits it only where they lie on different blocks.</summary>
    private void Fill(int x, int y, int size)
    {
        Span<int> corners = [Sample(x, y), Sample(x + size, y), Sample(x, y + size), Sample(x + size, y + size)];
        int owner = None;
        bool mixed = false;
        foreach (int corner in corners)
        {
            mixed |= owner != None && corner != None && corner != owner;
            owner = Math.Max(owner, corner);
        }
        for (int cy = y; cy <= y + size && !mixed && _exact; cy++)
            for (int cx = x; cx <= x + size; cx++)
                mixed |= _cells[Index(cx, cy)] is not Unknown and var cell && cell != owner;
        if (mixed)
        {
            if (size == 1)
                return;
            int half = size / 2;
            _open.Push((x + half, y + half, half));
            _open.Push((x, y + half, half));
            _open.Push((x + half, y, half));
            _open.Push((x, y, half));
            return;
        }
        // Holes, and seams a ray slips through, count as part of the block next to them.
        for (int cy = y; cy <= y + size; cy++)
            for (int cx = x; cx <= x + size; cx++)
                if (_cells[Index(cx, cy)] < 0)
                    _cells[Index(cx, cy)] = owner;
    }

    private int Sample(int x, int y)
    {
        ref int cell = ref _cells[Index(x, y)];
        if (cell != Unknown)
            return cell;
        Samples++;
        _measured[Index(x, y)] = true;
        var (block, patch) = _blockAt(Offset(x), Offset(y));
        if (block == null)
            return cell = None;
        return cell = Register(block, patch);
    }

    private int Register(TBlock block, int patch)
    {
        int index = 0;
        while (index < _blocks.Count && !(ReferenceEquals(_blocks[index], block) && _patches[index] == patch))
            index++;
        if (index == _blocks.Count)
        {
            _blocks.Add(block);
            _patches.Add(patch);
        }
        return index;
    }

    private static int Index(int x, int y) => y * Side + x;
    private static int Nearest(float offset) => CutMap.Nearest(offset, Side);
    private static float Offset(int cell) => Math.Clamp((float)cell / Cells - 0.5f, -MaxOffset, MaxOffset);
}
