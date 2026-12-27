using System.Buffers.Binary;
using System.Diagnostics;
using System.Numerics;
using SE2DecalStudio;
using SE2DecalStudio.Content;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

/// <summary>Phase 4: text, pictures, caching, the save file and clean-up.</summary>
internal static class ContentTests
{
    private static Raster Plain(int width, int height, Func<int, int, uint> rgba)
    {
        var pixels = new byte[width * height * 4];
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
                BinaryPrimitives.WriteUInt32BigEndian(pixels.AsSpan((y * width + x) * 4), rgba(x, y));
        return new Raster(width, height, pixels);
    }

    private static string? Refused(Func<object> action)
    {
        try { action(); return null; }
        catch (ContentException ex) { return ex.Message; }
    }

    /// <summary>Between a finished picture and the white ones in its colours, on average, over black.</summary>
    private static double Difference(Raster finished, Masks masks, uint fill, uint outline)
    {
        if (Math.Abs((double)finished.Width / finished.Height - (double)masks.Fill.Width / masks.Fill.Height) > 0.02)
            return finished.Width * 1000;
        finished = finished.Shrunk(masks.Fill.Width, masks.Fill.Height);        // the window's are no larger than it needs
        double sum = 0;
        for (int i = 0; i < finished.Pixels.Length; i += 4)
            for (int c = 0; c < 3; c++)
            {
                double under = masks.Outline == null ? 0 : (outline >> (16 - c * 8) & 0xFF) * (masks.Outline.Pixels[i + 3] / 255.0), a = masks.Fill.Pixels[i + 3] / 255.0;
                sum += Math.Abs(under * (1 - a) + (fill >> (16 - c * 8) & 0xFF) * a - finished.Pixels[i + c] * (finished.Pixels[i + 3] / 255.0));
            }
        return sum / (finished.Pixels.Length * 3 / 4);
    }

    private static int Ink(Raster r) => Enumerable.Range(0, r.Pixels.Length / 4).Count(i => r.Pixels[i * 4 + 3] > 127);
    private static bool HasColor(Raster r, byte red, byte green, byte blue) => Enumerable.Range(0, r.Pixels.Length / 4)
        .Any(i => r.Pixels[i * 4 + 3] == 255 && r.Pixels[i * 4] == red && r.Pixels[i * 4 + 1] == green && r.Pixels[i * 4 + 2] == blue);

    public static void Text(Action<string, bool> check)
    {
        var spec = new TextSpec { Text = "Ahoj", Size = 0.5f, Color = 0xFFFF0000 };
        var (plain, width, height) = TextRaster.Render(spec);
        check($"text: visible, transparent around it ({plain.Width}x{plain.Height}, {width:0.00} x {height:0.00} m)",
            Ink(plain) > 100 && plain.Pixels[3] == 0 && plain.Pixels[^1] == 0 && HasColor(plain, 255, 0, 0));
        check("text: pixels are square", MathF.Abs(plain.Width / (float)plain.Height - width / height) < 0.001f);
        check("text: the same twice is the same picture", TextRaster.Render(spec).Picture.Id == plain.Id);

        // A missing glyph would look like that font's empty box: compare with a character that no font has.
        int box = Ink(TextRaster.Render(spec with { Text = "\U000E0FFF\uFFFEa" }).Picture);
        foreach (string text in new[] { "Příliš žluťoučký kůň", "Привет", "Ελληνικά", "日本語", "العربية", "עברית", "हिन्दी", "ไทย", "★ ⚠ → ∞", "🚀😀" })
        {
            Raster r = TextRaster.Render(spec with { Text = text }).Picture;
            check($"text: Unicode {text}", Ink(r) > 100 && r.Width > r.Height && box >= 0);
        }
        check("text: accents change the picture", TextRaster.Render(spec with { Text = "zlutoucky" }).Picture.Id != TextRaster.Render(spec with { Text = "žluťoučký" }).Picture.Id);

        check($"text: {TextRaster.Fonts.Count} fonts, sorted, Arial is there", TextRaster.Fonts.Count > 10 && TextRaster.Fonts.Contains("Arial"));
        var pictures = new[] { spec, spec with { Font = "Times New Roman" }, spec with { Font = "Courier New" }, spec with { Bold = true }, spec with { Italic = true } }
            .Select(s => TextRaster.Render(s).Picture.Id).ToList();
        check("text: font, bold and italic each change the picture", pictures.Distinct().Count() == pictures.Count);
        check("text: a font that is not installed still gives text", Ink(TextRaster.Render(spec with { Font = "No Such Font 123" }).Picture) > 100);

        var (lines, linesWidth, linesHeight) = TextRaster.Render(spec with { Text = "Ahoj\nAhoj\nAhoj" });
        check("text: three lines are three times as high, not wider", linesHeight > height * 2.4f && MathF.Abs(linesWidth - width) < 0.02f);
        string Shape(TextAlign a) => TextRaster.Render(spec with { Text = "I\nWWWWW", Align = a }).Picture.Id;
        check("text: left, centre and right differ", new[] { TextAlign.Left, TextAlign.Center, TextAlign.Right }.Select(Shape).Distinct().Count() == 3);

        foreach (string font in TextRaster.Fonts.Where(f => f is "Arial" or "Dubai" or "Segoe UI" or "Consolas" or "Gabriola"))
        {
            // Two lines of the same letters: what is added is the distance between lines.
            float one = TextRaster.Render(spec with { Text = "Hgjpq", Font = font }).Height, two = TextRaster.Render(spec with { Text = "Hgjpq\nHgjpq", Font = font }).Height;
            check($"text: lines of {font} are close, but do not touch ({(two - one) / one:0.00} of a line)", two - one > one * 1.0f && two - one < one * 1.2f);
        }
        foreach (string font in new[] { "Arial", "Dubai", "Consolas" }.Where(f => TextRaster.Fonts.Contains(f)))
        {
            Raster r = TextRaster.Render(spec with { Text = "gjpgjp\n\u010C\u017D\u0158\u010C", Font = font }).Picture;
            int empty = Enumerable.Range(4, r.Height - 8).Count(y => Enumerable.Range(0, r.Width).All(x => r.Pixels[(y * r.Width + x) * 4 + 3] == 0));
            check($"text: accents do not touch the line above in {font} ({empty} empty rows of {r.Height})", empty > r.Height / 60);
        }
        check("text: empty lines stay", TextRaster.Render(spec with { Text = "A\n\nA" }).Height > TextRaster.Render(spec with { Text = "A\nA" }).Height * 1.3f);
        var (outlined, outlinedWidth, _) = TextRaster.Render(spec with { Outline = 0.1f, OutlineColor = 0xFF0000FF });
        check("text: outline has its own colour and makes the decal larger", HasColor(outlined, 0, 0, 255) && HasColor(outlined, 255, 0, 0) && outlinedWidth > width + 0.08f);

        var (large, largeWidth, _) = TextRaster.Render(spec, 4f);
        check($"text: 4x larger gets a finer picture, same size in metres ({large.Width} px)", large.Width > plain.Width * 1.8f && MathF.Abs(largeWidth - width) < 0.02f);
        bool within = true;
        foreach (var (text, size) in new[] { ("W", 5f), (new string('W', 500), 5f), (string.Join('\n', Enumerable.Repeat("W", 20)), 5f), ("i", 0.02f) })
            foreach (float scale in new[] { 0.1f, 1f, 20f })
            {
                Raster r = TextRaster.Render(new TextSpec { Text = text, Size = size, Outline = 0.3f }, scale).Picture;
                within &= r.Width <= Raster.MaxSide && r.Height <= Raster.MaxSide && r.Width * r.Height <= Raster.MaxPixels;
            }
        check("text: every size stays within the memory limits", within);

        check("text: empty or invisible text gives a reason", Refused(() => TextRaster.Render(spec with { Text = " \n " })) != null
            && Refused(() => TextRaster.Render(spec with { Text = "\u200B" })) != null);
        TextSpec odd = new TextSpec { Text = "a\r\nb\tc\u0001" + new string('x', 600), Size = float.NaN, Outline = 99, Align = (TextAlign)7, Font = "" }.Clean();
        check("text: odd values are put right", odd.Text.StartsWith("a\nb    cx") && odd.Text.Length == TextSpec.MaxLength && odd.Size == 0.5f && odd.Outline == TextSpec.MaxOutline && odd.Align == TextAlign.Center && odd.Font == "Arial");
        check("text: colours", TextSpec.TryParseColor("#ff8000", out uint c) && c == 0xFFFF8000 && TextSpec.TryParseColor("80FF8000", out c) && c == 0x80FF8000
            && !TextSpec.TryParseColor("#12", out _) && !TextSpec.TryParseColor("red", out _) && TextSpec.FormatColor(0xFF0A0B0C) == "#0A0B0C");
    }

