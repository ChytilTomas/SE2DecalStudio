using System.Buffers.Binary;
using System.Text;
using SE2DecalStudio;
using SE2DecalStudio.Content;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats.Png;
using SixLabors.ImageSharp.PixelFormats;

/// <summary>Large pictures: that nothing is lost on the way from the file to the graphics card, and that the parts of a wrapped decal fit together.</summary>
internal static class PieceTests
{
    private static Raster Noise(int width, int height, int seed, bool smooth = false)
    {
        var pixels = new byte[width * height * 4];
        if (!smooth)
            new Random(seed).NextBytes(pixels);
        else
            for (int i = 0; i < width * height; i++)
                BinaryPrimitives.WriteInt32LittleEndian(pixels.AsSpan(i * 4), (i % width * 255 / width) | (i / width * 255 / height) << 8 | (seed * 40 & 255) << 16 | 255 << 24);
        return new Raster(width, height, pixels);
    }

    private static CoverageMap<string> Columns(int sides) => new((x, _) => (string.Intern($"b{Math.Min((int)((x + 0.5f) * sides), sides - 1)}"), Math.Min((int)((x + 0.5f) * sides), sides - 1)), []);

    public static void Pieces(Action<string, bool> report)
    {
        Raster picture = Noise(600, 400, 1);
        DecalAsset asset = DecalAsset.Of(picture);
        foreach (int sides in new[] { 1, 3, 7 })
        {
            CoverageMap<string> map = Columns(sides);
            map.Fade("b0", 0.5f);
            var extents = map.Extents(sides);
            var plan = PicturePieces.Plan(600, 400, extents.Select(e => (e, (PictureSkew?)null)).ToArray(), PicturePieces.Usual);
            bool same = true, whole = true;
            for (int side = 0; side < sides; side++)
            {
                PicturePieces.Piece piece = plan[side];
                Raster made = PicturePieces.Make(PicturePieces.Source(asset, piece.Scale), map.Cuts(side, true), true, null, piece);
                Raster full = picture.Cut(map.Cuts(side, true).Texels(600, 400, true), map.Cuts(side, true).Faded(600, 400));
                for (int y = 0; y < 400; y++)
                    for (int x = 0; x < 600; x++)
                    {
                        int px = x - piece.Part.X, py = y - piece.Part.Y, at = (y * 600 + x) * 4;
                        if (px < 0 || py < 0 || px >= piece.Part.Width || py >= piece.Part.Height)
                            whole &= full.Pixels[at + 3] == 0;
                        else
                            same &= full.Pixels.AsSpan(at, 4).SequenceEqual(made.Pixels.AsSpan((py * piece.Part.Width + px) * 4, 4));
                    }
            }
            report($"pieces: {sides} side(s), each has the very pixels of the picture, and nothing that shows is beyond it", same && whole && plan.All(p => p.Scale == 1));
            long pixels = plan.Sum(p => (long)p.Part.Width * p.Part.Height);
            report($"... together hardly more than the picture ({pixels / 240000.0:0.00} times)", pixels < 240000 * 1.2);
        }
        PictureArea area = new PicturePieces.Piece(1, (100, 50), new Texels(25, 10, 50, 20), false).Area;
        report("pieces: where it lies in the box", Math.Abs(area.X1 + 0.33f) + Math.Abs(area.Y1 + 0.26f) + Math.Abs(area.X2 - 0.33f) + Math.Abs(area.Y2 - 0.46f) < 1e-5 && Math.Abs(area.Middle.Y - 0.1f) < 1e-6 && new PicturePieces.Piece(1, (100, 50), new Texels(0, 0, 100, 50), false).Area is var all && System.Numerics.Vector2.Distance(all.Middle, Dds.Around(100, 50, false).Middle) + System.Numerics.Vector2.Distance(all.Size, Dds.Around(100, 50, false).Size) < 1e-5);

        // Askew, compared with the picture drawn whole in that box.
        Raster soft = Noise(512, 512, 3, true);
        DecalAsset smooth = DecalAsset.Of(soft);
        var skew = new PictureSkew(0.8f, 0.3f, -0.2f, 0.9f);
        CoverageMap<string> two = Columns(2);
        PicturePieces.Piece lies = PicturePieces.Plan(512, 512, [(two.Extents(2)[1], skew)], PicturePieces.Usual)[0];
        Raster askew = PicturePieces.Make(soft, two.Cuts(1, true), true, skew, lies);
        int wrong = 0, seen = 0;
        for (int y = 0; y < lies.Part.Height; y += 3)
            for (int x = 0; x < lies.Part.Width; x += 3)
            {
                var at = skew.ToPicture(new((x + lies.Part.X + 0.5f) / lies.Full.Width - 0.5f, 0.5f - (y + lies.Part.Y + 0.5f) / lies.Full.Height));
                int i = (y * lies.Part.Width + x) * 4;
                bool inside = at.X is > 0.01f and < 0.49f && MathF.Abs(at.Y) < 0.49f, beside = at.X < -0.02f || at.X > 0.51f || MathF.Abs(at.Y) > 0.51f;
                if (inside)
                    seen++;
                if (inside && (askew.Pixels[i + 3] < 250 || Math.Abs(askew.Pixels[i] - (at.X + 0.5f) * 255) > 2 || Math.Abs(askew.Pixels[i + 1] - (0.5f - at.Y) * 255) > 2) || beside && askew.Pixels[i + 3] != 0)
                    wrong++;
            }
        report($"pieces: askew, every point where it belongs ({seen} looked at, {wrong} wrong)", seen > 5000 && wrong == 0);

        // How sharp, and what it takes.
        PicturePieces.Piece[] Sides(int side, int count, long budget) => PicturePieces.Plan(side, side, Columns(count).Extents(count).Select(e => (e, (PictureSkew?)null)).ToArray(), budget);
        report("pieces: as sharp as the picture on up to 16 sides, whatever its size", new[] { 512, 2048, 4096, 8192 }.All(s => new[] { 2, 8, 16 }.All(n => Sides(s, n, PicturePieces.Budget((long)s * s)).All(p => p.Scale == 1))));
        report("... large ones are compressed and have a size for it, others stay exact", Sides(8192, 5, PicturePieces.Budget(8192L * 8192)).All(p => p.Compress && Dds.Framed(p.Part.Width, p.Part.Height, true) is var f && Dds.CanCompress(f.Width, f.Height)) && Sides(2048, 5, PicturePieces.Usual).All(p => !p.Compress));
        report("... for a preview and in a hurry never more than that", Sides(8192, 5, PicturePieces.Usual).Sum(p => (long)p.Part.Width * p.Part.Height) < PicturePieces.Usual * 1.05 && Sides(8192, 5, PicturePieces.Few) is var few && few.Sum(p => (long)p.Part.Width * p.Part.Height) < PicturePieces.Few * 1.05 && few.All(p => !p.Compress));
        report("... a side that shows nothing is one tiny empty picture", PicturePieces.Plan(2048, 2048, [(default, null)], PicturePieces.Usual)[0].Part is { Width: <= 4, Height: <= 4 });
        report("... odd shapes and skews stay within the limits", new[] { (1, 1), (8192, 1), (1, 8192), (8192, 16), (3, 5000) }.All(s => new PictureSkew?[] { null, skew, new(9, 0, 0, 0.1f), new(0.01f, 0.2f, -0.3f, 0.01f) }.All(k =>
            PicturePieces.Plan(s.Item1, s.Item2, [(PicturePieces.All, k), ((0.1f, 0.1f, 0.2f, 0.2f), k)], PicturePieces.Budget((long)s.Item1 * s.Item2)).All(p => p.Part is { Width: >= 1 and <= Raster.MaxSide, Height: >= 1 and <= Raster.MaxSide }))));

        // The block that goes does not change where the pieces lie: only what is on them.
        CoverageMap<string> hit = Columns(4);
        var before = hit.Extents(4).ToArray();
        hit.Remove("b1");
        report("pieces: a lost block does not move them", hit.Extents(4).SequenceEqual(before) && PicturePieces.Make(picture, hit.Cuts(1, true), true, null, Of(before[1])).Visible == false && PicturePieces.Make(picture, hit.Cuts(2, true), true, null, Of(before[2])).Visible);
        PicturePieces.Piece Of((float, float, float, float) shows) => PicturePieces.Plan(600, 400, [(shows, null)], PicturePieces.Usual)[0];

        // Made again and again.
        string first = PicturePieces.Make(picture, hit.Cuts(2, true), true, null, Of(before[2])).Id;
        report("pieces: the same every time", Enumerable.Range(0, 20).All(_ => PicturePieces.Make(PicturePieces.Source(asset, 1), hit.Cuts(2, true), true, null, Of(before[2])).Id == first));
    }

