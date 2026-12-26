using System.Numerics;

namespace SE2DecalStudio;

/// <summary>
/// The places of a picture that must stay free, such as screens and lamps under it. Much finer than the cells that tell which block is where: on a large decal
/// one of those is as wide as a lamp, and what was left out around it could be seen. No game types, so it can be tested offline.
/// </summary>
/// <param name="side">Its cells along each side: a power of two from <see cref="Coarsest"/> to <see cref="Finest"/>.</param>
internal sealed class ClearArea(int side)
{
    public const int Coarsest = 256, Finest = 1024;
    private const float Fine = 0.005f;          // metres
    private const float Touch = 0.001f;         // cells: two that only touch do not share one

    private readonly int _words = IsSide(side) ? side / 64 : throw new ArgumentOutOfRangeException(nameof(side));
    private readonly ulong[] _bits = new ulong[side * (side / 64)];

    public int Side => side;
    public bool Any => _bits.AsSpan().ContainsAnyExcept(0ul);

    /// <summary>One with cells of about 5 mm, or as fine as they get.</summary>
    /// <param name="size">The longer side of the picture in metres.</param>
    public static ClearArea For(float size, int finest = Finest)
    {
        int side = Coarsest;
        while (side < finest && size / side > Fine)
            side *= 2;
        return new(side);
    }

    public static bool IsSide(int side) => side is >= Coarsest and <= Finest && BitOperations.IsPow2(side);

    /// <summary>One row, from the bottom of the picture up; the first cell is the lowest bit.</summary>
    public ReadOnlySpan<ulong> Row(int y) => _bits.AsSpan(y * _words, _words);

    /// <summary>Takes in every cell that a convex shape reaches. Also only a line or a point: a lamp smaller than a cell takes all of it.</summary>
    /// <param name="shape">In fractions of the picture, -0.5..0.5, y up.</param>
    public void Add(IReadOnlyList<Vector2> shape)
    {
        if (shape.Count == 0)
            return;
        Span<Vector2> at = shape.Count <= 16 ? stackalloc Vector2[shape.Count] : new Vector2[shape.Count];
        Vector2 min = new(float.PositiveInfinity), max = new(float.NegativeInfinity);
        for (int i = 0; i < at.Length; i++)
        {
            at[i] = (shape[i] + new Vector2(0.5f)) * side;
            (min, max) = (Vector2.Min(min, at[i]), Vector2.Max(max, at[i]));
        }
        if (!(max.X >= 0f && max.Y >= 0f && min.X <= side && min.Y <= side))
            return;
        var (bottom, top) = Cells(min.Y, max.Y);
        for (int y = bottom; y <= top; y++)
        {
            // How far it reaches to the left and to the right between the two edges of this row.
            float left = float.PositiveInfinity, right = float.NegativeInfinity;
            for (int i = 0; i < at.Length; i++)
            {
                (Vector2 a, Vector2 b) = (at[i], at[(i + 1) % at.Length]);
                if (a.Y > b.Y)
                    (a, b) = (b, a);
                if (b.Y < y || a.Y > y + 1)
                    continue;
                float from = a.Y >= y ? a.X : a.X + (b.X - a.X) * ((y - a.Y) / (b.Y - a.Y)), to = b.Y <= y + 1 ? b.X : a.X + (b.X - a.X) * ((y + 1 - a.Y) / (b.Y - a.Y));
                (left, right) = (MathF.Min(left, MathF.Min(from, to)), MathF.Max(right, MathF.Max(from, to)));
            }
            if (right < 0f || left > side || left > right)
                continue;
            var (first, last) = Cells(left, right);
            Mark(_bits.AsSpan(y * _words, _words), first, last);
        }

        (int, int) Cells(float from, float to)
        {
            int first = (int)Math.Clamp(MathF.Floor(from + Touch), 0f, side - 1), last = (int)Math.Clamp(MathF.Floor(to - Touch), 0f, side - 1);
            return (first, Math.Max(first, last));
        }
    }

    /// <summary>Sets the bits from the first to the last.</summary>
    public static void Mark(Span<ulong> row, int first, int last)
    {
        for (int word = first / 64; word <= last / 64; word++)
            row[word] |= Between(word, first, last);
    }

    /// <summary>Whether any of them is set.</summary>
    public static bool AnyOf(ReadOnlySpan<ulong> row, int first, int last)
    {
        for (int word = first / 64; word <= last / 64; word++)
            if ((row[word] & Between(word, first, last)) != 0)
                return true;
        return false;
    }

    private static ulong Between(int word, int first, int last) =>
        (word == first / 64 ? ulong.MaxValue << first % 64 : ulong.MaxValue) & (word == last / 64 ? ulong.MaxValue >> 63 - last % 64 : ulong.MaxValue);

    /// <summary>The cells that reach into a part of the picture's width or height.</summary>
    /// <param name="from">0..1</param>
    public static (int First, int Last) Reached(double from, double to, int side)
    {
        int first = Math.Clamp((int)Math.Floor(from * side + Touch), 0, side - 1);
        return (first, Math.Clamp((int)Math.Floor(to * side - Touch), first, side - 1));
    }

    /// <param name="x">-0.5..0.5, as y, which points up.</param>
    public bool At(float x, float y)
    {
        int cell = Cell(x);
        return (_bits[Cell(y) * _words + cell / 64] >> cell % 64 & 1) != 0;

        int Cell(float offset) => Math.Clamp((int)MathF.Floor((offset + 0.5f) * side), 0, side - 1);
    }