    public static void Pictures(Action<string, bool> check, string folder)
    {
        // Soft edge, and colours that must not change; a transparent pixel keeps its colour too.
        Raster source = Plain(300, 200, (x, y) => x < 100 ? 0x12345600u : x < 200 ? 0xC86432FFu : 0x3264C880u);
        string path = Path.Combine(folder, "logo.png");
        File.WriteAllBytes(path, source.ToPng());
        Raster read = ImageImport.Load(path, out string? note);
        check("png: size, colours and transparency come back exactly", read.Id == source.Id && note == null);
        check("png: shape is kept", ContentBuilder.NaturalSize(300, 200) is (1f, > 0.66f and < 0.67f) && ContentBuilder.NaturalSize(200, 400) == (0.5f, 1f));

        check("png: missing file", Refused(() => ImageImport.Load(Path.Combine(folder, "no.png"), out _)) is { } m1 && m1.Contains("does not exist"));
        check("png: a folder or a bad path", Refused(() => ImageImport.Load(folder, out _)) != null && Refused(() => ImageImport.Load("Q:\\<>|", out _)) != null);
        byte[] png = source.ToPng();
        check("png: empty file and text file", Refused(() => ImageImport.Decode([], out _)) != null && Refused(() => ImageImport.Decode("hello, this is not a picture"u8.ToArray(), out _)) != null);
        using (var jpeg = new MemoryStream())
        {
            using (var image = new Image<Rgba32>(20, 20)) image.SaveAsJpeg(jpeg);
            check("png: a JPEG with the wrong name", Refused(() => ImageImport.Decode(jpeg.ToArray(), out _)) is { } m && m.Contains("not a PNG"));
        }
        Jpgs(check, folder);
        // Cut off or changed anywhere: a reason or a picture, never another exception.
        var random = new Random(4);
        bool calm = true, cutRefused = true;
        for (int i = 0; i < 400; i++)
        {
            byte[] bad = (byte[])png.Clone();
            for (int k = 0; k < 1 + i % 5; k++) bad[random.Next(8, bad.Length)] = (byte)random.Next(256);
            try { ImageImport.Decode(bad, out _); } catch (ContentException) { } catch (Exception ex) { calm = false; Console.WriteLine($"     {ex.GetType().Name}: {ex.Message}"); }
            try { ImageImport.Decode(png[..random.Next(png.Length / 2)], out _); cutRefused = false; } catch (ContentException) { } catch (Exception ex) { calm = false; Console.WriteLine($"     {ex.GetType().Name}: {ex.Message}"); }
        }
        check("png: 400 damaged files never cause an unexpected error", calm);
        check("png: 400 files cut in half are all refused", cutRefused);
        byte[] huge = (byte[])png.Clone();
        BinaryPrimitives.WriteInt32BigEndian(huge.AsSpan(16), 60000);
        BinaryPrimitives.WriteInt32BigEndian(huge.AsSpan(20), 60000);
        BinaryPrimitives.WriteUInt32BigEndian(huge.AsSpan(29), Crc(huge.AsSpan(12, 17)));
        long before = GC.GetTotalAllocatedBytes();
        string? tooLarge = Refused(() => ImageImport.Decode(huge, out _));
        check($"png: 60000 x 60000 is refused before memory is used ({tooLarge})", tooLarge != null && tooLarge.Contains("too large") && GC.GetTotalAllocatedBytes() - before < 10_000_000);
        check("png: completely transparent is refused", Refused(() => ImageImport.Decode(Plain(8, 8, (_, _) => 0xFFFFFF00u).ToPng(), out _)) != null);

        using (var big = new Image<Rgba32>(9000, 900, new Rgba32(10, 200, 30, 255)))
        using (var bytes = new MemoryStream())
        {
            big.SaveAsPng(bytes);
            Raster small = ImageImport.Decode(bytes.ToArray(), out note);
            check($"png: 9000 x 900 is made smaller, same shape and colour ({note})", small is { Width: 8192, Height: 832 } && note != null && HasColor(small, 10, 200, 30));
        }

        // Texture: colours used as they are, smaller copies without dark edges.
        using var dds = new MemoryStream();
        Dds.Write(dds, source);
        byte[] file = dds.ToArray();
        var mips = Dds.Mips(source);
        check("texture: right header, size and number of copies", BinaryPrimitives.ReadInt32LittleEndian(file.AsSpan(128)) == 29
            && BinaryPrimitives.ReadInt32LittleEndian(file.AsSpan(16)) == 300 + 2 * Dds.Border && mips.Count == 9 && file.Length == 148 + mips.Sum(m => m.Pixels.Length));
        Raster white = Plain(64, 64, (x, _) => x < 31 ? 0xFFFFFFFFu : 0x00000000u);
        check("texture: a white shape has no dark edge in any copy", Dds.Mips(white).All(m => Enumerable.Range(0, m.Pixels.Length / 4).All(i => m.Pixels[i * 4] >= 254)));

        Raster red = source.Red(64);
        check("red preview: small, red, same transparency", red.Width == 64 && red.Pixels[3] == 0 && red.Pixels[(20 * 64 + 32) * 4] > 150 && red.Pixels[(20 * 64 + 32) * 4 + 1] < 60);
    }

    private static uint Crc(ReadOnlySpan<byte> data)
    {
        uint crc = 0xFFFFFFFF;
        foreach (byte b in data)
        {
            crc ^= b;
            for (int k = 0; k < 8; k++) crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320 : crc >> 1;
        }
        return ~crc;
    }

    public static void Caching(Action<string, bool> check, string folder)
    {
        Raster a = Plain(40, 30, (x, y) => (uint)(x * 6 << 24 | y * 8 << 16 | 0x40FF));
        (string one, string two) = (Path.Combine(folder, "one.png"), Path.Combine(folder, "two.png"));
        File.WriteAllBytes(one, a.ToPng());
        using (Image<Rgba32> image = Image.LoadPixelData<Rgba32>(a.Pixels, a.Width, a.Height))
            image.SaveAsPng(two, new SixLabors.ImageSharp.Formats.Png.PngEncoder { CompressionLevel = SixLabors.ImageSharp.Formats.Png.PngCompressionLevel.NoCompression });
        var written = new List<string>();
        DecalContent Load(string path) => ContentBuilder.Build(new ContentRequest { ImagePath = path }, r => written.Add(r.Id)).Content;
        DecalContent first = Load(one), second = Load($"\"{two}\"");
        check("cache: the same picture from two different files is one asset", new FileInfo(one).Length != new FileInfo(two).Length && ReferenceEquals(first.Asset, second.Asset));
        check("cache: a different picture is another one", DecalAsset.Of(Plain(40, 30, (_, _) => 0xFFu)).Id != first.Asset.Id);
        File.Delete(one);
        PreparedContent again = ContentBuilder.Build(new ContentRequest { Existing = first }, r => written.Add(r.Id));
        check("cache: a chosen picture can be used again after its file was deleted", ReferenceEquals(again.Content, first) && written[^2] == first.Asset.Id);
        check("cache: a deleted file gives a reason", Refused(() => Load(one)) != null);
        GC.KeepAlive(second);
    }

    /// <summary>In a method of its own, so that nothing on the stack keeps them alive.</summary>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static int MakeMany()
    {
        var all = Enumerable.Range(0, 50).Select(i => DecalAsset.Of(Plain(64, 64, (x, _) => (uint)(i * 5 << 24 | x << 16 | 0xFF)))).ToList();
        int alive = DecalAsset.Alive;
        GC.KeepAlive(all);
        return alive;
    }

    public static void Cleanup(Action<string, bool> check)
    {
        int most = MakeMany();
        for (int i = 0; i < 3; i++) { GC.Collect(); GC.WaitForPendingFinalizers(); }
        check($"clean-up: pictures nobody uses are freed ({most} -> {DecalAsset.Alive})", most >= 50 && DecalAsset.Alive == 0);
        TextRaster.Render(new TextSpec { Text = "warm up", Outline = 0.1f });
        using var self = Process.GetCurrentProcess();
        long handles = self.HandleCount, memory = self.PrivateMemorySize64;
        for (int i = 0; i < 300; i++) TextRaster.Render(new TextSpec { Text = $"Text {i} 日本 🚀", Outline = 0.1f, Size = 0.1f });
        GC.Collect();
        self.Refresh();
        check($"clean-up: 300 texts leave nothing behind (handles {handles} -> {self.HandleCount}, memory {(self.PrivateMemorySize64 - memory) >> 20:+0;-0;0} MB)",
            self.HandleCount < handles + 30 && self.PrivateMemorySize64 - memory < 80 << 20);
    }

    public static void Worker(Action<string, bool> check)
    {
        int runs = 0;
        var worker = new Latest<string, string>(s => { Interlocked.Increment(ref runs); Thread.Sleep(30); return s == "bad" ? throw new InvalidOperationException(s) : s + "!"; });
        string? Wait()
        {
            for (int i = 0; i < 200; i++)
            {
                if (worker.TryTake(out _, out string? result, out Exception? error)) return result ?? error!.Message;
                Thread.Sleep(10);
            }
            return null;
        }
        for (int i = 0; i < 20; i++) { worker.Post($"key {i}", 60); Thread.Sleep(5); }
        check($"worker: 20 fast keys give one result, the last ({runs} run)", worker.Busy && Wait() == "key 19!" && runs == 1 && !worker.Busy);
        worker.Post("old"); Thread.Sleep(10); worker.Post("new");
        check("worker: a result that was replaced meanwhile is dropped", Wait() == "new!" && !worker.TryTake(out _, out _, out _));
        worker.Post("bad");
        check("worker: an error is reported and the next request still works", Wait() == "bad" && Run("next") == "next!");
        worker.Post("cancelled"); worker.Cancel(); Thread.Sleep(80);
        check("worker: cancelled gives nothing", !worker.Busy && !worker.TryTake(out _, out _, out _));
        string? Run(string s) { worker.Post(s); return Wait(); }
    }