    public static void Originals(Action<string, bool> report, string folder)
    {
        // Our own writer.
        foreach (var (width, height, smooth) in new[] { (1, 1, false), (3, 1, false), (1, 7, false), (257, 63, false), (300, 200, true), (2048, 1500, true), (1500, 1100, false) })
        {
            Raster picture = Noise(width, height, width, smooth);
            byte[] png = PngFile.Of(picture);
            using Image<Rgba32> read = Image.Load<Rgba32>(png);
            report($"png: {width} x {height} written by several threads is read back exactly ({png.Length / 1024} KB)", Raster.From(read).Id == picture.Id && PngFile.SizeOf(png) == (width, height) && png.AsSpan().SequenceEqual(PngFile.Of(picture)));
        }

        // The player's file is kept, without what is not the picture.
        string path = Path.Combine(folder, "original.png");
        Raster photo = Noise(640, 480, 5, true);
        byte[] plain = Saved(photo, new PngEncoder { ColorType = PngColorType.RgbWithAlpha });
        byte[] talkative = [.. plain[..33], .. Chunk("tEXt", "Author\0Somebody"u8.ToArray()), .. Chunk("tIME", new byte[7]), .. plain[33..]];
        File.WriteAllBytes(path, talkative);
        var (loaded, kept, note) = ImageImport.Read(path);
        report("original: the same pixels, no note", loaded.Id == photo.Id && note == null);
        report("... its own packed data, without the author's name", kept.Length < talkative.Length && Encoding.Latin1.GetString(kept) is var text && !text.Contains("Somebody") && text.Contains("IDAT") && DecalAsset.Restore(photo.Id, kept).Picture.Id == photo.Id);
        File.WriteAllBytes(path, kept);
        report("... kept again it is the same file", ImageImport.Read(path).Png.AsSpan().SequenceEqual(kept));

        foreach (var (name, encoder) in new (string, PngEncoder)[] { ("palette", new() { ColorType = PngColorType.Palette }), ("grey", new() { ColorType = PngColorType.Grayscale }), ("16 bits", new() { ColorType = PngColorType.RgbWithAlpha, BitDepth = PngBitDepth.Bit16 }), ("interlaced", new() { InterlaceMethod = PngInterlaceMode.Adam7 }) })
        {
            File.WriteAllBytes(path, Saved(photo, encoder));
            var (picture, png, _) = ImageImport.Read(path);
            report($"original: {name}: what is kept is what was shown", DecalAsset.Restore(picture.Id, png).Picture.Id == picture.Id && PngFile.SizeOf(png) == (640, 480));
        }

        // A size that cannot be compressed gets an empty edge instead of being resampled.
        Raster odd = Noise(2501, 1801, 6, true);
        File.WriteAllBytes(path, Saved(odd, new PngEncoder { ColorType = PngColorType.RgbWithAlpha }));
        var (padded, paddedPng, paddedNote) = ImageImport.Read(path);
        int left = (padded.Width - 2501) / 2, top = (padded.Height - 1801) / 2;
        report($"original: 2501 x 1801 becomes {padded.Width} x {padded.Height} with an empty edge, not a pixel is changed", Dds.CanCompress(padded.Width, padded.Height) && padded.Width - 2501 < 32 && padded.Height - 1801 < 32 && paddedNote == null
            && Enumerable.Range(0, 1801).All(y => padded.Pixels.AsSpan(((y + top) * padded.Width + left) * 4, 2501 * 4).SequenceEqual(odd.Pixels.AsSpan(y * 2501 * 4, 2501 * 4))) && padded.Pixels[3] == 0);
        File.WriteAllBytes(path, paddedPng);
        report("... and stays like that when it is imported again", ImageImport.Read(path).Picture.Id == padded.Id);

        // Ten times through everything that keeps it.
        byte[] around = paddedPng;
        string id = padded.Id;
        for (int i = 0; i < 5; i++)
        {
            var (asset, picture) = DecalAsset.Restore(id, around);
            around = i % 2 == 0 ? asset.Png : picture.ToPng();
            id = picture.Id;
        }
        report("original: saved and loaded again and again it stays the same", id == padded.Id);

        // An earlier version kept another file of the same picture.
        var library = new PictureLibrary(Directory.CreateDirectory(Path.Combine(folder, "old-library")).FullName);
        string old = Path.Combine(folder, "old-library", "ship.png");
        File.WriteAllBytes(old, Saved(photo, new PngEncoder { ColorType = PngColorType.RgbWithAlpha, CompressionLevel = PngCompressionLevel.Level1 }));
        library.Add("ship again.png", kept);
        report("library: the same picture in another file is not kept twice", library.All().Count == 1);

        // Unpacked once for many.
        PictureStore.Clear();
        DecalAsset shared = DecalAsset.Of(photo, kept);
        Raster once = PictureStore.Get(shared);
        var all = new Raster[40];
        Parallel.For(0, 40, i => all[i] = PictureStore.Get(shared));
        report("store: many at once get the same unpacked picture", all.All(r => ReferenceEquals(r, once)) && PictureStore.Count == 1);
        report("... a smaller one is made from the original", PictureStore.Get(shared, 0.5) is { Width: 320, Height: 240 } && ReferenceEquals(PictureStore.Get(shared, 0.5), PictureStore.Get(shared, 0.5)) && PictureStore.Count == 2);
        PictureStore.Clear();
        report("... and let go of", PictureStore.Count == 0);
    }

