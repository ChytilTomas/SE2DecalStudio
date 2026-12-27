using System.Runtime.CompilerServices;
using System.Buffers;
using System.Buffers.Binary;
using System.Numerics;

namespace SE2DecalStudio.Content;

/// <summary>
/// Writes a picture as the texture file the renderer reads best. Unlike a PNG it holds smaller copies (mips), so a
/// decal does not shimmer from afar, and its colours are used as they are: the game multiplies a PNG's colours by
/// its alpha, which the decal shader does not expect, and soft edges turn dark. Up to <see cref="MaxExact"/> pixels are stored exactly, larger ones
/// compressed: they take less memory than one of that size and show four times as much or more. Slow: never on the game's threads.
/// </summary>
internal static class Dds
{
    /// <summary>Pixels up to which nothing is compressed: 22 MB on the graphics card. The largest there is takes 101 MB compressed, it would be 341.</summary>
    public const int MaxExact = 2048 * 2048;
    /// <summary>Sides of compressed pictures are multiples of this, so that the game can load them in three sizes at least.</summary>
    public const int Step = 16;

    private const int Header = 4 + 124 + 20;
    private static readonly float[] Linear = Enumerable.Range(0, 256).Select(i => ToLinear(i / 255f)).ToArray();
    private static readonly byte[] FromLinear = Enumerable.Range(0, 1 << 16).Select(i => ToByte(i / 65535f)).ToArray();

    /// <summary>
    /// Whether a picture of this size can be compressed. The game loads a texture from one of its smaller copies on, and in this format such a one must have sides that are
    /// multiples of 4. It asks for that only from the smallest one up, so there must be none that has it below one that does not.
    /// </summary>
    public static bool CanCompress(int width, int height)
    {
        if (width % Step != 0 || height % Step != 0)
            return false;
        for (bool all = true; Math.Max(width, height) > 32; (width, height) = (width / 2, height / 2))
        {
            bool four = width >= 4 && height >= 4 && width % 4 == 0 && height % 4 == 0;
            if (four && !all)
                return false;
            all = four;
        }
        return true;
    }

    /// <summary>The next size from this one up that can be compressed: for 19 of 20 sizes less than 32 pixels more, never 128.</summary>
    public static (int Width, int Height) Compressible(int width, int height)
    {
        (width, height) = ((width + Step - 1) / Step, (height + Step - 1) / Step);
        for (int more = 0; ; more++)
            for (int wider = 0; wider <= more; wider++)
                if ((width + wider) * Step is var w && (height + more - wider) * Step is var h && w <= Raster.MaxSide && h <= Raster.MaxSide && CanCompress(w, h))
                    return (w, h);
    }

    internal static float LinearLight(byte value) => Linear[value];
    internal static byte FromLinearLight(float value) => FromLinear[(int)(Math.Clamp(value, 0f, 1f) * 65535f + 0.5f)];

    /// <summary>Pixels.</summary>
    /// <remarks>
    /// The renderer repeats a picture, so the card mixes its outermost pixels with those of the opposite edge, and a line shows where only one of the two is empty. So every texture
    /// gets an empty border, and the box of the decal is made larger by as much. The picture itself keeps every pixel. This is enough for the first four copies; in smaller ones
    /// the border is less than a pixel, there <see cref="Row"/> helps.
    /// </remarks>
    public const int Border = 8;

    /// <summary>A decal this large on the screen, in pixels, may be gone.</summary>
    public const int Speck = 48;

    /// <summary>The size of the texture for a picture. More than the border, if it needs that, is at the right and at the bottom.</summary>
    /// <remarks>
    /// The further away a decal is, the smaller the step of its texture that the game loads. When it wants a smaller one than there is, it unloads the texture, and the decal is gone.
    /// Of a compressed texture it only takes steps whose sides are multiples of 4: a size that can just be compressed has three, and a decal of 2 m was gone from 23 m on. So the sides
    /// are such that there are steps down to a size where nobody misses it. The game goes by the shorter side of the texture and the longer one of the decal: when the last step is no longer
    /// enough, the longer side has as many pixels on the screen as the shorter one of the texture would have in the next step.
    /// </remarks>
    public static (int Width, int Height) Framed(int width, int height, bool compress)
    {
        (width, height) = (width + 2 * Border, height + 2 * Border);
        if (!compress)
            return (width, height);
        for (int steps = 3; ; steps++)
        {
            int unit = 4 << (steps - 1);
            var (wide, high) = ((width + unit - 1) / unit * unit, (height + unit - 1) / unit * unit);
            foreach (var (w, h) in new[] { (wide, high), (wide, high + unit), (wide + unit, high), (wide + unit, high + unit) })
                if (Math.Min(w, h) >> steps <= Speck && CanCompress(w, h))
                    return (w, h);
        }
    }

    /// <summary>What the texture covers, in fractions of a box that its picture fills.</summary>
    public static PictureArea Around(int width, int height, bool compress)
    {
        (int wide, int high) = Framed(width, height, compress);
        float left = -0.5f - (float)Border / width, top = 0.5f + (float)Border / height;
        return new(left, top - (float)high / height, left + (float)wide / width, top);
    }

