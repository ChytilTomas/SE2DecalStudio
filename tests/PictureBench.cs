using System.Diagnostics;
using System.Globalization;
using SE2DecalStudio;
using SE2DecalStudio.Content;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

/// <summary>
/// Measures, does not check: "OfflineTests bench-pictures", "bench-wrapped", "bench-text". The same drawings in every run, so that two versions can be compared.
/// Speed is that of this computer; everything else is not. How a decal looks in the game cannot be measured here.
/// </summary>
internal static partial class PictureBench
{
    /// <summary>The six kinds of picture that Phase 8 compares, drawn at any size.</summary>
    public static readonly (string Name, Func<int, byte[]> Draw)[] Kinds =
    [
        ("A photograph", s => Paint(s, Photo)),
        ("B fine pattern", s => Paint(s, (x, y, side) => ((x / 2 + y / 2) & 1) == 0 ? (x % 64 < 32 ? 0xFFFFFFFFu : 0xE0C040FFu) : 0x101820FFu)),
        ("C small lettering", Lettering),
        ("D soft edges", s => Paint(s, Soft)),
        ("E livery", s => Paint(s, Livery)),
        ("F high contrast", s => Paint(s, (x, y, side) => (int)MathF.Floor((x + y * 0.37f) / (side / 23f)) % 2 == 0 ? 0xFFFFFFFFu : 0xC00000FFu)),
    ];

    private static byte[] Paint(int side, Func<int, int, int, uint> rgba)
    {
        var pixels = new byte[side * side * 4];
        Parallel.For(0, side, y =>
        {
            for (int x = 0; x < side; x++)
                System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(pixels.AsSpan((y * side + x) * 4), rgba(x, y, side));
        });
        return pixels;
    }

    private static float Hash(int x, int y, int seed)
    {
        uint h = (uint)(x * 374761393 + y * 668265263 + seed * 69069);
        h = (h ^ (h >> 13)) * 1274126177;
        return ((h ^ (h >> 16)) & 0xFFFFFF) / 16777215f;
    }

    private static float Noise(float x, float y, int seed)
    {
        int ix = (int)MathF.Floor(x), iy = (int)MathF.Floor(y);
        float tx = x - ix, ty = y - iy;
        (tx, ty) = (tx * tx * (3 - 2 * tx), ty * ty * (3 - 2 * ty));
        return (Hash(ix, iy, seed) * (1 - tx) + Hash(ix + 1, iy, seed) * tx) * (1 - ty) + (Hash(ix, iy + 1, seed) * (1 - tx) + Hash(ix + 1, iy + 1, seed) * tx) * ty;
    }

    // Large shapes, detail down to single pixels and a little grain, each colour a little different: about as hard to store as a real one.
    private static uint Photo(int x, int y, int side)
    {
        Span<float> sum = stackalloc float[3];
        float weight = 0.5f;
        for (float cell = side / 4f; cell >= 1.5f; cell /= 2f, weight *= 0.62f)
        {
            float shared = Noise(x / cell, y / cell, (int)cell);
            for (int c = 0; c < 3; c++)
                sum[c] += weight * (0.8f * shared + 0.2f * Noise(x / cell, y / cell, (int)cell + 1000 * (c + 1)) - 0.5f);
        }
        uint Byte(float v) => (uint)Math.Clamp(v * 255f, 0f, 255f);
        float light = 0.55f - 0.25f * y / side;
        return Byte(light + sum[0] * 0.9f) << 24 | Byte(light + sum[1] * 0.8f) << 16 | Byte(light + 0.05f + sum[2] * 0.7f) << 8 | 0xFF;
    }

    private static uint Soft(int x, int y, int side)
    {
        float u = (x + 0.5f) / side - 0.5f, v = (y + 0.5f) / side - 0.5f, r = MathF.Sqrt(u * u + v * v), a = MathF.Atan2(v, u);
        float edge = 0.33f + 0.1f * MathF.Cos(a * 7f), alpha = Math.Clamp((edge - r) * side + 0.5f, 0f, 1f);
        float glow = r > edge ? 0.5f * MathF.Exp(-(r - edge) * 30f) : 0f;
        uint red = (uint)(255 * Math.Clamp(1.2f - r, 0f, 1f)), green = (uint)(255 * Math.Clamp(r * 2f, 0f, 1f));
        return red << 24 | green << 16 | 0x40u << 8 | (uint)(255 * MathF.Max(alpha, glow) + 0.5f);
    }

