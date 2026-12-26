using System.Runtime.CompilerServices;
using System.Buffers.Binary;
using System.Numerics;

namespace SE2DecalStudio.Content;

/// <summary>
/// The compressed format of the game's own textures: a quarter of the memory. Each 4 x 4 pixels become 16 bytes: two colours with their opacity and, for each pixel, one of
/// 16 steps between them ("mode 6"). Pixels that do not lie on one line between two colours, such as where three meet, get two such lines if nothing is transparent ("mode 1").
/// Pictures of a moderate size stay uncompressed, see <see cref="Dds"/>. Slow: never on the game's threads.
/// </summary>
internal static class Bc7
{
    private static readonly int[] Steps16 = [0, 4, 9, 13, 17, 21, 26, 30, 34, 38, 43, 47, 51, 55, 60, 64], Steps8 = [0, 9, 18, 27, 37, 46, 55, 64];
    private const float GoodEnough = 16 * 4 * 2f;       // squared difference of a block, about 1 for each number: nothing to gain

    /// <summary>One block.</summary>
    /// <param name="pixels">Of 16 pixels red, green, blue and opacity, 0..255.</param>
    /// <returns>The squared difference of all its numbers.</returns>
    [MethodImpl(Heavy.Work)]
    public static float Encode(ReadOnlySpan<Vector4> pixels, Span<byte> block)
    {
        bool same = true, opaque = true;
        for (int i = 0; i < 16; i++)
        {
            same &= pixels[i] == pixels[0];
            opaque &= pixels[i].W == 255f;
        }
        float off = Mode6(pixels, same, opaque, block);
        if (off <= GoodEnough || !opaque)
            return off;
        Span<byte> other = stackalloc byte[16];
        float divided = Mode1(pixels, off, other);
        if (divided >= off)
            return off;
        other.CopyTo(block);
        return divided;
    }

    // ---- One line for all 16 pixels, with opacity

    [MethodImpl(Heavy.Work)]
    private static float Mode6(ReadOnlySpan<Vector4> pixels, bool same, bool opaque, Span<byte> block)
    {
        Span<int> steps = stackalloc int[16], best = stackalloc int[16];
        (Vector4 a, Vector4 b) = same ? (pixels[0], pixels[0]) : Line(pixels, 0);
        (Vector4 bestA, Vector4 bestB, float least) = (default, default, float.MaxValue);
        for (int round = 0; round < 3; round++)
        {
            (a, b) = (To7(a, opaque), To7(b, opaque));
            float off = Steps(pixels, 0, a, b, Steps16, steps);
            if (off < least)
            {
                (bestA, bestB, least) = (a, b, off);
                steps.CopyTo(best);
            }
            else if (round > 0)
                break;
            if (off == 0f || same || !Refine(pixels, 0, steps, Steps16, ref a, ref b))
                break;
        }
        // The first pixel's step has one bit less: it must be one of the lower half.
        if (best[0] >= 8)
        {
            (bestA, bestB) = (bestB, bestA);
            for (int i = 0; i < 16; i++)
                best[i] = 15 - best[i];
        }
        var bits = new Bits();
        bits.Put(1 << 6, 7);
        for (int c = 0; c < 4; c++)
        {
            bits.Put((int)bestA[c] >> 1, 7);
            bits.Put((int)bestB[c] >> 1, 7);
        }
        bits.Put((int)bestA.X & 1, 1);
        bits.Put((int)bestB.X & 1, 1);
        for (int i = 0; i < 16; i++)
            bits.Put(best[i], i == 0 ? 3 : 4);
        bits.Write(block);
        return least;
    }

    /// <summary>The nearest colour whose four numbers are all odd or all even: that is how they are stored.</summary>
    [MethodImpl(Heavy.Work)]
    private static Vector4 To7(Vector4 color, bool opaque)
    {
        Vector4 odd = Vector4.Clamp(Round((color - Vector4.One) / 2f), Vector4.Zero, new(127f)) * 2f + Vector4.One;
        if (opaque)
            return odd;
        Vector4 even = Vector4.Clamp(Round(color / 2f), Vector4.Zero, new(127f)) * 2f;
        return Vector4.DistanceSquared(odd, color) < Vector4.DistanceSquared(even, color) ? odd : even;
    }

