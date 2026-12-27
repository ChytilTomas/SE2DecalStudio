using System.Numerics;
using System.Buffers.Binary;
using System.Security.Cryptography;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Advanced;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;

namespace SE2DecalStudio.Content;

/// <summary>A picture in memory: RGBA, 8 bits each, sRGB, alpha not multiplied into the colours. Never changed once made.</summary>
internal sealed class Raster
{
    /// <summary>
    /// Limits for every decal picture. The largest decal is 10 m: with this many pixels it is as sharp as a screen with 4K can show it from 3 m on. That is 256 MB in memory
    /// while something is made from it, and 101 MB on the graphics card, see <see cref="Dds"/>.
    /// </summary>
    public const int MaxSide = 8192, MaxPixels = 8192 * 8192;

    private readonly Lazy<string> _id;

    public int Width { get; }
    public int Height { get; }
    public byte[] Pixels { get; }
    /// <summary>Of the pixels, not of the file, so equal pictures from different files are the same.</summary>
    public string Id => _id.Value;

    public Raster(int width, int height, byte[] pixels)
    {
        if (width is < 1 or > MaxSide || height is < 1 or > MaxSide)
            throw new ArgumentException($"{width} x {height} is not a usable picture size");
        if (pixels.Length != width * height * 4)
            throw new ArgumentException("pixel data does not match the size");
        (Width, Height, Pixels) = (width, height, pixels);
        _id = new(Hash);
    }

    /// <summary>For a picture that is kept: a large one must have a size that can be compressed.</summary>
    public static bool IsUsable(int width, int height) =>
        width is >= 1 and <= MaxSide && height is >= 1 and <= MaxSide && ((long)width * height <= Dds.MaxExact || Dds.CanCompress(width, height));

    public bool Visible
    {
        get
        {
            for (int i = 3; i < Pixels.Length; i += 4)
                if (Pixels[i] > 0)
                    return true;
            return false;
        }
    }

    /// <summary>Where something can be seen, as a square of cells from the bottom left whose outer ones lie on the picture's edge, like a CoverageMap.</summary>
    public bool[] Ink(int side)
    {
        const int Points = 3;       // in each direction and cell
        var ink = new bool[side * side];
        for (int y = 0; y < side; y++)
            for (int x = 0; x < side; x++)
                for (int i = 0; i < Points * Points && !ink[y * side + x]; i++)
                {
                    int column = Texel(x, i % Points, Width), row = Height - 1 - Texel(y, i / Points, Height);
                    ink[y * side + x] = Pixels[(row * Width + column) * 4 + 3] > 40;
                }
        return ink;

        int Texel(int cell, int point, int size) => Math.Clamp((int)((cell + (point - 1f) / Points) / (side - 1) * size), 0, size - 1);
    }