    /// <summary>A wrapped decal in a save, and next to it a flat one as earlier versions wrote it.</summary>
    private static void Wrapped(Action<string, bool> check)
    {
        SavedPatch Box(float x, bool masked = false) => new([x, 0, 0], [0, 0, 0, 1], [1, 1, .06f], .03f, .25f, masked, masked ? [1.2f, .1f, -.1f, 1.1f] : null);
        var flat = new SavedDecal { Asset = "a", Position = [1, 2, 3], Orientation = [0, 0, 0, 1], Size = [1, 1, .3f], Blocks = [[1, 2, 3], []], Cells = "x" };
        check("saving: the size of a picture on a slope must make sense", (flat with { Picture = [1, 2] }).IsUsable && !(flat with { Picture = [1] }).IsUsable && !(flat with { Picture = [0, 1] }).IsUsable && !(flat with { Picture = [float.NaN, 1] }).IsUsable);
        SavedDecal wrapped = flat with { Patches = [Box(0), Box(1, true)], Blocks = [[1, 2, 3], [1, 2, 3], [4, 5, 6]], PatchOfBlock = [0, 1, 1] };
        var pictures = new Dictionary<string, byte[]> { ["a"] = [1, 2, 3] };
        using var file = new MemoryStream();
        WorldFile.Write(file, new SavedWorld([flat, wrapped], new Dictionary<int, double[]>(), pictures));
        SavedWorld read = WorldFile.Read(file.ToArray(), out int skipped);
        check("save: a wrapped decal comes back with all its boxes", skipped == 0 && read.Decals.Count == 2 && read.Decals[1] is { Patches: [{ Masked: false }, { Masked: true, Position: [1f, 0f, 0f] }], PatchOfBlock: [0, 1, 1] });
        check("save: a flat decal is still flat", read.Decals[0] is { Patches: null, PatchOfBlock: null });
        string text = System.Text.Encoding.UTF8.GetString(file.ToArray());
        check("save: a flat decal is written as before", System.Text.RegularExpressions.Regex.Matches(text, "\"PatchOfBlock\"").Count == 1 && System.Text.RegularExpressions.Regex.Matches(text, "\"Patches\"").Count == 1);
        check("save: the format number is the old one, so saves of Phase 4 load and Phase 4 shows wrapped decals flat", WorldFile.Version == 1);
        var damaged = new[]
        {
            wrapped with { PatchOfBlock = null }, wrapped with { PatchOfBlock = [0, 1] }, wrapped with { PatchOfBlock = [0, 1, 2] }, wrapped with { PatchOfBlock = [0, -1, 1] },
            wrapped with { Patches = [] }, wrapped with { Patches = [Box(0), null!] }, wrapped with { Patches = [Box(0), Box(float.NaN)] }, wrapped with { Patches = null },
            wrapped with { Patches = [Box(0), Box(1) with { Orientation = [0, 0, 0, 0] }] },
        };
        check("save: damaged wrapped decals are noticed", wrapped.IsUsable && flat.IsUsable && !damaged.Any(d => d.IsUsable));

        // One block under two boxes, which then goes: one box is left with a part, the other with nothing.
        object edge = new(), top = new();
        var map = new CoverageMap<object>((x, y) => x > 0 ? (edge, 1) : y > 0 ? (edge, 0) : (top, 0));
        check("wrapped: a block under two surfaces is known on both", map.PatchesOn(edge).Order().SequenceEqual([0, 1]) && map.PatchesOn(top).SequenceEqual([0]) && map.Blocks.Count == 2);
        map.Remove(edge);
        check("wrapped: it goes; one surface is gone, the other keeps what is on its other block",
            !map.IsAlive(1) && map.HasCutsIn(1) && map.IsAlive(0) && map.HasCutsIn(0) && map.IsCut(-.3f, .3f) && !map.IsCut(-.3f, -.3f));
        var again = new CoverageMap<object>(map.SaveCells(), map.AllBlocks, map.Gone, map.Patches);
        check("wrapped: the same after saving and loading", again.SameAs(map) && !again.IsAlive(1) && again.IsAlive(0));
        check("wrapped: another hull is noticed", !map.SameAs(new CoverageMap<object>((x, y) => x > 0 ? (edge, 1) : (top, 0))));
        bool refused = false;
        try { _ = new CoverageMap<object>(map.SaveCells(), map.AllBlocks, [], [0]); } catch (InvalidDataException) { refused = true; }
        check("wrapped: damaged surfaces are noticed", refused);

        // One logical decal in the ledger, however many surfaces it has: all of them go exactly once.
        var watched = new HashSet<object>();
        int surfaces = 0;
        var ledger = new DecalLedger<object, int[]>(o => watched.Add(o), o => watched.Remove(o), d => surfaces -= d.Length);
        object grid = new();
        for (int i = 0; i < 1000; i++)
        {
            surfaces += 3;
            ledger.Add([1, 2, 3], grid, [edge, edge, top]);
            if (i % 2 == 0)
                ledger.RemoveFirst(_ => true, out _);
        }
        ledger.OwnerRemoved(edge);
        bool kept = ledger.Count == 500 && surfaces == 1500;
        ledger.OwnerRemoved(grid);
        check("wrapped: 1,000 placed, removed, block and ship destroyed: no surface left, nothing watched", kept && ledger.Count == 0 && surfaces == 0 && ledger.Watched == 0);
    }

    public static void Saving(Action<string, bool> check)
    {
        var blocks = Enumerable.Range(0, 4).Select(_ => new object()).ToArray();
        var map = new CoverageMap<object>((x, y) => MathF.Abs(x) > 0.45f ? null : blocks[(x > 0.1f ? 1 : 0) + (y > -0.2f ? 2 : 0)]);
        map.Remove(blocks[2]);
        string cells = map.SaveCells();
        List<object?> order = map.AllBlocks.ToList();
        var back = new CoverageMap<object>(cells, order, map.Gone);
        bool Same(CoverageMap<object> a, CoverageMap<object> b) => a.CutTexels(300, 200).AsSpan().SequenceEqual(b.CutTexels(300, 200));
        check($"save: coverage comes back exactly, with its cuts ({cells.Length} characters)", Same(map, back) && back.HasCuts && back.Blocks.Count == 3);
        back.Remove(blocks[1]); map.Remove(blocks[1]);
        check("save: a block removed after loading cuts the same part", Same(map, back) && back.Blocks.Count == 2);
        // Block 0 is not there any more when the world loads.
        order[0] = null;
        var missing = new CoverageMap<object>(cells, order, map.Gone.Append(0));
        map.Remove(order.Count > 0 ? map.AllBlocks[0]! : null!);
        check("save: a block missing after loading is cut", Same(map, missing) && missing.Blocks.Count == 1);
        bool refused = false;
        try { _ = new CoverageMap<object>("AAAA", order, []); } catch (InvalidDataException) { refused = true; }
        check("save: damaged coverage is noticed", refused);

        Wrapped(check);

        Raster logo = Plain(50, 20, (x, y) => (uint)(x * 5 << 24 | y * 12 << 16 | 0x80)), other = Plain(9, 9, (_, _) => 0x00FF00FFu);
        DecalAsset logoAsset = DecalAsset.Of(logo), otherAsset = DecalAsset.Of(other);
        var decal = new SavedDecal
        {
            Grid = 7, Asset = logoAsset.Id, Kind = ContentKind.Text, Name = "Žluťoučký 🚀", Text = new TextSpec { Text = "Ž\n🚀", Font = "Consolas", Outline = 0.1f },
            Position = [1.23456789f, -2, 3], Orientation = [0, 0.6f, 0, 0.8f], Size = [2, 0.8f, 0.3f], Front = 0.15f, FalloffZ = 0.1f, FalloffAngle = 0.52f,
            Icon = new IconSpec { Id = "skull", Color = 0x80FF0000, Outline = 0.2f }, Blocks = [[1, -2, 3], []], Gone = [1], Cells = cells,
        };
        SavedWorld world = new([decal, decal with { Position = [9, 9, 9] }, decal with { Grid = 8, Position = [5, 5, 5] }],
            new Dictionary<int, double[]> { [7] = [1e9 + 0.25, 2, 3] },
            new Dictionary<string, byte[]> { [logoAsset.Id] = logoAsset.Png, [otherAsset.Id] = otherAsset.Png });
        byte[] Bytes(SavedWorld w) { using var m = new MemoryStream(); WorldFile.Write(m, w); return m.ToArray(); }
        byte[] file = Bytes(world);
        SavedWorld read = WorldFile.Read(file, out int skipped);
        SavedDecal d = read.Decals[0];
        check("save: every value comes back exactly", skipped == 0 && read.Decals.Count == 3 && d.Grid == 7 && d.Name == decal.Name && d.Text == decal.Text && d.Icon == decal.Icon && d.Kind == decal.Kind
            && d.Position.SequenceEqual(decal.Position) && d.Orientation.SequenceEqual(decal.Orientation) && d.Size.SequenceEqual(decal.Size) && d.Front == decal.Front
            && d.FalloffZ == decal.FalloffZ && d.FalloffAngle == decal.FalloffAngle && d.Blocks[0].SequenceEqual(decal.Blocks[0]) && d.Blocks[1].Length == 0
            && d.Gone.SequenceEqual(decal.Gone) && d.Cells == cells && read.Grids[7][0] == 1e9 + 0.25);
        check("save: a picture three decals show is stored once, one nobody shows is not", read.Pictures.Count == 1 && read.Pictures.ContainsKey(logoAsset.Id));
        var (restored, picture) = DecalAsset.Restore(logoAsset.Id, read.Pictures[logoAsset.Id]);
        check("save: the picture comes back exactly, without the original file", picture.Id == logo.Id && ReferenceEquals(restored, logoAsset));
        check("save: a picture that is not what it claims is refused", Refused(() => DecalAsset.Restore(otherAsset.Id, logoAsset.Png)) != null);
        check("save: writing what was read gives the same file", Bytes(read).AsSpan().SequenceEqual(file));
        check("save: a world without decals", WorldFile.Read(Bytes(SavedWorld.Empty), out _).Decals.Count == 0);
        SavedWorld broken = world with { Decals = [decal, decal with { Size = [0, 1, 1] }, decal with { Asset = "unknown" }, decal with { Orientation = [9, 9, 9, 9] }] };
        check("save: decals that make no sense are skipped, the others stay", WorldFile.Read(Bytes(broken), out skipped).Decals.Count == 1 && skipped == 3);

        byte[] newer = (byte[])file.Clone();
        newer[8] = 2;
        check("save: a newer format is refused with a reason", Refused(() => WorldFile.Read(newer, out _)) is { } reason && reason.Contains("another version"));
        var random = new Random(9);
        bool calm = true;
        for (int i = 0; i < 400; i++)
        {
            byte[] bad = i % 2 == 0 ? file[..random.Next(file.Length)] : (byte[])file.Clone();
            if (i % 2 == 1) for (int k = 0; k < 3; k++) bad[random.Next(bad.Length)] = (byte)random.Next(256);
            try { WorldFile.Read(bad, out _); } catch (ContentException) { } catch (Exception ex) { calm = false; Console.WriteLine($"     {ex.GetType().Name}: {ex.Message}"); }
        }
        check("save: 400 damaged files never cause an unexpected error", calm);
    }