    public static void Textures(Action<string, bool> report)
    {
        // The renderer repeats a picture: at its border the card mixes the opposite edge in.
        static Raster Drawn(int wide, int high, Func<int, int, byte> alpha)
        {
            var pixels = new byte[wide * high * 4];
            for (int i = 0; i < wide * high; i++)
                (pixels[i * 4], pixels[i * 4 + 1], pixels[i * 4 + 3]) = ((byte)(i % wide * 7), (byte)(i / wide * 5), alpha(i % wide, i / wide));
            return new Raster(wide, high, pixels);
        }
        // How opaque the card shows a point of the texture in one copy, 0..255.
        static double Seen((int Width, int Height, byte[] Pixels) copy, double u, double v)
        {
            double x = u * copy.Width - 0.5, y = v * copy.Height - 0.5;
            int left = (int)Math.Floor(x), top = (int)Math.Floor(y);
            double fx = x - left, fy = y - top;
            double A(int px, int py) => copy.Pixels[((py + copy.Height) % copy.Height * copy.Width + (px + copy.Width) % copy.Width) * 4 + 3];
            return (A(left, top) * (1 - fx) + A(left + 1, top) * fx) * (1 - fy) + (A(left, top + 1) * (1 - fx) + A(left + 1, top + 1) * fx) * fy;
        }
        // Like the picture of the test on 2026-12-26: something at all of the left and the top edge, nothing at the right and at the bottom. Also with sizes that need more at one side.
        foreach (var (wide, high, compress) in new[] { (512, 512, false), (300, 200, false), (512, 512, true), (610, 333, true) })
        {
            Raster half = Drawn(wide, high, (x, y) => (byte)(x < wide / 2 && y < high / 2 ? 255 : 0));
            var copies = Dds.Mips(half, compress);
            var (across, down, first) = copies[0];
            PictureArea around = Dds.Around(wide, high, compress);
            string name = $"{wide} x {high}{(compress ? " for compressing" : "")}";
            report($"textures: every pixel of the picture is kept, {name}", Enumerable.Range(0, high).All(y => first.AsSpan(((y + Dds.Border) * across + Dds.Border) * 4, wide * 4) is var row
                && half.Pixels.AsSpan(y * wide * 4, wide * 4) is var own && Enumerable.Range(0, wide).All(x => half.Pixels[(y * wide + x) * 4 + 3] == 0 || Same(first, ((y + Dds.Border) * across + Dds.Border + x) * 4, half.Pixels, (y * wide + x) * 4))));
            report("... and is where it was", Math.Abs((-0.5 - around.X1) * wide - Dds.Border) < 1e-3 && Math.Abs((around.Y2 - 0.5) * high - Dds.Border) < 1e-3
                && Math.Abs(around.Size.X * wide - across) < 1e-3 && Math.Abs(around.Size.Y * high - down) < 1e-3 && (!compress || Dds.CanCompress(across, down)));
            // Along the edges of the texture, and along the empty edges of the picture.
            double line = copies.Where(c => Math.Min(c.Width, c.Height) >= 8).Max(c => Enumerable.Range(0, 97).Max(i => i / 96.0 is var at
                ? new[] { Seen(c, 0, at), Seen(c, 1, at), Seen(c, at, 0), Seen(c, at, 1), Seen(c, (Dds.Border + wide - 0.25) / across, at), Seen(c, at, (Dds.Border + high - 0.25) / down) }.Max() : 0));
            report($"... no line at an empty edge in any copy ({line:0.0} of 255)", line < 1);
        }
        Raster full = Drawn(512, 256, (_, _) => 255);
        var whole = Dds.Mips(full);
        report("textures: one that fills everything is opaque up to its edge", whole.Take(4).Select((c, level) => (c, level)).All(m => (Dds.Border >> m.level) is var b && Enumerable.Range(b, 512 >> m.level).All(x => Enumerable.Range(b, 256 >> m.level).All(y =>
            m.c.Pixels[(y * m.c.Width + x) * 4 + 3] == 255))));
        report("... and has nothing beyond it", whole.Take(4).All(c => Enumerable.Range(0, c.Width).All(x => c.Pixels[x * 4 + 3] == 0) && Enumerable.Range(0, c.Height).All(y => c.Pixels[y * c.Width * 4 + 3] == 0)));
        report("textures: the largest pictures there are get one too", new[] { (8192, 8192), (8192, 16), (8192, 4096), (8191, 3) }.All(s => Dds.Framed(s.Item1, s.Item2, true) is var (w, h)
            && w <= 8704 && h <= 8704 && w >= s.Item1 + 16 && h >= s.Item2 + 16 && Dds.CanCompress(w, h)));
        // What the game does with a texture (FileTexture.RequestInit and ImageMetadataBlobExtractor, 4.1.1.97); tests/SaveSafety asks the game itself.
        static int Steps(int width, int height)
        {
            var sizes = new List<(int W, int H)> { (width, height) };
            while (sizes[^1] is var (w, h) && (w, h) != (1, 1))
                sizes.Add((Math.Max(w / 2, 1), Math.Max(h / 2, 1)));
            int kept = sizes.FindIndex(s => s is var (w, h) && Math.Max(w, h) <= 32 && w % 4 == 0 && h % 4 == 0), steps = kept < 0 ? sizes.Count : kept;
            while (steps > 0 && (sizes[steps - 1].W % 4 != 0 || sizes[steps - 1].H % 4 != 0))
                steps--;
            return steps;
        }
        // From where on the game wants a step that there is not, it unloads the texture. On a screen with 4K a decal has that many pixels then, or fewer.
        var many = new Random(7);
        var tried = Enumerable.Range(0, 4000).Select(_ => (W: many.Next(16, 8193), H: many.Next(16, 8193))).Concat([(W: 8192, H: 1344), (W: 8192, H: 672), (W: 4096, H: 1184), (W: 3840, H: 2176), (W: 7264, H: 2256), (W: 8192, H: 8192), (W: 8192, H: 512)])
            .Select(s => Dds.Framed(s.W, s.H, true) is var (w, h) ? (s.W, s.H, Wide: w, High: h, Left: Math.Min(w, h) >> Steps(w, h)) : default).ToList();
        report($"textures: compressed ones can be seen until they are {tried.Max(t => t.Left)} pixels large on the screen", tried.All(t => t.Left <= Dds.Speck && Dds.CanCompress(t.Wide, t.High)));
        var large = tried.Where(t => (long)t.W * t.H > Dds.MaxExact).ToList();
        report($"... for {large.Average(t => (double)t.Wide * t.High / ((t.W + 16.0) * (t.H + 16.0))) - 1:P0} more memory, {large.Max(t => (double)t.Wide * t.High / ((t.W + 16.0) * (t.H + 16.0))):0.0} times at the most", large.All(t => t.Wide <= 8704 && t.High <= 8704)
            && large.Average(t => (double)t.Wide * t.High / ((t.W + 16.0) * (t.H + 16.0))) < 1.2);
        static bool Same(byte[] a, int i, byte[] b, int j) => a[i] == b[j] && a[i + 1] == b[j + 1] && a[i + 2] == b[j + 2] && a[i + 3] == b[j + 3];

        // Copies of a ship need the same cut pictures.
        DecalAsset asset = DecalAsset.Of(Drawn(512, 512, (x, y) => (byte)(x < 256 || y < 256 ? 255 : 0)));
        CutMap Cuts(int gone, float left)
        {
            var map = new CoverageMap<string>((x, _) => (x < 0 ? "a" : "b", x < 0 ? 0 : 1), []);
            if (gone > 0)
                map.Remove("b");
            if (left < 1)
                map.Fade("a", left);
            return map.Cuts(0, true);
        }
        PicturePieces.Piece piece = PicturePieces.Plan(512, 512, [(PicturePieces.All, null)], PicturePieces.Usual)[0];
        string key = PicturePieces.Key(asset, Cuts(0, 1), true, null, piece);
        report("textures: the same cut has the same key, any other a different one", key == PicturePieces.Key(asset, Cuts(0, 1), true, null, piece)
            && new[]
            {
                key, PicturePieces.Key(asset, Cuts(0, 0.5f), true, null, piece), PicturePieces.Key(asset, Cuts(0, 1), false, null, piece), PicturePieces.Key(asset, Cuts(0, 1), true, new PictureSkew(1, 0.1f, 0, 1), piece),
                PicturePieces.Key(asset, Cuts(0, 1), true, null, piece with { Compress = true }), PicturePieces.Key(asset, Cuts(0, 1), true, null, piece with { Part = piece.Part with { X = 1 } }),
                PicturePieces.Key(DecalAsset.Of(full), Cuts(0, 1), true, null, piece),
            }.Distinct().Count() == 7);

        report("texture: sizes that can be compressed", new[] { (4096, 4096), (8192, 8192), (8192, 16), (4096, 2304) }.All(s => Dds.CanCompress(s.Item1, s.Item2)) && new[] { (4097, 4096), (2500, 1800), (8192, 2) }.All(s => !Dds.CanCompress(s.Item1, s.Item2)));
        var random = new Random(4);
        report("... from any size a few pixels up", Enumerable.Range(0, 3000).All(_ =>
        {
            int w = random.Next(1, Raster.MaxSide + 1), h = random.Next(1, Raster.MaxSide + 1);
            var (cw, ch) = Dds.Compressible(w, h);
            return cw >= w && ch >= h && cw <= Raster.MaxSide && ch <= Raster.MaxSide && Dds.CanCompress(cw, ch) && cw - w < 128 && ch - h < 128;
        }));
        Raster soft = Noise(1024, 768, 2, true);
        using var output = new MemoryStream();
        long bytes = Dds.Write(output, soft, true);
        Raster read = Bc7Reader.Picture(output.ToArray(), 1024, 768);
        int worst = 0;
        for (int i = 0; i < soft.Pixels.Length; i++)
            worst = Math.Max(worst, Math.Abs(soft.Pixels[i] - read.Pixels[i]));
        report($"texture: compressed, no colour is off by more than {worst} of 255; less than a third of the memory", worst <= 3 && (read.Width, read.Height) == (1024, 768) && Math.Abs(bytes - Dds.Memory(1088, 832, true)) < 40000 && bytes * 3.4 < Dds.Memory(1024, 768, false));
        using var again = new MemoryStream();
        Dds.Write(again, soft, true);
        report("... the same every time", again.ToArray().AsSpan().SequenceEqual(output.ToArray()));
        // Behind an empty pixel its colour is still mixed into the edge by the card.
        var edge = new byte[64 * 64 * 4];
        for (int i = 0; i < 64 * 64; i++)
            (edge[i * 4], edge[i * 4 + 1], edge[i * 4 + 2], edge[i * 4 + 3]) = (250, 250, 250, (byte)(i % 64 < 30 ? 255 : 0));
        using var white = new MemoryStream();
        Dds.Write(white, new Raster(64, 64, edge), true);
        report("texture: a white shape on nothing gets no dark edge", Bc7Reader.Read(white.ToArray()).Pixels.Where((_, i) => i % 4 != 3).All(v => v > 240));
        report("text: large ones have a size that can be shown", new[] { 0.1f, 0.5f, 1.3f, 2.7f, 6f, 10f }.All(size => new[] { "A", "HULL 7", "A much longer line of text on the side" }.All(t =>
            TextRaster.Render(new TextSpec { Text = t, Size = size }).Picture is var r && Raster.IsUsable(r.Width, r.Height) && (long)r.Width * r.Height <= TextRaster.MaxDrawn * 1.05)));
    }

    private static byte[] Saved(Raster picture, PngEncoder encoder)
    {
        using Image<Rgba32> image = Image.LoadPixelData<Rgba32>(picture.Pixels, picture.Width, picture.Height);
        using var output = new MemoryStream();
        image.Save(output, encoder);
        return output.ToArray();
    }

    private static byte[] Chunk(string type, byte[] content)
    {
        byte[] body = [.. Encoding.ASCII.GetBytes(type), .. content], chunk = new byte[body.Length + 8];
        BinaryPrimitives.WriteInt32BigEndian(chunk, content.Length);
        body.CopyTo(chunk, 4);
        uint sum = uint.MaxValue;
        foreach (byte b in body)
        {
            sum ^= b;
            for (int i = 0; i < 8; i++)
                sum = (sum & 1) != 0 ? sum >> 1 ^ 0xEDB88320 : sum >> 1;
        }
        BinaryPrimitives.WriteUInt32BigEndian(chunk.AsSpan(body.Length + 4), ~sum);
        return chunk;
    }
}