    private static uint Livery(int x, int y, int side)
    {
        float u = (float)x / side, v = (float)y / side, stripe = (u + v * 0.4f) * 9f % 3f;
        uint color = stripe < 1f ? 0xF0F0E8FFu : stripe < 1.15f ? 0x000000FFu : stripe < 2f ? 0x1048A0FFu : 0xE06010FFu;
        float shade = 0.85f + 0.15f * Noise(u * 30f, v * 30f, 3);
        return (uint)((color >> 24) * shade) << 24 | (uint)((color >> 16 & 255) * shade) << 16 | (uint)((color >> 8 & 255) * shade) << 8 | 0xFF;
    }

    // One of the game's own tools for text: small letters over the whole picture, about 1/128 of its height each.
    private static byte[] Lettering(int side)
    {
        int unit = Math.Min(side, 1024);
        string line = string.Concat(Enumerable.Repeat("DANGER 24V 0.75 Ncm No.3 ", 4));
        Raster text = TextRaster.Render(new TextSpec { Text = string.Join('\n', Enumerable.Range(0, 5).Select(i => line)), Size = 0.02f, Color = 0xFFFFFFFF }, 1f).Picture;
        using Image<Rgba32> one = Image.LoadPixelData<Rgba32>(text.Pixels, text.Width, text.Height);
        var pixels = new byte[side * side * 4];
        for (int y = 0; y < side; y++)
            for (int x = 0; x < side; x++)
            {
                int a = one[x % text.Width, y % text.Height].A, to = (y * side + x) * 4;
                bool warm = y / Math.Max(unit / 8, 1) % 2 == 0;
                pixels[to] = (byte)(20 + (warm ? 235 : 180) * a / 255);
                pixels[to + 1] = (byte)(24 + (warm ? 190 : 200) * a / 255);
                pixels[to + 2] = (byte)(30 + (warm ? 20 : 220) * a / 255);
                pixels[to + 3] = 255;
            }
        return pixels;
    }

    public static byte[] Png(int side, byte[] pixels)
    {
        using Image<Rgba32> image = Image.LoadPixelData<Rgba32>(pixels, side, side);
        using var output = new MemoryStream();
        image.Save(output, new SixLabors.ImageSharp.Formats.Png.PngEncoder { CompressionLevel = SixLabors.ImageSharp.Formats.Png.PngCompressionLevel.Level1, TransparentColorMode = SixLabors.ImageSharp.Formats.Png.PngTransparentColorMode.Preserve });
        return output.ToArray();
    }

    /// <summary>How close two pictures are, in dB, what can be seen of them. Above about 40 nobody sees a difference; 99: the same.</summary>
    public static (double All, double WorstBlock) Psnr(byte[] a, byte[] b, int width, int height)
    {
        double sum = 0, worst = 0;
        object gate = new();
        Parallel.For(0, height / 4, by =>
        {
            double own = 0, most = 0;
            for (int bx = 0; bx < width / 4; bx++)
            {
                double block = 0;
                for (int i = 0; i < 16; i++)
                {
                    int at = ((by * 4 + i / 4) * width + bx * 4 + i % 4) * 4;
                    for (int c = 0; c < 3; c++)
                    {
                        double d = (a[at + c] * a[at + 3] - b[at + c] * b[at + 3]) / 255.0;
                        block += d * d;
                    }
                    double alpha = a[at + 3] - b[at + 3];
                    block += alpha * alpha;
                }
                (own, most) = (own + block, Math.Max(most, block));
            }
            lock (gate)
                (sum, worst) = (sum + own, Math.Max(worst, most));
        });
        return (Db(sum / ((double)(width / 4 * 4) * (height / 4 * 4) * 4)), Db(worst / 64));
        static double Db(double error) => error <= 0 ? 99 : Math.Min(99, 10 * Math.Log10(255 * 255 / error));
    }

    private static byte[] Enlarged(Raster r, int side)
    {
        if (r.Width == side && r.Height == side)
            return r.Pixels;
        // As the graphics card does it.
        var to = new byte[side * side * 4];
        Parallel.For(0, side, y =>
        {
            float sy = (y + 0.5f) * r.Height / side - 0.5f;
            int y0 = Math.Max((int)MathF.Floor(sy), 0), y1 = Math.Min(y0 + 1, r.Height - 1);
            float ty = Math.Clamp(sy - y0, 0f, 1f);
            for (int x = 0; x < side; x++)
            {
                float sx = (x + 0.5f) * r.Width / side - 0.5f;
                int x0 = Math.Max((int)MathF.Floor(sx), 0), x1 = Math.Min(x0 + 1, r.Width - 1);
                float tx = Math.Clamp(sx - x0, 0f, 1f);
                for (int c = 0; c < 4; c++)
                    to[(y * side + x) * 4 + c] = (byte)((r.Pixels[(y0 * r.Width + x0) * 4 + c] * (1 - tx) + r.Pixels[(y0 * r.Width + x1) * 4 + c] * tx) * (1 - ty)
                                                        + (r.Pixels[(y1 * r.Width + x0) * 4 + c] * (1 - tx) + r.Pixels[(y1 * r.Width + x1) * 4 + c] * tx) * ty + 0.5f);
            }
        });
        return to;
    }