    public static void Sizes(Action<string, bool> check)
    {
        Directions(check);
        var a = new PreviewAdjust();
        a.Start(1f, 0.25f); a.Scale(5); a.Rotate(30);
        float factor = a.Factor;
        a.Reshape(2f, 0.25f);
        check("size: an edited text keeps scale and rotation", MathF.Abs(a.Factor - factor) < 1e-4f && MathF.Abs(a.Width - 2f * factor) < 1e-4f && a.Rotation == 30f);
        a.Reset();
        check("size: reset goes to the new content's own size", a.Width == 2f && a.Height == 0.25f && a.Rotation == 0f);
        a.Start(2f, 1f); a.Scale(3);
        (float w, float h) = (a.Width, a.Height);
        a.SetSize(5f, 0.4f); a.RestoreShape();
        check("size: Keep shape brings back shape and size from before the stretching", MathF.Abs(a.Width - w) < 1e-4f && MathF.Abs(a.Height - h) < 1e-4f);
        a.SetSize(4f, 2f); a.Stretch(4); a.RestoreShape();
        check("size: a size typed in the right shape counts as before the stretching", MathF.Abs(a.Width - 4f) < 1e-3f && MathF.Abs(a.Height - 2f) < 1e-3f);
        a.SetSize(3f, 99f);
        check("size: width and height can be set apart, within the limits", a.Width == 3f && a.Height == PreviewAdjust.MaxSize);
    }

    /// <summary>The preview's direction in line with the armor.</summary>
    public static void Directions(Action<string, bool> check)
    {
        static Vector3 V(float x, float y, float z) => Vector3.Normalize(new(x, y, z));
        var normals = new[] { V(1, 0, 0), V(-1, 0, 0), V(0, 0, 1), V(0, 0, -1), V(0, 1, 0), V(0, -1, 0), V(0.447f, -0.894f, 0), V(1, 1, 0), V(0, -1, 1) };
        // The player's body, turned every way, looking at each surface.
        bool upright = true, straight = true;
        var random = new Random(3);
        for (int i = 0; i < 2000; i++)
        {
            Quaternion body = Quaternion.Normalize(new(random.NextSingle() - 0.5f, random.NextSingle() - 0.5f, random.NextSingle() - 0.5f, random.NextSingle() - 0.5f));
            Vector3 n = normals[i % normals.Length], up = Vector3.Transform(Vector3.UnitY, body), forward = Vector3.Transform(-Vector3.UnitZ, body);
            if (Vector3.Dot(forward, n) > -0.2f)
                continue;       // cannot see it
            Vector3 theirs = DecalUp.For(forward, up, n), shown = DecalUp.OfGridNear(n, theirs), axis = DecalUp.OfGrid(n);
            upright &= Vector3.Dot(theirs, shown) > 0.707f;
            float along = MathF.Abs(Vector3.Dot(shown, axis));
            straight &= along is < 0.001f or > 0.999f;
        }
        check("direction: surface aligned is within 45 degrees of upright from every side", upright);
        check("direction: and always in line with the armor", straight);
        Vector3 roof = Vector3.UnitY, ahead = -Vector3.UnitZ;
        Vector3 At(float degrees) => Vector3.Transform(ahead, Quaternion.CreateFromAxisAngle(roof, degrees * MathF.PI / 180));
        Vector3 now = DecalUp.OfGridNear(roof, ahead);
        int turns = 0;
        for (int i = 0; i < 200; i++)
        {
            Vector3 next = DecalUp.OfGridNear(roof, At(45 + (i % 2 == 0 ? 3 : -3)), now);
            turns += Vector3.Dot(next, now) < 0.9f ? 1 : 0;
            now = next;
        }
        check($"direction: no flicker halfway between two ({turns} turns)", turns <= 1);
        check("direction: turns once it is clearly past halfway", Vector3.Dot(DecalUp.OfGridNear(roof, At(60), ahead), ahead) < 0.1f
            && Vector3.Dot(DecalUp.OfGridNear(roof, At(180), ahead), ahead) < -0.99f);
    }

    private static void Jpgs(Action<string, bool> check, string folder)
    {
        // Left half red, right half blue; upright, if the camera says so.
        byte[] Jpg(int width, int height, ushort turned)
        {
            using var image = new Image<Rgba32>(width, height);
            for (int y = 0; y < height; y++)
                for (int x = 0; x < width; x++)
                    image[x, y] = x < width / 2 ? new Rgba32(220, 20, 20) : new Rgba32(20, 20, 220);
            image.Metadata.ExifProfile = new();
            image.Metadata.ExifProfile.SetValue(SixLabors.ImageSharp.Metadata.Profiles.Exif.ExifTag.Orientation, turned);
            using var file = new MemoryStream();
            image.SaveAsJpeg(file, new SixLabors.ImageSharp.Formats.Jpeg.JpegEncoder { Quality = 95 });
            return file.ToArray();
        }
        string Put(string at, byte[] file) { Directory.CreateDirectory(Path.GetDirectoryName(at)!); File.WriteAllBytes(at, file); return at; }
        static bool Near(Raster r, int x, int y, int red, int blue)
        {
            int at = (y * r.Width + x) * 4;
            return Math.Abs(r.Pixels[at] - red) < 12 && Math.Abs(r.Pixels[at + 2] - blue) < 12 && r.Pixels[at + 3] == 255;
        }
        string flat = Put(Path.Combine(folder, "flat.jpg"), Jpg(320, 200, 1));
        var (picture, png, note) = ImageImport.Read(flat);
        check("jpg: size and colours, nothing is transparent", (picture.Width, picture.Height, note) == (320, 200, null) && Near(picture, 40, 100, 220, 20) && Near(picture, 280, 100, 20, 220));
        check("jpg: it is stored as a PNG, exactly as shown", PngFile.SizeOf(png) == (320, 200) && DecalAsset.Restore(picture.Id, png).Picture.Id == picture.Id);
        Raster upright = ImageImport.Load(Put(Path.Combine(folder, "phone.JPEG"), Jpg(320, 200, 6)), out _);
        check("jpg: a photo taken upright stands upright", (upright.Width, upright.Height) == (200, 320) && Near(upright, 100, 40, 220, 20) && Near(upright, 100, 280, 20, 220));
        check("jpg: also one that is called PNG", ImageImport.Load(Put(Path.Combine(folder, "wrong.png"), Jpg(320, 200, 1)), out _).Id == picture.Id);
        check("jpg: a text file with that name", Refused(() => ImageImport.Load(Put(Path.Combine(folder, "text.jpg"), "no picture"u8.ToArray()), out _)) is { } m && m.Contains("PNG or JPG"));
        var random = new Random(8);
        bool calm = true;
        byte[] good = Jpg(64, 48, 6);
        for (int i = 0; i < 300; i++)
        {
            byte[] bad = i % 3 == 0 ? good[..random.Next(good.Length)] : (byte[])good.Clone();
            for (int k = 0; k < 6 && bad.Length > 0; k++) bad[random.Next(bad.Length)] = (byte)random.Next(256);
            string at = Put(Path.Combine(folder, "bad.jpg"), bad);
            try { ImageImport.Read(at); }
            catch (ContentException) { }
            catch (Exception ex) { calm = false; Console.WriteLine(ex); }
            ImageImport.CanBe(at, 64, 48);
        }
        check("jpg: 300 damaged ones give a reason or a picture", calm);

        var library = new PictureLibrary(Path.Combine(folder, "JpgLibrary"), _ => { });
        string kept = library.Add(flat, png);
        check("jpg: Add pictures keeps it", library.All() is [{ Name: "flat" }] && ImageImport.Load(kept, out _).Id == picture.Id && library.Add(flat, ImageImport.Read(flat).Png) == kept);
        foreach (var (name, side) in new[] { ("copied.jpg", 6), ("one.jpeg", 1), ("browser.JFIF", 1) })
            Put(Path.Combine(folder, "JpgLibrary", name), Jpg(name == "copied.jpg" ? 640 : 128, 96, (ushort)side));
        Put(Path.Combine(folder, "JpgLibrary", "notes.txt"), "x"u8.ToArray());
        check("jpg: files copied into the library folder appear", library.All().Select(p => p.Name).Order().SequenceEqual(["browser", "copied", "flat", "one"]));
        string outside = Put(Path.Combine(folder, "elsewhere.jpg"), Jpg(640, 96, 6));
        check("jpg: one that was copied there is not added again", library.Add(outside, ImageImport.Read(outside).Png) == Path.Combine(folder, "JpgLibrary", "copied.jpg") && library.All().Count == 4);
        check("jpg: its small picture and another name", SavedDesign.Thumbnail(Path.Combine(folder, "JpgLibrary", "copied.jpg"), 180, 120) is { Width: < 30, Height: 120 }
            && library.Rename(Path.Combine(folder, "JpgLibrary", "copied.jpg"), "photo") is var renamed && Path.GetFileName(renamed) == "photo.jpg");

        // A photo of 12 megapixels.
        var noise = new Random(3);
        using var photo = new Image<Rgba32>(4000, 3000);
        for (int y = 0; y < 3000; y++)
            for (int x = 0; x < 4000; x++)
                photo[x, y] = new Rgba32((byte)(x / 16 + noise.Next(12)), (byte)(y / 12 + noise.Next(12)), (byte)((x + y) / 28));
        string big = Path.Combine(folder, "photo.jpg");
        photo.SaveAsJpeg(big);
        long started = Environment.TickCount64;
        var (large, largePng, _) = ImageImport.Read(big);
        check($"jpg: a photo of 12 megapixels, {new FileInfo(big).Length >> 10} KB, is stored as {large.Width} x {large.Height}, {largePng.Length >> 10} KB in {Environment.TickCount64 - started} ms", (large.Width, large.Height) == Raster.SizeFor(4000, 3000) && largePng.Length < ImageImport.MaxStored);
    }