    /// <summary>Whether anything in a cell of a coverage map must stay free, and whether all of it must.</summary>
    public (bool Any, bool All) In(int x, int y, int cells)
    {
        var (left, right) = Reached((x - 0.5) / cells, (x + 0.5) / cells, side);
        var (bottom, top) = Reached((y - 0.5) / cells, (y + 0.5) / cells, side);
        bool any = false, all = true;
        for (int row = bottom; row <= top; row++)
            for (int word = left / 64; word <= right / 64; word++)
            {
                ulong wanted = Between(word, left, right), found = _bits[row * _words + word] & wanted;
                (any, all) = (any || found != 0, all && found == wanted);
            }
        return (any, all);
    }

    /// <summary>With cells twice as wide: each is free if any of the four was.</summary>
    public ClearArea Halved()
    {
        var half = new ClearArea(side / 2);
        for (int y = 0; y < side; y++)
            for (int word = 0; word < _words; word++)
            {
                ulong bits = _bits[y * _words + word];
                for (; bits != 0; bits &= bits - 1)
                {
                    int x = (word * 64 + BitOperations.TrailingZeroCount(bits)) / 2;
                    half._bits[y / 2 * half._words + x / 64] |= 1ul << x % 64;
                }
            }
        return half;
    }

    /// <summary>This one and another of the same side together.</summary>
    public ClearArea With(ClearArea other)
    {
        if (other.Side != side)
            throw new ArgumentException("cells of another size", nameof(other));
        var both = new ClearArea(side);
        for (int i = 0; i < _bits.Length; i++)
            both._bits[i] = _bits[i] | other._bits[i];
        return both;
    }

    /// <summary>With everything that is at most that many cells away, also across corners.</summary>
    public ClearArea Widened(int cells)
    {
        ClearArea from = this;
        for (int i = 0; i < cells; i++)
        {
            var wide = new ClearArea(side);
            for (int y = 0; y < side; y++)
                for (int word = 0; word < _words; word++)
                {
                    int at = y * _words + word;
                    ulong bits = from._bits[at], more = bits | bits << 1 | bits >> 1;
                    if (word > 0)
                        more |= from._bits[at - 1] >> 63;
                    if (word < _words - 1)
                        more |= from._bits[at + 1] << 63;
                    wide._bits[at] |= more;
                    if (y > 0)
                        wide._bits[at - _words] |= more;
                    if (y < side - 1)
                        wide._bits[at + _words] |= more;
                }
            from = wide;
        }
        return from;
    }

    /// <summary>Around all that is not in it, in fractions of the picture as in <see cref="At"/>: from left, bottom to right, top. All 0 if nothing is left.</summary>
    public (float X1, float Y1, float X2, float Y2) Rest()
    {
        int left = side, right = -1, bottom = side, top = -1;
        for (int y = 0; y < side; y++)
            for (int word = 0; word < _words; word++)
                if (~_bits[y * _words + word] is not 0 and var free)
                {
                    (left, right) = (Math.Min(left, word * 64 + BitOperations.TrailingZeroCount(free)), Math.Max(right, word * 64 + 63 - BitOperations.LeadingZeroCount(free)));
                    (bottom, top) = (Math.Min(bottom, y), y);
                }
        return right < 0 ? default : ((float)left / side - 0.5f, (float)bottom / side - 0.5f, (right + 1f) / side - 0.5f, (top + 1f) / side - 0.5f);
    }

    /// <summary>All but this.</summary>
    public ClearArea Inverted()
    {
        var rest = new ClearArea(side);
        for (int i = 0; i < _bits.Length; i++)
            rest._bits[i] = ~_bits[i];
        return rest;
    }

    public bool SameAs(ClearArea other) => side == other.Side && _bits.AsSpan().SequenceEqual(other._bits);

    public byte[] ToBytes()
    {
        var bytes = new byte[_bits.Length * 8];
        for (int i = 0; i < _bits.Length; i++)
            System.Buffers.Binary.BinaryPrimitives.WriteUInt64LittleEndian(bytes.AsSpan(i * 8), _bits[i]);
        return bytes;
    }

    /// <param name="bytes">As from <see cref="ToBytes"/>, of the same side.</param>
    public static ClearArea FromBytes(int side, byte[] bytes)
    {
        var area = new ClearArea(side);
        for (int i = 0; i < area._bits.Length; i++)
            area._bits[i] = System.Buffers.Binary.BinaryPrimitives.ReadUInt64LittleEndian(bytes.AsSpan(i * 8));
        return area;
    }

    /// <summary>From the cells of a coverage map, as the first saves with screens and lamps have them.</summary>
    /// <param name="cells">How many steps there are between the first and the last of them.</param>
    public static ClearArea FromCells(Func<int, int, bool> isClear, int cells)
    {
        var area = new ClearArea(Coarsest);
        for (int y = 0; y <= cells; y++)
            for (int x = 0; x <= cells; x++)
                if (isClear(x, y))
                {
                    var (left, right) = Reached((x - 0.5) / cells, (x + 0.5) / cells, Coarsest);
                    var (bottom, top) = Reached((y - 0.5) / cells, (y + 0.5) / cells, Coarsest);
                    for (int row = bottom; row <= top; row++)
                        Mark(area._bits.AsSpan(row * area._words, area._words), left, right);
                }
        return area;
    }
}