    private static Vector4 Round(Vector4 v) => new(MathF.Round(v.X), MathF.Round(v.Y), MathF.Round(v.Z), MathF.Round(v.W));

    // ---- Two lines, each for some of the pixels, without opacity

    [MethodImpl(Heavy.Work)]
    private static float Mode1(ReadOnlySpan<Vector4> pixels, float limit, Span<byte> block)
    {
        // Which division fits best, from how far the pixels are from the two lines before anything is rounded.
        Span<(float Off, int Shape)> found = stackalloc (float, int)[3];
        found.Fill((float.MaxValue, 0));
        for (int shape = 0; shape < 64; shape++)
        {
            int second = Shapes[shape];
            float off = Beside(pixels, ~second & 0xFFFF) + Beside(pixels, second);
            for (int i = 0; i < found.Length; i++)
                if (off < found[i].Off)
                {
                    for (int j = found.Length - 1; j > i; j--)
                        found[j] = found[j - 1];
                    found[i] = (off, shape);
                    break;
                }
        }
        Span<int> steps = stackalloc int[16], best = stackalloc int[16];
        Span<Vector4> ends = stackalloc Vector4[4], bestEnds = stackalloc Vector4[4];
        float least = limit;
        int bestShape = -1;
        foreach (var (rough, shape) in found)
        {
            if (rough >= least)
                continue;
            float sum = 0f;
            for (int half = 0; half < 2; half++)
            {
                int members = half == 0 ? ~Shapes[shape] & 0xFFFF : Shapes[shape];
                (Vector4 a, Vector4 b) = Line(pixels, members);
                float own = float.MaxValue;
                Span<int> tried = stackalloc int[16];
                for (int round = 0; round < 3; round++)
                {
                    (a, b) = To6(a, b);
                    float off = Steps(pixels, members, a, b, Steps8, tried);
                    if (off >= own)
                        break;
                    (own, ends[half * 2], ends[half * 2 + 1]) = (off, a, b);
                    for (int i = 0; i < 16; i++)
                        if ((members >> i & 1) != 0)
                            steps[i] = tried[i];
                    if (off == 0f || !Refine(pixels, members, tried, Steps8, ref a, ref b))
                        break;
                }
                sum += own;
            }
            if (sum >= least)
                continue;
            (least, bestShape) = (sum, shape);
            steps.CopyTo(best);
            ends.CopyTo(bestEnds);
        }
        if (bestShape < 0)
            return float.MaxValue;

        int anchor = Anchors[bestShape];
        for (int half = 0; half < 2; half++)
        {
            int first = half == 0 ? 0 : anchor;
            if (best[first] < 4)
                continue;
            (bestEnds[half * 2], bestEnds[half * 2 + 1]) = (bestEnds[half * 2 + 1], bestEnds[half * 2]);
            for (int i = 0; i < 16; i++)
                if ((Shapes[bestShape] >> i & 1) == half)
                    best[i] = 7 - best[i];
        }
        var bits = new Bits();
        bits.Put(1 << 1, 2);
        bits.Put(bestShape, 6);
        for (int c = 0; c < 3; c++)
            for (int i = 0; i < 4; i++)
                bits.Put((int)bestEnds[i][c] >> 2, 6);
        for (int half = 0; half < 2; half++)
            bits.Put((int)bestEnds[half * 2].X >> 1 & 1, 1);
        for (int i = 0; i < 16; i++)
            bits.Put(best[i], i == 0 || i == anchor ? 2 : 3);
        bits.Write(block);
        return least;
    }

    /// <summary>Six bits for each number and one that all six numbers of a line share; the eighth repeats the first.</summary>
    [MethodImpl(Heavy.Work)]
    private static (Vector4 A, Vector4 B) To6(Vector4 a, Vector4 b)
    {
        (Vector4 A, Vector4 B, float Off) best = (default, default, float.MaxValue);
        for (int shared = 0; shared < 2; shared++)
        {
            Vector4 x = With(a, shared), y = With(b, shared);
            float off = Vector4.DistanceSquared(x, a) + Vector4.DistanceSquared(y, b);
            if (off < best.Off)
                best = (x, y, off);
        }
        return (best.A, best.B);

        static Vector4 With(Vector4 color, int shared)
        {
            return new(One(color.X, shared), One(color.Y, shared), One(color.Z, shared), 255f);
            static float One(float value, int shared)
            {
                int bits = Math.Clamp((int)MathF.Round((value * 127f / 255f - shared) / 2f), 0, 63) << 1 | shared;
                return bits << 1 | bits >> 6;
            }
        }
    }