    private static void AddingSeveral(Action<string, bool> check, string temp)
    {
        check("choosing: what Windows gives for one file, several and none", FileDialog.Chosen("C:\\a b\\c.png\0\0\0") is ["C:\\a b\\c.png"]
            && FileDialog.Chosen("C:\\a\0x.png\0y z.png\0\0old") is ["C:\\a\\x.png", "C:\\a\\y z.png"] && FileDialog.Chosen("D:\\\0x.png\0y.png\0\0") is ["D:\\x.png", "D:\\y.png"]
            && FileDialog.Chosen("\0\0\0").Count == 0);

        string root = Path.Combine(temp, "Many"), from = Path.Combine(temp, "ManyFrom");
        Directory.CreateDirectory(from);
        var library = new PictureLibrary(root, _ => { });
        string File_(string name, uint color, int side = 64)
        {
            string path = Path.Combine(from, name);
            File.WriteAllBytes(path, Plain(side, side, (_, _) => color).ToPng());
            return path;
        }
        var log = new List<string>();
        PictureImport Add(IReadOnlyList<string> paths, string? folder)
        {
            var import = new PictureImport(library, paths, folder, l => { lock (log) log.Add(l); });
            import.Work.Wait();
            return import;
        }
        library.CreateFolder("Znaky");
        string a = File_("a.png", 0xFF0000FF), b = File_("b.png", 0x00FF00FF), c = File_("c.png", 0x0000FFFF), twin = File_("twin.png", 0xFF0000FF), bad = Path.Combine(from, "bad.png");
        File.WriteAllText(bad, "no picture");
        PictureImport three = Add([b, c, a], "Znaky");
        check("several: all are in the open folder, in order", library.Pictures("Znaky").Select(p => p.Name).SequenceEqual(["a", "b", "c"]) && three is { Running: false, Done: 3 } && three.Result() == ("3 pictures added.", false));
        check("several: the same pictures again stay once", Add([a, b, twin], null).Result() == ("0 pictures added. 3 already in the library.", false) && library.All().Count == 3);
        string d = File_("d.png", 0xFF00FFFF);
        PictureImport mixed = Add([bad, d, Path.Combine(from, "missing.png")], null);
        check($"several: one that is broken or gone does not stop the others ({mixed.Result().Text})", library.All("d").Count == 1 && mixed.Result().Problem && mixed.Result().Text.StartsWith("2 of 3 not added:")
            && mixed.Result().Text.Contains("bad.png") && log.Any(l => l.Contains("missing.png")));
        check("several: the same picture twice in one go is kept once", Add([File_("e.png", 0x123456FF), File_("f.png", 0x123456FF)], null).Result().Text == "1 picture added. 1 already in the library.");
        Add([File_("g.png", 0x223456FF)], "Smazaná");
        check("several: a folder that is gone does not come back", library.All("g").Count == 1 && library.Folders() is ["Znaky"]);

        // Copied into it by Windows while something else is added.
        using (var copying = new FileStream(Path.Combine(root, "copying.png"), FileMode.Create, FileAccess.Write, FileShare.None))
        {
            copying.SetLength(File.ReadAllBytes(d).Length);
            check("several: a file that is still being copied into the library does not stop it", Add([File_("h.png", 0x323456FF)], null).Result().Text == "1 picture added.");
        }
        int seen = library.Look();
        check("outside: nothing changed", library.Look() == seen);
        File.Copy(a, Path.Combine(root, "Znaky", "from Windows.png"));
        int copied = library.Look();
        Directory.CreateDirectory(Path.Combine(root, "Nová"));
        check("outside: a copied file and a new folder are noticed", copied != seen && library.Look() != copied && library.Pictures("Znaky").Count == 4);
        check("outside: the place of a folder, or of the library", library.Place("Znaky") == Path.Combine(root, "Znaky") && library.Place(null) == root && library.Place("..") == root
            && new PictureLibrary(Path.Combine(temp, "NoneYet")).Place(null) is var made && Directory.Exists(made));

        // Equal sizes have to be compared: each picture of the library only once.
        string[] many = Enumerable.Range(0, 60).Select(i => File_($"m{i:00}.png", (uint)(i * 4 << 24 | 0x5A5AFF), 512)).ToArray();
        long started = Environment.TickCount64;
        string result = Add(many, "Nová").Result().Text;
        check($"several: 60 pictures of one size ({Environment.TickCount64 - started} ms)", result == "60 pictures added." && Environment.TickCount64 - started < 15000);
    }