    /// <summary>Whether the game loads more of it than its small copy (32 pixels) with every quality of textures: at the lowest it leaves out the two largest copies.</summary>
    public static bool Streams(int width, int height, bool compress)
    {
        (int wide, int high) = Framed(width, height, compress);
        return Math.Max(wide, high) >> 2 > 32;
    }

    /// <summary>Bytes on the graphics card.</summary>
    public static long Memory(int width, int height, bool compress) => (long)width * height * (compress ? 1 : 4) * 4 / 3;

    public static void Write(Stream output, Raster picture) => Write(output, picture, (long)picture.Width * picture.Height > MaxExact);

    /// <returns>The bytes on the graphics card.</returns>
    public static long Write(Stream output, Raster picture, bool compress)
    {
        List<(int Width, int Height, byte[] Pixels)> mips = Copies(picture, compress);
        var (width, height, _) = mips[0];
        var header = new byte[Header];
        Put(0, 0x20534444);                 // "DDS "
        Put(4, 124);
        Put(8, compress ? 0xA1007 : 0x2100F);       // caps, height, width, pitch or size, pixel format, mip count
        Put(12, height);
        Put(16, width);
        Put(20, compress ? width * height : width * 4);
        Put(24, 1);
        Put(28, mips.Count);
        Put(76, 32);
        Put(80, 0x4);                       // the format is in the second header
        Put(84, 0x30315844);                // "DX10"
        Put(108, 0x401008);                 // texture with mips
        Put(128, compress ? 99 : 29);       // BC7_UNORM_SRGB, R8G8B8A8_UNORM_SRGB
        Put(132, 3);                        // 2D
        Put(140, 1);                        // one texture
        output.Write(header);
        long bytes = 0;
        for (int level = 0; level < mips.Count; level++)
            bytes += compress ? Blocks(output, mips, level) : Rows(output, mips, level);
        return bytes;

        void Put(int offset, int value) => BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(offset), value);
    }

    private const int Together = 64;        // rows of pixels, or of blocks, that are made side by side and then written

    private static long Rows(Stream output, List<(int Width, int Height, byte[] Pixels)> mips, int level)
    {
        var (width, height, _) = mips[level];
        int row = width * 4;
        byte[] part = ArrayPool<byte>.Shared.Rent(row * Math.Min(Together, height));
        for (int y = 0; y < height; y += Together)
        {
            int rows = Math.Min(Together, height - y);
            For(rows, width * rows, i => Row(mips, level, y + i, part.AsSpan(i * row, row)));
            output.Write(part, 0, rows * row);
        }
        ArrayPool<byte>.Shared.Return(part);
        return (long)row * height;
    }

    private static long Blocks(Stream output, List<(int Width, int Height, byte[] Pixels)> mips, int level)
    {
        var (width, height, _) = mips[level];
        int across = (width + 3) / 4, down = (height + 3) / 4, row = across * 16;
        byte[] part = ArrayPool<byte>.Shared.Rent(row * Math.Min(Together, down));
        for (int y = 0; y < down; y += Together)
        {
            int rows = Math.Min(Together, down - y);
            For(rows, width * rows * 4, [MethodImpl(Heavy.Work)] (i) =>
            {
                byte[] four = ArrayPool<byte>.Shared.Rent(width * 16);
                for (int line = 0; line < 4; line++)
                    Row(mips, level, Math.Min((y + i) * 4 + line, height - 1), four.AsSpan(line * width * 4, width * 4));
                Span<Vector4> pixels = stackalloc Vector4[16];
                for (int x = 0; x < across; x++)
                {
                    for (int p = 0; p < 16; p++)
                    {
                        int from = (p / 4 * width + Math.Min(x * 4 + p % 4, width - 1)) * 4;
                        pixels[p] = new(four[from], four[from + 1], four[from + 2], four[from + 3]);
                    }
                    Bc7.Encode(pixels, part.AsSpan(i * row + x * 16, 16));
                }
                ArrayPool<byte>.Shared.Return(four);
            });
            output.Write(part, 0, rows * row);
        }
        ArrayPool<byte>.Shared.Return(part);
        return (long)row * down;
    }

    private static void For(int count, long pixels, Action<int> action)
    {
        if (pixels < 1 << 14)
            for (int i = 0; i < count; i++)
                action(i);
        else
            Crew.For(count, action);
    }

    private const int Narrow = 8;           // pixels; less is mostly edge

    /// <summary>A row of one copy. The card mixes neighbouring pixels, and a black but invisible one would darken the edge: these get the colour of what is near them.</summary>
    [MethodImpl(Heavy.Work)]
    private static void Row(List<(int Width, int Height, byte[] Pixels)> mips, int level, int y, Span<byte> row)
    {
        var (width, height, pixels) = mips[level];
        pixels.AsSpan(y * width * 4, width * 4).CopyTo(row);
        for (int x = 0; x < width; x++)
            if (row[x * 4 + 3] == 0)
                for (int smaller = level + 1; smaller < mips.Count; smaller++)
                {
                    var small = mips[smaller];
                    int by = smaller - level, from = (Math.Min(y >> by, small.Height - 1) * small.Width + Math.Min(x >> by, small.Width - 1)) * 4;
                    if (small.Pixels[from + 3] == 0 && smaller < mips.Count - 1)
                        continue;
                    small.Pixels.AsSpan(from, 3).CopyTo(row[(x * 4)..]);
                    break;
                }

        // See Border: in the copies that have less than a pixel of it, the outermost one is as empty as the opposite one.
        if (width >= Narrow)
        {
            byte left = row[3], right = row[width * 4 - 1];
            row[3] = row[width * 4 - 1] = Math.Min(left, right);
        }
        if (height >= Narrow && (y == 0 || y == height - 1))
        {
            ReadOnlySpan<byte> across = pixels.AsSpan((height - 1 - y) * width * 4, width * 4);
            for (int x = 0; x < width; x++)
                row[x * 4 + 3] = Math.Min(row[x * 4 + 3], across[x * 4 + 3]);
            if (width >= Narrow)
                row[3] = row[width * 4 - 1] = Math.Min(row[3], row[width * 4 - 1]);
        }
    }

    /// <summary>The picture and its smaller copies down to 1 x 1, as they are written.</summary>
    internal static List<(int Width, int Height, byte[] Pixels)> Mips(Raster picture, bool compress = false)
    {
        List<(int Width, int Height, byte[] Pixels)> mips = Copies(picture, compress);
        return mips.Select((m, level) =>
        {
            var pixels = new byte[m.Pixels.Length];
            for (int y = 0; y < m.Height; y++)
                Row(mips, level, y, pixels.AsSpan(y * m.Width * 4, m.Width * 4));
            return (m.Width, m.Height, pixels);
        }).ToList();
    }

    /// <summary>The first one is the picture itself with its border.</summary>
    private static List<(int Width, int Height, byte[] Pixels)> Copies(Raster picture, bool compress)
    {
        (int width, int height) = Framed(picture.Width, picture.Height, compress);
        var framed = new byte[width * height * 4];
        for (int y = 0; y < picture.Height; y++)
            picture.Pixels.AsSpan(y * picture.Width * 4, picture.Width * 4).CopyTo(framed.AsSpan(((y + Border) * width + Border) * 4));
        var mips = new List<(int Width, int Height, byte[] Pixels)> { (width, height, framed) };
        while (mips[^1].Width > 1 || mips[^1].Height > 1)
            mips.Add(Half(mips[^1]));
        return mips;
    }

    /// <summary>Averages light, not numbers, and lets a pixel count by its opacity.</summary>
    private static (int, int, byte[]) Half((int Width, int Height, byte[] Pixels) from)
    {
        int width = Math.Max(1, from.Width / 2), height = Math.Max(1, from.Height / 2);
        var pixels = new byte[width * height * 4];
        For(height, (long)width * height, [MethodImpl(Heavy.Work)] (y) =>
        {
            ReadOnlySpan<float> linear = Linear;
            ReadOnlySpan<byte> all = from.Pixels;
            // With an odd size the last row and column take in three.
            int y0 = Math.Min(y * 2, from.Height - 1), y1 = y == height - 1 ? from.Height - 1 : y * 2 + 1;
            for (int x = 0; x < width; x++)
            {
                int x0 = Math.Min(x * 2, from.Width - 1), x1 = x == width - 1 ? from.Width - 1 : x * 2 + 1;
                float r = 0, g = 0, b = 0, a = 0;
                int count = 0;
                for (int sy = y0; sy <= y1; sy++)
                    for (int sx = x0; sx <= x1; sx++, count++)
                    {
                        int i = (sy * from.Width + sx) * 4;
                        float alpha = all[i + 3];
                        r += linear[all[i]] * alpha;
                        g += linear[all[i + 1]] * alpha;
                        b += linear[all[i + 2]] * alpha;
                        a += alpha;
                    }
                int to = (y * width + x) * 4;
                if (a <= 0f)
                    continue;
                pixels[to] = FromLinear[(int)(r / a * 65535f + 0.5f)];
                pixels[to + 1] = FromLinear[(int)(g / a * 65535f + 0.5f)];
                pixels[to + 2] = FromLinear[(int)(b / a * 65535f + 0.5f)];
                pixels[to + 3] = (byte)Math.Clamp((int)(a / count + 0.5f), 1, 255);
            }
        });
        return (width, height, pixels);
    }

    private static float ToLinear(float c) => c <= 0.04045f ? c / 12.92f : MathF.Pow((c + 0.055f) / 1.055f, 2.4f);
    private static byte ToByte(float linear)
    {
        float c = linear <= 0.0031308f ? linear * 12.92f : 1.055f * MathF.Pow(linear, 1f / 2.4f) - 0.055f;
        return (byte)Math.Clamp((int)(c * 255f + 0.5f), 0, 255);
    }
}