    // ---- For both. members: one bit for each pixel that counts; 0: all of them

    /// <summary>The ends of the line that lies best between the pixels.</summary>
    [MethodImpl(Heavy.Work)]
    private static (Vector4 A, Vector4 B) Line(ReadOnlySpan<Vector4> pixels, int members)
    {
        (Vector4 mean, Vector4 axis, _, _) = Axis(pixels, members);
        float min = float.MaxValue, max = float.MinValue;
        for (int i = 0; i < 16; i++)
        {
            if (members != 0 && (members >> i & 1) == 0)
                continue;
            float at = Vector4.Dot(pixels[i] - mean, axis);
            (min, max) = (MathF.Min(min, at), MathF.Max(max, at));
        }
        return (Vector4.Clamp(mean + axis * min, Vector4.Zero, new(255f)), Vector4.Clamp(mean + axis * max, Vector4.Zero, new(255f)));
    }

    /// <summary>What is left of the squared distances when every pixel is moved to the nearest point of the line.</summary>
    [MethodImpl(Heavy.Work)]
    private static float Beside(ReadOnlySpan<Vector4> pixels, int members)
    {
        (_, _, float all, float along) = Axis(pixels, members);
        return MathF.Max(all - along, 0f);
    }

    [MethodImpl(Heavy.Work)]
    private static (Vector4 Mean, Vector4 Axis, float All, float Along) Axis(ReadOnlySpan<Vector4> pixels, int members)
    {
        Vector4 mean = Vector4.Zero;
        int count = 0;
        for (int i = 0; i < 16; i++)
            if (members == 0 || (members >> i & 1) != 0)
            {
                mean += pixels[i];
                count++;
            }
        mean /= count;
        Vector4 x = Vector4.Zero, y = Vector4.Zero, z = Vector4.Zero, w = Vector4.Zero;
        for (int i = 0; i < 16; i++)
            if (members == 0 || (members >> i & 1) != 0)
            {
                Vector4 d = pixels[i] - mean;
                (x, y, z, w) = (x + d * d.X, y + d * d.Y, z + d * d.Z, w + d * d.W);
            }
        float all = x.X + y.Y + z.Z + w.W;
        if (all < 1e-3f)
            return (mean, Vector4.Zero, 0f, 0f);
        Vector4 axis = x.X >= y.Y && x.X >= z.Z && x.X >= w.W ? x : y.Y >= z.Z && y.Y >= w.W ? y : z.Z >= w.W ? z : w;
        float length = 0f;
        for (int i = 0; i < 4; i++)
        {
            axis /= axis.Length();
            axis = new(Vector4.Dot(x, axis), Vector4.Dot(y, axis), Vector4.Dot(z, axis), Vector4.Dot(w, axis));
            length = axis.Length();
            if (length < 1e-6f)
                return (mean, Vector4.Zero, all, 0f);
        }
        return (mean, axis / length, all, length);
    }

    /// <summary>For each pixel the step that is nearest to it.</summary>
    [MethodImpl(Heavy.Work)]
    private static float Steps(ReadOnlySpan<Vector4> pixels, int members, Vector4 a, Vector4 b, int[] weights, Span<int> steps)
    {
        Span<Vector4> palette = stackalloc Vector4[weights.Length];
        for (int i = 0; i < weights.Length; i++)
        {
            Vector4 v = (a * (64 - weights[i]) + b * weights[i] + new Vector4(32f)) / 64f;
            palette[i] = new((int)v.X, (int)v.Y, (int)v.Z, (int)v.W);
        }
        Vector4 along = b - a;
        float square = along.LengthSquared(), scale = square > 0f ? (weights.Length - 1) / square : 0f, sum = 0f;
        for (int i = 0; i < 16; i++)
        {
            if (members != 0 && (members >> i & 1) == 0)
                continue;
            int near = Math.Clamp((int)(Vector4.Dot(pixels[i] - a, along) * scale + 0.5f), 0, weights.Length - 1), step = near;
            float least = Vector4.DistanceSquared(pixels[i], palette[near]);
            for (int other = Math.Max(near - 1, 0); other <= Math.Min(near + 1, weights.Length - 1); other++)
                if (Vector4.DistanceSquared(pixels[i], palette[other]) is var off && off < least)
                    (least, step) = (off, other);
            steps[i] = step;
            sum += least;
        }
        return sum;
    }