    public static void Library(Action<string, bool> check, string temp)
    {
        string root = Path.Combine(temp, "Library"), outside = Path.Combine(temp, "Můj znak.png");
        var library = new PictureLibrary(root, path => { if (Directory.Exists(path)) Directory.Delete(path, true); else File.Delete(path); });
        check("library: empty at first, nothing is made on disk", library.All().Count == 0 && library.Folders().Count == 0 && !Directory.Exists(root));
        Raster one = Plain(30, 20, (x, _) => (uint)(x * 8 << 24 | 0xFF)), two = Plain(20, 20, (_, y) => (uint)(y * 8 << 16 | 0xFF));
        File.WriteAllBytes(outside, one.ToPng());
        PreparedContent Load(string path, string? folder = null) => ContentBuilder.Build(new ContentRequest { ImagePath = path, Folder = folder }, _ => { }, library);
        PreparedContent first = Load(outside);
        check("library: a chosen picture is kept with its name", library.All() is [{ Name: "Můj znak" }] && first.LibraryPath == library.All()[0].Path);
        Load(outside);
        check("library: the same picture again is not kept twice", library.All().Count == 1);
        File.Delete(outside);
        check("library: it can be chosen after the original was deleted", Load(first.LibraryPath!).Content.Asset.Id == one.Id && library.All().Count == 1);

        check("library: a folder", library.CreateFolder(" Frakce ") == "Frakce" && library.Folders() is ["Frakce"]);
        foreach (string bad in new[] { "", "  ", "a/b", "a\\b", "..", ".", "C:", "con", "x.", "frakce", new string('x', 61) })
            check($"library: folder name '{(bad.Length > 20 ? "61 letters" : bad)}' is refused", Refused(() => library.CreateFolder(bad)) != null);
        string moved = library.Move(first.LibraryPath!, "Frakce");
        check("library: moved into the folder", library.Pictures("Frakce") is [{ Name: "Můj znak" }] && File.Exists(moved) && !File.Exists(first.LibraryPath) && library.All().Count == 1);
        File.WriteAllBytes(outside, two.ToPng());
        PreparedContent second = Load(outside, "Frakce");
        check("library: a new picture goes to the open folder, the same name gets a number", library.Pictures("Frakce").Count == 2 && Path.GetFileName(second.LibraryPath) == "Můj znak (2).png");
        check("library: moved out again", library.Pictures("Frakce").Count == 2 && library.Move(second.LibraryPath!, null) is var back && Path.GetDirectoryName(back) == root);

        check("library: nothing outside of it can be moved or removed", Refused(() => library.Move(outside, null)) != null
            && Refused(() => { library.Remove(outside); return 0; }) != null && Refused(() => { library.Remove(Path.Combine(root, "..", "Můj znak.png")); return 0; }) != null
            && new[] { "", ".", "..", "Frakce\\..", "..\\Library" }.All(f => Refused(() => { library.RemoveFolder(f); return 0; }) != null) && File.Exists(outside) && Directory.Exists(root));
        int version = library.Version;
        library.RemoveFolder("Frakce");
        check("library: a removed folder takes its pictures along, the others stay", library.Folders().Count == 0 && library.All().Count == 1 && library.Version > version);
        check("library: a decal keeps its picture when the library's is removed", first.Content.Asset.Decode().Id == one.Id);

        AddingSeveral(check, temp);
        File.WriteAllText(Path.Combine(root, "broken.png"), "not a picture");
        string gone = library.Rename(library.All("znak")[0].Path, "Zelený");
        check("library: renamed, also when only the case changes", library.All("zelen") is [{ Name: "Zelený" }] && Path.GetFileName(library.Rename(gone, "ZELENÝ")) == "ZELENÝ.png"
            && library.All("zelen") is [{ Name: "ZELENÝ" }]);
        check("library: a used or impossible name is refused", Refused(() => library.Rename(library.All("zelen")[0].Path, "Broken")) != null && Refused(() => library.Rename(library.All("zelen")[0].Path, "a/b")) != null);
        library.CreateFolder("jedna"); library.CreateFolder("dva");
        check("library: a folder is renamed, also when only the case changes", library.RenameFolder("jedna", "Tři") == "Tři" && library.RenameFolder("dva", "DVA") == "DVA" && library.Folders() is ["DVA", "Tři"]
            && Refused(() => library.RenameFolder("DVA", "tři")) != null);
        library.RemoveFolder("DVA"); library.RemoveFolder("Tři");

        var written = new List<string>();
        var cache = new PictureCache(r => { lock (written) written.Add(r.Id); }, _ => { });
        cache.Want(library.All().Select(p => ((object)p.Name, (Func<Raster>)(() => SavedDesign.Thumbnail(p.Path, 90, 60)))).ToList());
        for (int i = 0; i < 200 && !library.All().All(p => cache.TryGet(p.Name, out _)); i++) Thread.Sleep(10);
        check("library: thumbnails, and none for a damaged file", library.All().Count == 2 && library.All().All(p => cache.TryGet(p.Name, out SheetPart? part) && part == null == (p.Name == "broken")) && written.Count == 1);
        Sheets(check);
        using (File.Open(library.All().First(p => p.Name != "broken").Path, FileMode.Open, FileAccess.Read, FileShare.None))
            check("library: a locked file gives a reason", Refused(() => { library.Remove(library.All().First(p => p.Name != "broken").Path); return 0; }) != null);
        File.WriteAllText(Path.Combine(temp, "blocked"), "");
        PreparedContent unkept = ContentBuilder.Build(new ContentRequest { ImagePath = outside }, _ => { }, new PictureLibrary(Path.Combine(temp, "blocked")));
        check("library: when it cannot be written, the picture works and the player is told", unkept.Content.Asset.Id == two.Id && unkept.Note != null);
    }

    /// <summary>The window's small pictures share files: each file takes one of the game's 8192 places for textures.</summary>
    private static void Sheets(Action<string, bool> check)
    {
        var files = new Dictionary<string, Raster>();
        var log = new List<string>();
        PictureCache New() { files.Clear(); return new(r => { lock (files) files[r.Id] = r; }, l => { lock (log) log.Add(l); }); }
        bool Wait(PictureCache cache, IEnumerable<int> keys) => SpinWait.SpinUntil(() => keys.All(k => cache.TryGet(k, out _)), 30_000);
        Raster Plain(int key, int width, int height)
        {
            var pixels = new byte[width * height * 4];
            for (int i = 0; i < pixels.Length; i += 4)
                (pixels[i], pixels[i + 1], pixels[i + 2], pixels[i + 3]) = ((byte)key, (byte)(key >> 8), 7, 255);
            return new Raster(width, height, pixels);
        }
        // Whether every picture is where it is said to be, and nothing else within a pixel of it.
        bool Right(PictureCache cache, int key, int width, int height)
        {
            if (!cache.TryGet(key, out SheetPart? at) || at == null || (at.Part.Width, at.Part.Height) != (width, height))
                return false;
            Raster sheet = files[at.Sheet];
            for (int y = Math.Max(at.Part.Y - 1, 0); y < Math.Min(at.Part.Y + height + 1, sheet.Height); y++)
                for (int x = Math.Max(at.Part.X - 1, 0); x < Math.Min(at.Part.X + width + 1, sheet.Width); x++)
                {
                    bool inside = x >= at.Part.X && x < at.Part.X + width && y >= at.Part.Y && y < at.Part.Y + height;
                    int i = (y * sheet.Width + x) * 4;
                    if (inside ? sheet.Pixels[i] != (byte)key || sheet.Pixels[i + 1] != (byte)(key >> 8) || sheet.Pixels[i + 3] != 255 : sheet.Pixels[i + 3] != 0)
                        return false;
                }
            return at.Part.X >= 0 && at.Part.Y >= 0 && at.Part.X + width <= sheet.Width && at.Part.Y + height <= sheet.Height;
        }

        var all = New();
        const int icons = 7188, batch = 72;
        // As the window does it: the next ones once the player has scrolled to them.
        bool done = true;
        for (int from = 0; from < icons; from += batch)
        {
            int[] keys = Enumerable.Range(from, Math.Min(batch, icons - from)).ToArray();
            all.Want(keys.Select(k => ((object)k, (Func<Raster>)(() => Plain(k, 80, 80)))).ToList());
            done &= Wait(all, keys);
        }
        check($"sheets: all {icons} icons take {files.Count} places instead of {icons}", done && files.Count is > 0 and <= 110 && Enumerable.Range(0, icons).All(k => Right(all, k, 80, 80)));

        // A player's folder: 2464 pictures, 380 MB. Shown all at once, as the window does it, with files of that size.
        string folder = Directory.CreateTempSubdirectory("decalstudio-library-").FullName;
        try
        {
            var random = new Random(2464);
            string[] paths = Enumerable.Range(0, 12).Select(i =>
            {
                int side = 200 + i * 5;
                var noise = new byte[side * side * 4];
                random.NextBytes(noise);
                string path = Path.Combine(folder, i + ".png");
                File.WriteAllBytes(path, new Raster(side, side - i * 8, noise.AsSpan(0, side * (side - i * 8) * 4).ToArray()).ToPng());
                return path;
            }).ToArray();
            const int count = 2464;
            // Each another picture: equal sheets are one file.
            static Raster Marked(Raster picture, int key)
            {
                var pixels = (byte[])picture.Pixels.Clone();
                (pixels[0], pixels[1]) = ((byte)key, (byte)(key >> 8));
                return new Raster(picture.Width, picture.Height, pixels);
            }
            var library = New();
            var time = Stopwatch.StartNew();
            library.Want(Enumerable.Range(0, count).Select(k => ((object)k, (Func<Raster>)(() => Marked(SavedDesign.Thumbnail(paths[k % 12], 180, 120), k)))).ToList());
            bool shown = SpinWait.SpinUntil(() => library.TryGet(0, out _), 10_000);
            double start = time.Elapsed.TotalSeconds;
            bool ready = Wait(library, Enumerable.Range(0, count));
            check($"sheets: a library of {count} pictures of {paths.Average(p => new FileInfo(p).Length) / 1024:0} KB takes {files.Count} places, the first are shown after {start:0.0} s, all after {time.Elapsed.TotalSeconds:0.0} s",
                shown && ready && files.Count is > 0 and <= 80 && Enumerable.Range(0, count).All(k => library.TryGet(k, out SheetPart? part) && part != null));
        }
        finally { Directory.Delete(folder, true); }

        var mixed = New();
        (int Width, int Height) Sized(int k) => k % 50 == 0 ? (1500, 300) : k % 50 == 1 ? (1024, 1024) : (20 + k * 37 % 160, 20 + k * 53 % 100);
        mixed.Want(Enumerable.Range(0, 400).Select(k => ((object)k, (Func<Raster>)(() => Sized(k) is var s ? Plain(k, s.Width, s.Height) : null!))).ToList());
        bool finished = Wait(mixed, Enumerable.Range(0, 400));
        check($"sheets: 400 pictures of all sizes in {files.Count} files, each whole and apart from the others", finished && Enumerable.Range(0, 400).All(k => Right(mixed, k, Sized(k).Width, Sized(k).Height)) && files.Count < 45);

        var slow = New();
        slow.Want(Enumerable.Range(0, 60).Select(k => ((object)k, (Func<Raster>)(() => { Thread.Sleep(30); return Plain(k, 180, 120); }))).ToList());
        var clock = Stopwatch.StartNew();
        bool soon = SpinWait.SpinUntil(() => slow.TryGet(0, out _), 10_000) && !slow.TryGet(59, out _);
        double first = clock.Elapsed.TotalSeconds;
        check($"sheets: slow ones are shown bit by bit, the first after {first:0.0} s, all in {(Wait(slow, Enumerable.Range(0, 60)) ? files.Count : -1)} files", soon && files.Count is > 1 and <= 6 && Enumerable.Range(0, 60).All(k => Right(slow, k, 180, 120)));

        var failing = new PictureCache(_ => throw new IOException("disk full"), l => { lock (log) log.Add(l); });
        failing.Want([(1, () => Plain(1, 10, 10)), (2, () => throw new ContentException("damaged")), (3, () => Plain(3, 10, 10))]);
        bool none = Wait(failing, [1, 2, 3]) && new[] { 1, 2, 3 }.All(k => failing.TryGet(k, out SheetPart? part) && part == null);
        failing.ForgetFailures();
        check("sheets: what cannot be made or written is left out and can be tried again", none && log.Any(l => l.Contains("disk full")) && !failing.TryGet(1, out _));
    }