    private string Hash()
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        Span<byte> size = stackalloc byte[8];
        BinaryPrimitives.WriteInt32LittleEndian(size, Width);
        BinaryPrimitives.WriteInt32LittleEndian(size[4..], Height);
        hash.AppendData(size);
        hash.AppendData(Pixels);
        return Convert.ToHexString(hash.GetHashAndReset(), 0, 16).ToLowerInvariant();
    }

    public byte[] ToPng() => PngFile.Of(this);

    /// <summary>The size itself, or the next larger one if it cannot be used.</summary>
    public static (int Width, int Height) SizeFor(int width, int height) => IsUsable(width, height) ? (width, height) : Dds.Compressible(width, height);

    /// <summary>With an empty edge if its size cannot be used otherwise.</summary>
    public static Raster From(Image<Rgba32> image)
    {
        var (width, height) = SizeFor(image.Width, image.Height);
        var pixels = new byte[width * height * 4];
        if ((width, height) == (image.Width, image.Height))
            image.CopyPixelDataTo(pixels);
        else
            for (int y = 0; y < image.Height; y++)
                System.Runtime.InteropServices.MemoryMarshal.AsBytes(image.DangerousGetPixelRowMemory(y).Span).CopyTo(pixels.AsSpan(((y + (height - image.Height) / 2) * width + (width - image.Width) / 2) * 4));
        return new Raster(width, height, pixels);
    }

    /// <summary>In red, at most this large: for a preview that cannot be placed.</summary>
    public Raster Red(int maxSide)
    {
        Raster small = Shrunk(maxSide, maxSide);
        var pixels = new byte[small.Pixels.Length];
        for (int i = 0; i < pixels.Length; i += 4)
        {
            int light = (small.Pixels[i] + small.Pixels[i + 1] + small.Pixels[i + 2]) / 3;
            pixels[i] = (byte)(155 + light * 100 / 255);
            pixels[i + 1] = pixels[i + 2] = (byte)(light / 5);
            pixels[i + 3] = small.Pixels[i + 3];
        }
        return new Raster(small.Width, small.Height, pixels);
    }

    /// <summary>A copy with the marked pixels made transparent.</summary>
    /// <param name="left">How much is left of each of the others, 0..255; null: all.</param>
    public Raster Cut(bool[] cut, byte[]? left = null)
    {
        var pixels = (byte[])Pixels.Clone();
        for (int i = 0; i < cut.Length; i++)
            if (cut[i])
                pixels[i * 4 + 3] = 0;
            else if (left != null)
                pixels[i * 4 + 3] = (byte)((pixels[i * 4 + 3] * left[i] + 127) / 255);
        return new Raster(Width, Height, pixels);
    }

    /// <summary>The picture as it lies in a box, transparent beside it.</summary>
    public Raster Skewed(PictureSkew skew)
    {
        var pixels = new byte[Pixels.Length];
        Crew.For(Height, row =>
        {
            for (int column = 0; column < Width; column++)
            {
                Vector2 p = skew.ToPicture(new((column + 0.5f) / Width - 0.5f, 0.5f - (row + 0.5f) / Height));
                Sample(Pixels, Width, Height, (p.X + 0.5f) * Width - 0.5f, (0.5f - p.Y) * Height - 0.5f, pixels.AsSpan((row * Width + column) * 4, 4));
            }
        });
        return new Raster(Width, Height, pixels);
    }

    /// <summary>What a picture shows between its pixels, from the 16 around (Catmull-Rom): sharper than a mix of four. Empty beside it.</summary>
    /// <param name="x">In pixels; whole numbers are their middles.</param>
    internal static void Sample(byte[] pixels, int width, int height, float x, float y, Span<byte> to)
    {
        int left = (int)MathF.Floor(x), top = (int)MathF.Floor(y);
        float alpha = 0f, r = 0f, g = 0f, b = 0f;
        if (left >= -2 && top >= -2 && left <= width && top <= height)
        {
            Span<float> across = stackalloc float[4], down = stackalloc float[4];
            Weights(x - left, across);
            Weights(y - top, down);
            for (int i = 0; i < 4; i++)
            {
                int sy = top - 1 + i;
                if (sy < 0 || sy >= height || down[i] == 0f)
                    continue;
                for (int j = 0; j < 4; j++)
                {
                    int sx = left - 1 + j;
                    if (sx < 0 || sx >= width)
                        continue;
                    int from = (sy * width + sx) * 4;
                    float weight = down[i] * across[j] * pixels[from + 3];
                    (alpha, r, g, b) = (alpha + weight, r + pixels[from] * weight, g + pixels[from + 1] * weight, b + pixels[from + 2] * weight);
                }
            }
        }
        if (alpha >= 0.5f)
            (to[0], to[1], to[2], to[3]) = (Byte(r / alpha), Byte(g / alpha), Byte(b / alpha), Byte(alpha));
        else
        {
            // Its colour still counts: the graphics card mixes it into the edge.
            int near = (Math.Clamp((int)MathF.Round(y), 0, height - 1) * width + Math.Clamp((int)MathF.Round(x), 0, width - 1)) * 4;
            pixels.AsSpan(near, 3).CopyTo(to);
            to[3] = 0;
        }

        static byte Byte(float value) => (byte)Math.Clamp(value + 0.5f, 0f, 255f);
        static void Weights(float t, Span<float> w)
        {
            w[0] = ((-0.5f * t + 1f) * t - 0.5f) * t;
            w[1] = (1.5f * t - 2.5f) * t * t + 1f;
            w[2] = ((-1.5f * t + 2f) * t + 0.5f) * t;
            w[3] = (0.5f * t - 0.5f) * t * t;
        }
    }

    /// <summary>
    /// In another size, as sharp as it can be: Lanczos over three pixels, in linear light, and what is transparent does not colour its surroundings. Several threads;
    /// each keeps only the few rows that it needs, so a large picture takes no memory but its own.
    /// </summary>
    public Raster Resized(int width, int height)
    {
        if ((width, height) == (Width, Height))
            return this;
        (int First, float[] Weights)[] columns = Kernel(Width, width), rows = Kernel(Height, height);
        var pixels = new byte[width * height * 4];
        int part = Math.Max(16, height / (Crew.Size * 8));
        Crew.For((height + part - 1) / part, n =>
        {
            int most = rows.Max(r => r.Weights.Length);
            var kept = new Vector4[most][];
            var of = new int[most];
            Array.Fill(of, -1);
            for (int i = 0; i < most; i++)
                kept[i] = new Vector4[width];
            var sum = new Vector4[width];
            for (int y = n * part; y < Math.Min((n + 1) * part, height); y++)
            {
                Array.Clear(sum);
                var (first, weights) = rows[y];
                for (int i = 0; i < weights.Length; i++)
                {
                    Vector4[] row = Row(first + i, kept, of);
                    var weight = new Vector4(weights[i]);
                    for (int x = 0; x < sum.Length; x++)
                        sum[x] += row[x] * weight;
                }
                Span<byte> to = pixels.AsSpan(y * width * 4, width * 4);
                for (int x = 0; x < sum.Length; x++)
                {
                    float alpha = sum[x].W;
                    if (alpha < 0.5f / 255f)
                        continue;
                    Vector4 colour = sum[x] / alpha;
                    (to[x * 4], to[x * 4 + 1], to[x * 4 + 2], to[x * 4 + 3]) = (Dds.FromLinearLight(colour.X), Dds.FromLinearLight(colour.Y), Dds.FromLinearLight(colour.Z), (byte)(Math.Min(alpha, 1f) * 255f + 0.5f));
                }
            }
        });
        return new Raster(width, height, pixels);

        // One row of this picture in the new width.
        Vector4[] Row(int y, Vector4[][] kept, int[] of)
        {
            int place = y % kept.Length;
            if (of[place] == y)
                return kept[place];
            of[place] = y;
            Vector4[] row = kept[place];
            ReadOnlySpan<byte> from = Pixels.AsSpan(y * Width * 4, Width * 4);
            var line = System.Buffers.ArrayPool<Vector4>.Shared.Rent(Width);
            for (int x = 0; x < Width; x++)
            {
                float alpha = from[x * 4 + 3] / 255f;
                line[x] = new Vector4(Dds.LinearLight(from[x * 4]) * alpha, Dds.LinearLight(from[x * 4 + 1]) * alpha, Dds.LinearLight(from[x * 4 + 2]) * alpha, alpha);
            }
            for (int x = 0; x < row.Length; x++)
            {
                var (first, weights) = columns[x];
                Vector4 value = default;
                for (int i = 0; i < weights.Length; i++)
                    value += line[first + i] * weights[i];
                row[x] = value;
            }
            System.Buffers.ArrayPool<Vector4>.Shared.Return(line);
            return row;
        }

        static (int, float[])[] Kernel(int from, int to)
        {
            double step = (double)from / to, wide = Math.Max(step, 1.0), reach = 3.0 * wide;
            return [.. Enumerable.Range(0, to).Select(i =>
            {
                double middle = (i + 0.5) * step - 0.5;
                int first = Math.Max((int)Math.Ceiling(middle - reach), 0), last = Math.Min((int)Math.Floor(middle + reach), from - 1);
                double[] weights = [.. Enumerable.Range(first, last - first + 1).Select(j => Lanczos((j - middle) / wide))];
                double all = weights.Sum();
                return (first, weights.Select(w => (float)(w / all)).ToArray());
            })];
        }

        static double Lanczos(double x) => x == 0 ? 1 : Math.Abs(x) >= 3 ? 0 : 3 * Math.Sin(Math.PI * x) * Math.Sin(Math.PI * x / 3) / (Math.PI * Math.PI * x * x);
    }

    internal static void Resize(Image<Rgba32> image, int width, int height) => image.Mutate(x => x.Resize(new ResizeOptions
    {
        Size = new Size(width, height), Mode = ResizeMode.Stretch, Sampler = KnownResamplers.Lanczos3, Compand = true, PremultiplyAlpha = true,
    }));

    /// <summary>In the same shape, no larger than this. The picture itself if it is small enough.</summary>
    public Raster Shrunk(int maxWidth, int maxHeight)
    {
        double scale = Math.Min((double)maxWidth / Width, (double)maxHeight / Height);
        if (scale >= 1.0)
            return this;
        using Image<Rgba32> image = Image.LoadPixelData<Rgba32>(Pixels, Width, Height);
        image.Mutate(x => x.Resize(new ResizeOptions
        {
            Size = new Size(Math.Max(1, (int)(Width * scale)), Math.Max(1, (int)(Height * scale))), Mode = ResizeMode.Stretch,
            Sampler = KnownResamplers.Box, PremultiplyAlpha = true,
        }));
        return From(image);
    }
}