    /// <summary>The two ends that fit best to steps that are given.</summary>
    [MethodImpl(Heavy.Work)]
    private static bool Refine(ReadOnlySpan<Vector4> pixels, int members, ReadOnlySpan<int> steps, int[] weights, ref Vector4 a, ref Vector4 b)
    {
        float aa = 0f, ab = 0f, bb = 0f;
        Vector4 pa = Vector4.Zero, pb = Vector4.Zero;
        for (int i = 0; i < 16; i++)
        {
            if (members != 0 && (members >> i & 1) == 0)
                continue;
            float t = weights[steps[i]] / 64f, s = 1f - t;
            (aa, ab, bb, pa, pb) = (aa + s * s, ab + s * t, bb + t * t, pa + pixels[i] * s, pb + pixels[i] * t);
        }
        float det = aa * bb - ab * ab;
        if (det < 1e-4f)
            return false;
        a = Vector4.Clamp((pa * bb - pb * ab) / det, Vector4.Zero, new(255f));
        b = Vector4.Clamp((pb * aa - pa * ab) / det, Vector4.Zero, new(255f));
        return true;
    }

    private struct Bits
    {
        private ulong _low, _high;
        private int _count;

        public void Put(int value, int bits)
        {
            if (_count < 64)
            {
                _low |= (ulong)(uint)value << _count;
                if (_count + bits > 64)
                    _high |= (ulong)(uint)value >> (64 - _count);
            }
            else
                _high |= (ulong)(uint)value << (_count - 64);
            _count += bits;
        }

        public readonly void Write(Span<byte> block)
        {
            BinaryPrimitives.WriteUInt64LittleEndian(block, _low);
            BinaryPrimitives.WriteUInt64LittleEndian(block[8..], _high);
        }
    }

    // How the format divides 16 pixels in two: a bit for each pixel that belongs to the second half, and the pixel of that half whose step has one bit less.
    internal static readonly int[] Shapes =
    [
        0xCCCC, 0x8888, 0xEEEE, 0xECC8, 0xC880, 0xFEEC, 0xFEC8, 0xEC80, 0xC800, 0xFFEC, 0xFE80, 0xE800, 0xFFE8, 0xFF00, 0xFFF0, 0xF000, 0xF710, 0x008E, 0x7100, 0x08CE, 0x008C, 0x7310,
        0x3100, 0x8CCE, 0x088C, 0x3110, 0x6666, 0x366C, 0x17E8, 0x0FF0, 0x718E, 0x399C, 0xAAAA, 0xF0F0, 0x5A5A, 0x33CC, 0x3C3C, 0x55AA, 0x9696, 0xA55A, 0x73CE, 0x13C8, 0x324C, 0x3BDC,
        0x6996, 0xC33C, 0x9966, 0x0660, 0x0272, 0x04E4, 0x4E40, 0x2720, 0xC936, 0x936C, 0x39C6, 0x639C, 0x9336, 0x9CC6, 0x817E, 0xE718, 0xCCF0, 0x0FCC, 0x7744, 0xEE22,
    ];
    internal static readonly int[] Anchors =
    [
        15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 2, 8, 2, 2, 8, 8, 15, 2, 8, 2, 2, 8, 8, 2, 2,
        15, 15, 6, 8, 2, 8, 15, 15, 2, 8, 2, 2, 2, 15, 15, 6, 6, 2, 6, 8, 15, 15, 2, 2, 15, 15, 15, 15, 15, 2, 2, 15,
    ];
}