    private static string F(FormattableString s) => s.ToString(CultureInfo.InvariantCulture);
    private static double Ms(long since) => Stopwatch.GetElapsedTime(since).TotalMilliseconds;

    public static void Pictures(string[] args)
    {
        int[] sides = args.Select(a => int.TryParse(a, out int n) ? n : 0).Where(n => n > 0).DefaultIfEmpty(0).ToArray() is [0] ? [512, 1024, 2048, 4096, 8192] : args.Select(a => int.TryParse(a, out int n) ? n : 0).Where(n => n > 0).ToArray();
        Console.WriteLine("picture | side | shown | dB | worst 4x4 | VRAM MB | PNG MB in/out | ms: read, keep, texture");
        foreach (int side in sides)
            foreach (var (name, draw) in Kinds)
            {
                byte[] source = draw(side), file = Png(side, source);
                long t = Stopwatch.GetTimestamp();
                Raster r;
                try { r = ImageImport.Decode(file, out _); }
                catch (ContentException ex) { Console.WriteLine(F($"{name} | {side} | refused: {ex.Message}")); continue; }
                double read = Ms(t);
                t = Stopwatch.GetTimestamp();
                DecalAsset asset = Keep(file, r);
                double keep = Ms(t);
                t = Stopwatch.GetTimestamp();
                var (bytes, shown) = Texture(r);
                double texture = Ms(t);
                var (all, worst) = Psnr(source, Enlarged(shown, side), side, side);
                Console.WriteLine(F($"{name} | {side} | {r.Width}x{r.Height} | {all:0.0} | {worst:0.0} | {bytes / 1048576.0:0.0} | {file.Length / 1048576.0:0.0}/{asset.Png.Length / 1048576.0:0.0} | {read:0}, {keep:0}, {texture:0}"));
            }
        Console.WriteLine(F($"memory at the most {Process.GetCurrentProcess().PeakWorkingSet64 >> 20} MB"));
    }

    public static void Text()
    {
        Console.WriteLine("text of 10 letters | metres | pixels | per mm | VRAM MB | ms: draw, keep, texture");
        foreach (float metres in new[] { 0.25f, 0.5f, 1f, 2f, 4f, 10f })
        {
            var spec = new TextSpec { Text = "SE2 DECALS", Size = 0.5f, Color = 0xFFFF8000, Outline = 0.05f, OutlineColor = 0xFF000000 };
            float natural = TextRaster.Render(spec).Width;
            long t = Stopwatch.GetTimestamp();
            Raster r = TextRaster.Render(spec, metres / natural).Picture;
            double draw = Ms(t);
            t = Stopwatch.GetTimestamp();
            _ = DecalAsset.Of(r);
            double keep = Ms(t);
            t = Stopwatch.GetTimestamp();
            long bytes = Texture(r).Bytes;
            Console.WriteLine(F($"text | {metres} | {r.Width}x{r.Height} | {r.Width / metres / 1000:0.00} | {bytes / 1048576.0:0.0} | {draw:0}, {keep:0}, {Ms(t):0}"));
        }
    }

    /// <summary>What compressing costs. Writes the files as well, for tests/check-bc7.py.</summary>
    public static void Compression(string folder)
    {
        foreach (var (name, draw) in Kinds)
        {
            const int side = 2048;
            var r = new Raster(side, side, draw(side));
            for (int round = 0; round < 2; round++)
            {
                long t = Stopwatch.GetTimestamp();
                using var output = new MemoryStream();
                Dds.Write(output, r, true);
                double ms = Ms(t);
                if (round == 0)
                    continue;
                byte[] shown = Bc7Reader.Picture(output.ToArray(), r.Width, r.Height).Pixels;
                var (all, worst) = Psnr(r.Pixels, shown, side, side);
                File.WriteAllBytes(Path.Combine(folder, name[..1] + ".dds"), output.ToArray());
                File.WriteAllBytes(Path.Combine(folder, name[..1] + ".rgba"), shown);
                File.WriteAllBytes(Path.Combine(folder, name[..1] + ".source"), r.Pixels);
                Console.WriteLine(F($"{name} | {all:0.0} dB | worst 4x4 {worst:0.0} dB | {ms:0} ms"));
            }
        }
    }
}