    public static void Icons(Action<string, bool> check)
    {
        var clock = Stopwatch.StartNew();
        int count = IconPack.All.Count;
        check($"icons: {count} in the pack, read in {clock.ElapsedMilliseconds} ms, the first is a star", count > 7000 && IconPack.All[0].Id == "star");
        string First(string text) => IconPack.Search(text).FirstOrDefault()?.Id ?? "";
        check("icons: search by name, part of a name, several words, other names", First("skull") == "skull" && First("rock laun") == "rocket-launch" && First("STAR") == "star"
            && IconPack.Search("nuclear").Any(i => i.Id == "nuke") && IconPack.Search("zzzz").Count == 0);
        clock.Restart();
        for (int i = 0; i < 20; i++) IconPack.Search("arr" + (char)('a' + i));
        check($"icons: a search takes {clock.ElapsedMilliseconds / 20.0:0.0} ms", clock.ElapsedMilliseconds < 1000);
        // Every icon can be drawn, has something in it, and fits in its box.
        int bad = 0;
        clock.Restart();
        Parallel.ForEach(IconPack.All, icon =>
        {
            try
            {
                Raster r = IconRaster.Square(icon.Path, 24, 0xFFFFFFFF);
                if (Ink(r) is < 4 or > 576) { Interlocked.Increment(ref bad); Console.WriteLine($"     {icon.Id}: ink {Ink(r)}"); }
            }
            catch (Exception ex) { Interlocked.Increment(ref bad); Console.WriteLine($"     {icon.Id}: {ex.Message}"); }
        });
        check($"icons: all can be drawn ({clock.ElapsedMilliseconds} ms)", bad == 0);
        var (picture, width, height) = IconRaster.Render(new IconSpec { Id = "circle", Color = 0xFFFF0000 });
        double filled = Ink(picture) / (double)(picture.Width * picture.Height);
        check($"icons: a circle is round, 1 m and in its colour ({width:0.000} x {height:0.000} m, {filled:0.000} filled)", MathF.Abs(width - 1) < 0.02f && MathF.Abs(height - 1) < 0.02f
            && Math.Abs(filled - Math.PI / 4) < 0.02 && HasColor(picture, 255, 0, 0) && picture.Pixels[3] == 0);
        var (outlined, outlinedWidth, _) = IconRaster.Render(new IconSpec { Id = "circle", Outline = 0.1f, OutlineColor = 0xFF0000FF });
        check("icons: an outline has its own colour and makes it larger", HasColor(outlined, 0, 0, 255) && HasColor(outlined, 255, 255, 255) && outlinedWidth > width + 0.1f);
        var look = new IconSpec { Id = "eye", Color = 0xFFE04020, Outline = 0.1f, OutlineColor = 0xFF2040E0 };
        check($"icons: white pictures in its colours look like the finished one ({Difference(IconRaster.Render(look, 0.5f).Picture, IconRaster.Masks(look, 0.5f), look.Color, look.OutlineColor):0.00} of 255)",
            Difference(IconRaster.Render(look, 0.5f).Picture, IconRaster.Masks(look, 0.5f), look.Color, look.OutlineColor) < 1);
        var words = new TextSpec { Text = "Ahoj\nsvěte", Size = 0.2f, Color = 0xFF20C060, Outline = 0.08f, OutlineColor = 0xFF000000 };
        check($"text: the same ({Difference(TextRaster.Render(words).Picture, TextRaster.Masks(words), words.Color, words.OutlineColor):0.00} of 255)",
            Difference(TextRaster.Render(words).Picture, TextRaster.Masks(words), words.Color, words.OutlineColor) < 1);
        check("icons: the white pictures do not depend on the colour, so nothing is loaded again", IconRaster.Masks(look).Fill.Id == IconRaster.Masks(look with { Color = 0xFF00FF00 }).Fill.Id
            && IconRaster.Masks(look with { Outline = 0 }).Outline == null);
        Masks large = IconRaster.Masks(look, 20f);
        check($"icons: they are no larger than the window needs ({large.Fill.Width}x{large.Fill.Height})", large.Fill.Width <= ContentBuilder.PreviewWidth && large.Fill.Height <= ContentBuilder.PreviewHeight);
        check("icons: larger gets a finer picture", IconRaster.Render(new IconSpec(), 4f).Picture.Width > IconRaster.Render(new IconSpec()).Picture.Width * 1.8f);
        PreparedContent made = ContentBuilder.Build(new ContentRequest { Icon = new IconSpec { Id = "rocket-launch" } }, _ => { });
        check("icons: as a decal", made.Content is { Kind: ContentKind.Icon, Name: "Rocket launch", Icon.Id: "rocket-launch", Drawn: true });
        check("icons: one that does not exist gives a reason", Refused(() => IconRaster.Render(new IconSpec { Id = "no-such" })) != null);
    }

    public static void Designs(Action<string, bool> check, string temp)
    {
        var library = new PictureLibrary(Path.Combine(temp, "Designs"), File.Delete);
        library.CreateFolder("Lodě");
        var text = new SavedDesign { Text = new TextSpec { Text = "R-01\nŽ", Font = "Consolas", Color = 0xFF112233, Outline = 0.1f }, Width = 3f, Height = 0.5f, Scale = 2f };
        string path = library.Save(text, "R-01", "Lodě");
        check("saved: exactly the same when read", SavedDesign.Load(path) == text && library.Pictures("Lodě") is [{ Name: "R-01", Editable: true }]);
        check("saved: a used name is refused, but its own may be replaced", Refused(() => library.Save(text, "r-01", "Lodě")) != null
            && library.Save(text with { Width = 4f }, "R-01", "Lodě", path) == path && SavedDesign.Load(path).Width == 4f && library.All().Count == 1);
        check("saved: a new name is suggested", library.Suggest("R-01", "Lodě") == "R-01 (2)" && library.Suggest("R/01…", null) == "R_01");
        string moved = library.Rename(library.Move(path, null), "Číslo");
        check("saved: moved and renamed like a picture", Path.GetFileName(moved) == "Číslo.decal" && library.Pictures(null) is [{ Name: "Číslo" }]);

        PreparedContent made = ContentBuilder.Build(new ContentRequest { ImagePath = moved }, _ => { }, library);
        check("saved: as a decal, with its size, still a text", made.Content is { Kind: ContentKind.Text, Text.Text: "R-01\nŽ", Scale: 2f } && made.Size == (4f, 0.5f) && made.LibraryPath == moved && made.FromLibrary);
        Raster small = SavedDesign.Thumbnail(moved, 180, 120);
        check("saved: a small picture", small.Width <= 180 && small.Height <= 120 && Ink(small) > 100);
        string icon = library.Save(new SavedDesign { Icon = new IconSpec { Id = "skull" }, Width = 1f, Height = 1f }, "Lebka", null);
        check("saved: an icon", ContentBuilder.Build(new ContentRequest { ImagePath = icon }, _ => { }, library).Content is { Kind: ContentKind.Icon, Icon.Id: "skull" });

        foreach (string bad in (string[])["", "{}", "null", "[1]", "{\"Text\":{\"Text\":\"a\"},\"Width\":-1,\"Height\":1}", "{\"Text\":{},\"Icon\":{},\"Width\":1,\"Height\":1}"])
        {
            File.WriteAllText(icon, bad);
            check($"saved: a damaged file gives a reason ({bad})", Refused(() => SavedDesign.Load(icon)) != null);
        }

        // Sizes: what is edited keeps the player's size, what comes from the library brings its own.
        PreparedContent Text(string t, float scale = 1f) => ContentBuilder.Build(new ContentRequest { Text = new TextSpec { Text = t }, Scale = scale }, _ => { });
        var adjust = new PreviewAdjust();
        PreparedContent first = Text("AB"), longer = Text("ABAB");
        adjust.Start(first.Content.Width, first.Content.Height);
        adjust.SetSize(adjust.Width * 2, adjust.Height * 2);
        float height = adjust.Height;
        adjust.Take(first, longer);
        check("sizes: a longer text keeps the height of its letters", MathF.Abs(adjust.Height - height) < 0.03f && MathF.Abs(adjust.Factor - 2f) < 0.01f);
        adjust.Take(longer, made);
        check("sizes: a saved decal has the size it was saved with", adjust.Width == 4f && adjust.Height == 0.5f);
        PreparedContent finer = ContentBuilder.Build(new ContentRequest { Text = made.Content.Text, Scale = 4f, LibraryPath = moved }, _ => { }, library);
        adjust.Take(made, finer);
        check("sizes: drawn again in finer detail it keeps it", finer.Size == null && MathF.Abs(adjust.Width - 4f) < 0.05f && MathF.Abs(adjust.Height - 0.5f) < 0.02f);
        check("saved: still from the library when its file is gone", ContentBuilder.Build(new ContentRequest { Existing = made.Content }, _ => { }, library).FromLibrary && !first.FromLibrary);
        adjust.Take(finer, first);
        check("sizes: back to the text being edited: its own size", MathF.Abs(adjust.Factor - 1f) < 0.001f);

        // A placed decal that is picked up, to change or copy it.
        {
            var spec = new TextSpec { Text = "R-7", Color = 0xFF224466, Outline = 0.05f };
            PreparedContent large = ContentBuilder.Build(new ContentRequest { Text = spec, Scale = 3f }, _ => { });
            SavedDecal Placed(PreparedContent p, float w, float h) => new() { Asset = p.Content.Asset.Id, Kind = p.Content.Kind, Name = p.Content.Name, Text = p.Content.Text, Icon = p.Content.Icon, Size = [w, h, 0.3f] };
            PreparedContent PickUp(PreparedContent p, float w, float h) => ContentBuilder.Build(ContentRequest.For(Placed(p, w, h), p.Content.Asset), _ => { }, library);
            var (w, h) = (large.Content.Width * 3f, large.Content.Height * 3f);
            PreparedContent letters = PickUp(large, w, h);
            check($"picked up: a text is the same text, as sharp as it was, and can be changed (scale {letters.Content.Scale}, {letters.Content.Asset.Width}x{letters.Content.Asset.Height} for {large.Content.Asset.Width}x{large.Content.Asset.Height})", letters.Content.Text == large.Content.Text && !letters.FromLibrary && MathF.Abs(letters.Content.Scale - 3f) < 0.03f
                && letters.Content.Asset.Width == large.Content.Asset.Width && letters.Content.Asset.Height == large.Content.Asset.Height);
            adjust.Rotate(30f);
            adjust.Take(first, letters);
            check("picked up: in the size it was placed with, also when another text was in hand", adjust.Width == w && adjust.Height == h && adjust.Rotation == 0f && MathF.Abs(adjust.Factor - 3f) < 0.03f);
            PreparedContent stretched = PickUp(large, w * 2f, h);
            SavedDecal onSlope = Placed(large, w * 1.4142f, h) with { Picture = [w, h] };
            check("picked up: one whose first box lies on a slope is as large as its picture", ContentRequest.For(onSlope, large.Content.Asset).Size == (w, h));
            check("... it keeps what tells it apart when it loses a part, and another has its own", ReferenceEquals((onSlope with { Gone = [1] }).Mark, onSlope.Mark) && !ReferenceEquals(Placed(large, w, h).Mark, onSlope.Mark));
            adjust.Take(letters, stretched);
            check($"picked up: also a stretched one (scale {stretched.Content.Scale}, {adjust.Width} x {adjust.Height} for {w * 2f} x {h})", adjust.Width == w * 2f && adjust.Height == h && MathF.Abs(stretched.Content.Scale - 6f) < 0.06f);
            PreparedContent endless = PickUp(large, 13f, 0.06f);
            adjust.Take(stretched, endless);
            check("picked up: one beyond the limits of resizing keeps its shape", adjust.Width == 13f && adjust.Height == 0.06f);
            adjust.Stretch(1);
            bool stays = adjust.Width == 13f;
            adjust.Stretch(-1);
            check("sizes: its width does not jump when it is changed", stays && MathF.Abs(adjust.Width - 13f / 1.1f) < 0.001f);
            adjust.Take(endless, stretched);
            {
                adjust.Rotate(30f); adjust.Stretch(2);
                PreviewAdjust.State kept = adjust.Keep();
                int version = adjust.Version;
                adjust.Take(stretched, first); adjust.Scale(3); adjust.Rotate(60f);
                bool other = adjust.Keep() != kept;
                adjust.Restore(kept);
                bool restored = adjust.Keep() == kept && adjust.Version > version;
                adjust.Take(stretched, stretched with { Size = null });
                check("sizes: going back brings the size, stretching and rotation back", other && restored && adjust.Keep() == kept);
                adjust.Take(first, stretched);
            }
            // To change the placed decal itself.
            {
                PreparedContent own = ContentBuilder.Build(ContentRequest.ForEdit(Placed(large, w, h), large.Content.Asset), _ => { }, library);
                check("edit: a text keeps its very picture, and is still a text", ReferenceEquals(own.Content.Asset, large.Content.Asset) && own.Content.Text == large.Content.Text && !own.FromLibrary && own.LibraryPath == null);
                check($"edit: ... and knows how finely it is drawn (scale {own.Content.Scale})", MathF.Abs(own.Content.Scale - 3f) < 0.03f && MathF.Abs(own.Content.Width - large.Content.Width) < 0.01f);
                var of = new PreviewAdjust();
                of.Start(1f, 1f);
                of.Take(first, own);
                check("edit: it starts in the size it was placed with", of.Width == w && of.Height == h && of.Rotation == 0f);
                of.Rotate(30f);
                PreparedContent changed = ContentBuilder.Build(new ContentRequest { Text = spec with { Text = "R-77" }, Scale = of.Factor }, _ => { });
                of.TakeOver(own, changed);
                check("edit: a longer text keeps the height of its letters and the rotation", MathF.Abs(of.Height - h) < 0.05f && of.Width > w * 1.1f && of.Rotation == 30f);
                float roomX = of.Width, roomY = of.Height;
                PreparedContent wide = ContentBuilder.Build(new ContentRequest { Existing = new DecalContent(ContentKind.Image, large.Content.Asset, null, "wide.png", 1f, 0.1f), Size = (5f, 0.5f) }, _ => { });
                of.TakeOver(changed, wide);
                check("edit: another picture fits into the room of the one before, in its own shape, also if it has a size of its own", of.Width <= roomX + 0.001f && of.Height <= roomY + 0.001f
                    && (MathF.Abs(of.Width - roomX) < 0.001f || MathF.Abs(of.Height - roomY) < 0.001f) && MathF.Abs(of.Width / of.Height - 10f) < 0.01f && of.Rotation == 30f);
                of.Stretch(2);
                roomX = of.Width;
                of.TakeOver(wide, wide);
                check("edit: one of the same shape stays as stretched as it is", of.Width == roomX);
                ContentRequest recolored = ContentRequest.ForEdit(Placed(large, w, h), large.Content.Asset).InColor(0xFF0000);
                check("edit: in another colour it is drawn anew", recolored.Existing == null && recolored.Text!.Color == 0xFFFF0000 && !recolored.FromLibrary);
                SavedDecal photo = Placed(large, w, h) with { Text = null, Kind = ContentKind.Image };
                check("edit: a picture is the one kept with the decal", ContentRequest.ForEdit(photo, large.Content.Asset) is { FromLibrary: true, Existing: { Drawn: false } p } && ReferenceEquals(p.Asset, large.Content.Asset));
            }
            PreparedContent red = ContentBuilder.Build(ContentRequest.For(Placed(large, w * 2f, h), large.Content.Asset).InColor(0xFF0000) with { Scale = adjust.Factor, Size = null }, _ => { });
            adjust.Rotate(45f);
            adjust.Take(stretched, red);
            check("picked up: another colour changes neither size nor rotation", red.Content.Text!.Color == 0xFFFF0000 && adjust.Width == w * 2f && adjust.Height == h && adjust.Rotation == 45f);
            PreparedContent skull = PickUp(ContentBuilder.Build(new ContentRequest { Icon = new IconSpec { Id = "skull" } }, _ => { }), 2f, 2f);
            check("picked up: an icon stays that icon", skull.Content.Icon!.Id == "skull" && skull.Size == (2f, 2f) && !skull.FromLibrary);
            Raster plain = Plain(40, 30, (x, y) => (uint)(x * 6 << 24 | y * 8 << 16 | 0x41FF));
            var picture = new PreparedContent(new DecalContent(ContentKind.Image, DecalAsset.Of(plain), null, "gone.png", 1f, 0.75f), "", plain, null);
            PreparedContent again = PickUp(picture, 4f, 3f);
            adjust.Take(red, again);
            check("picked up: a picture does not need its file", ReferenceEquals(again.Content.Asset, picture.Content.Asset) && again.Content is { Name: "gone.png", Width: 1f, Height: 0.75f } && adjust.Width == 4f && adjust.Height == 3f && adjust.Factor == 4f);
        }

        // Colours
        var random = new Random(1);
        bool same = true;
        for (int i = 0; i < 20000; i++)
        {
            uint color = 0xFF000000 | (uint)random.Next(0x1000000);
            var (h, s, v) = SE2DecalStudio.Ui.Hsv.From(color);
            same &= SE2DecalStudio.Ui.Hsv.ToArgb(h, s, v) == color;
        }
        check("colors: to the wheel and back without change", same && SE2DecalStudio.Ui.Hsv.ToArgb(120, 1, 1) == 0xFF00FF00 && SE2DecalStudio.Ui.Hsv.ToArgb(0, 0, 0) == 0xFF000000);
    }
}
