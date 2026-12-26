using System.Numerics;
using SE2DecalStudio;
using SE2DecalStudio.Content;

/// <summary>Screens and lamps that a decal keeps clear of.</summary>
internal static class ClearTests
{
    private const int Side = CoverageMap<string>.Side;

    public static void Run(Action<string, bool> report)
    {
        Shapes(report);
        Materials(report);
        Coverage(report);
        Saved(report);
    }

    private static void Shapes(Action<string, bool> report)
    {
        ClearArea square = Area(1f, new(-.1f, -.1f), new(.1f, -.1f), new(.1f, .1f), new(-.1f, .1f));
        report($"clear: a square of a fifth takes {Count(square)} of {square.Side} x {square.Side} cells", Count(square) is >= 51 * 51 and <= 53 * 53);
        report("... around the middle", square.At(0, 0) && square.At(.099f, -.099f) && !square.At(.106f, 0) && !square.At(0, -.106f));
        report("clear: the larger the picture, the finer: about 5 mm, on 10 m 1 cm", new[] { .3f, 1f, 2f, 4f, 10f }.Select(m => ClearArea.For(m).Side).SequenceEqual([256, 256, 512, 1024, 1024]) && ClearArea.For(10f, 512).Side == 512);
        ClearArea exact = Area(10f, new(-.25f, 0), new(.25f, 0), new(.25f, .125f), new(-.25f, .125f));
        report("... one that ends right between two cells takes no more", Count(exact) == 512 * 128);
        report("clear: a lamp smaller than a cell is not missed", Area(1f, new(.2011f, .1f), new(.2013f, .1f), new(.2012f, .1002f)) is var tiny && Count(tiny) == 1 && tiny.At(.2012f, .1001f));
        report("... nor one seen from its side", Count(Area(1f, new(-.2f, 0), new(.2f, 0), new(.2f, 0))) == 104);
        report("... nor one across the border of the picture", Count(Area(1f, new(.45f, 0), new(.9f, 0), new(.9f, .3f))) is > 10 and < 200);
        report("... but one beside the picture is", !Area(1f, new(.6f, 0), new(.9f, 0), new(.9f, .3f)).Any && !Area(1f).Any && !Area(1f, new(.4f, .45f), new(.9f, .45f), new(.9f, .3f), new(.6f, .1f)).At(.4f, .3f));

        // Against a plain look at many points, for shapes of any direction.
        var random = new Random(5);
        bool all = true, tight = true, halved = true, coarse = true;
        for (int n = 0; n < 300; n++)
        {
            Vector2 at = new(random.NextSingle() - .5f, random.NextSingle() - .5f);
            Vector2[] shape = [at, at + Off(), at + Off()];
            ClearArea area = Area(n % 3 == 0 ? 1f : n % 3 == 1 ? 2f : 10f, shape), half = area.Side > ClearArea.Coarsest ? area.Halved() : area;
            for (int i = 0; i < 200; i++)
            {
                (float u, float v) = (random.NextSingle(), random.NextSingle());
                (u, v) = u + v > 1f ? (1f - u, 1f - v) : (u, v);
                Vector2 p = shape[0] + (shape[1] - shape[0]) * u + (shape[2] - shape[0]) * v;
                if (MathF.Abs(p.X) > .499f || MathF.Abs(p.Y) > .499f)
                    continue;
                all &= area.At(p.X, p.Y);
                halved &= half.At(p.X, p.Y);
                coarse &= area.In(CutMap.Nearest(p.X, Side), CutMap.Nearest(p.Y, Side), Side - 1).Any;
            }
            float size = MathF.Abs((shape[1].X - shape[0].X) * (shape[2].Y - shape[0].Y) - (shape[2].X - shape[0].X) * (shape[1].Y - shape[0].Y)) / 2f * area.Side * area.Side;
            float round = ((shape[1] - shape[0]).Length() + (shape[2] - shape[1]).Length() + (shape[0] - shape[2]).Length()) * area.Side;
            tight &= Count(area) <= size + round * 1.5f + 4f;
        }
        report("clear: 300 triangles: every point of them is taken", all && halved && coarse);
        report("... and hardly anything else", tight);

        Vector3[] tilted = [new(0, 0, -.1f), new(1, 0, .1f), new(1, 1, .1f), new(0, 1, -.1f)];
        report("clear: only the part in the decal's depth", ClearShape.Within(tilted, .05f) is { Count: 4 } part && part.All(p => p.X is > .499f and < .751f && p.Z is >= -1e-5f and <= .0501f));
        report("... nothing above or below it", ClearShape.Within(tilted.Select(p => p with { Z = 1 }), .5f).Count == 0 && ClearShape.Within(tilted.Select(p => p with { Z = -1 }), .5f).Count == 0);

        static int Count(ClearArea area) => Enumerable.Range(0, area.Side).Sum(y => area.Row(y).ToArray().Sum(System.Numerics.BitOperations.PopCount));
        static ClearArea Area(float size, params Vector2[] shape)
        {
            ClearArea area = ClearArea.For(size);
            area.Add(shape);
            return area;
        }
        Vector2 Off() => new((random.NextSingle() - .5f) * .4f, (random.NextSingle() - .5f) * .4f);
    }

    private static void Materials(Action<string, bool> report)
    {
        // As they are in the game's files.
        (string Kind, string? Name, float? Brightness)[] glowing =
        [
            ("LCDMaterialDefinition", "LCDScreen_Off_1.67", 10), ("LCDMaterialDefinition", null, null), ("PBRMaterialDefinition", "Display01", 80), ("PBRMaterialDefinition", "Display01_LessEmissive", 2),
            ("PBRMaterialDefinition", "Terminal", 80), ("PBRMaterialDefinition", "BlackScreen", 0), ("PBRMaterialDefinition", "EmissiveOff", 0), ("PBRMaterialDefinition", "EmissiveGreen", 80), ("PBRMaterialDefinition", "EmissiveClean_Off", 1),
            ("PBRMaterialDefinition", "DynamicIndicator", 0), ("PBREmissiveMaterialDefinition", "SubspaceCoreDormant", 1.5f), ("ColorIndicatorMaterialDefinition", "LightBulbColorIndicator", null), ("PBRParallaxMaterialDefinition", "AtlasButton01", 10),
            ("PBRMaterialDefinition", null, 40), ("ColorIndicatorMaterialDefinition", "IndicatorHydrogenOff", null),
        ];
        (string, string?, float?)[] plain =
        [
            ("PBRMaterialDefinition", "PaintedMetalColorable", 1), ("PBRMaterialDefinition", "BrushedMetal", 1), ("PBRParallaxMaterialDefinition", "AtlasDecal_Trims03", 50), ("PBRParallaxMaterialDefinition", "Greeble01", 20),
            ("PBRTransparentMaterialDefinition", "TuberackLiquid", 5), ("PBRTransparentMaterialDefinition", "WindowGlass_Cockpit", 0), ("PBRMaterialDefinition", null, 1), ("PBRMaterialDefinition", null, null), ("TilingArmorMaterialDefinition", "ArmorConstruction01Tiled", null),
        ];
        report("clear: screens, displays, buttons and lamps are known, also while they are off", glowing.All(m => GlowingMaterial.Is(m.Kind, m.Name, m.Brightness)));
        report("... metal, trims and glass are none", !plain.Any(m => GlowingMaterial.Is(m.Item1, m.Item2, m.Item3)));
    }

    private static CoverageMap<string> Two() => new((x, y) => x < 0f ? ("a", 0) : ("b", 1), []);
    private static Vector2[] Lamp(float x, float y, float r = .05f) => [new(x - r, y - r), new(x + r, y - r), new(x + r, y + r), new(x - r, y + r)];
    private static bool Cut(CutMap cuts, float x, float y, int side = 256) => cuts.Texels(side, side, true)[Math.Clamp((int)((.5f - y) * side), 0, side - 1) * side + Math.Clamp((int)((x + .5f) * side), 0, side - 1)];

    private static void Coverage(Action<string, bool> report)
    {
        CoverageMap<string> map = Two();
        map.KeepClear(1, Lamp(.3f, .2f), 1f);
        report("clear: the patch over the lamp has a hole there, masked or not", Cut(map.Cuts(1, true), .3f, .2f) && Cut(map.Cuts(1, false), .3f, .2f) && !Cut(map.Cuts(0, false), .3f, .2f) && Cut(map.Cuts(0, true), .3f, .2f));
        report("... its edge is where the lamp ends", Cut(map.Cuts(1, true), .26f, .2f) && !Cut(map.Cuts(1, true), .23f, .2f) && !Cut(map.Cuts(1, true), .3f, .27f) && Cut(map.Cuts(1, true), .345f, .245f));
        report("... and nowhere else", !Cut(map.Cuts(1, true), .4f, -.3f) && !Cut(map.Cuts(0, true), -.3f, .2f));
        report("... that is no lost block", map.HasClear && !map.HasCuts && map.Gone.Count == 0 && map.Blocks.Count == 2 && map.IsAlive(0) && map.IsAlive(1));
        report("... the crosshair does not find the decal there", map.IsHidden(.3f, .2f) && !map.IsHidden(.4f, -.3f) && !map.Areas().Any(a => a.X1 < .3f && a.X2 > .3f && a.Y1 < .2f && a.Y2 > .2f));
        map.KeepClear(1, Lamp(-.3f, 0), 1f);
        report("clear: where another patch shows, the box over the lamp is cut all the same", map.AllBlocks.Count == 2 && Cut(map.Cuts(1, false), -.3f, 0) && !Cut(map.Cuts(0, false), -.3f, 0) && !map.IsHidden(-.3f, 0));
        // As on a door: a strip in a groove, which the measuring says is on nothing.
        CoverageMap<string> groove = new((x, y) => MathF.Abs(x) < .06f ? default : ("door", 0), []);
        groove.KeepClear(0, Lamp(0, .2f, .02f), 1f);
        report("clear: a lamp in a groove that belongs to no box", groove.HasClear && Cut(groove.Cuts(0, false), 0, .2f) && !Cut(groove.Cuts(0, false), 0, -.2f) && Cut(groove.Cuts(0, true), 0, .2f));
        CoverageMap<string> edge = new((x, y) => x < 0 ? ("door", 0) : default, []);
        edge.KeepClear(0, [new(.001f, -.5f), new(.05f, -.5f), new(.05f, .5f), new(.001f, .5f)], 1f);
        report("... a masked box does not reach over it either", Cut(edge.Cuts(0, true), .006f, 0) && !Cut(edge.Cuts(0, true), -.02f, 0));
        report("clear: the damaged block fades around it, and the hole stays", map.Fade("b", .5f) && Cut(map.Cuts(1, true), .3f, .2f) && map.Cuts(1, true).Faded(256, 256)![128 * 256 + 200] == 128 && map.Fade("b", 1f) && !map.IsFadedIn(1));
        report("clear: when the block goes, its whole part goes", map.Remove("b") && !map.IsAlive(1) && map.IsAlive(0) && Cut(map.Cuts(1, true), .4f, -.3f));

        CoverageMap<string> screen = new((x, y) => ("tv", 0), []);
        screen.KeepClear(0, Lamp(0, 0, .5f), 1f);
        report("clear: only a screen: nothing would show", !screen.ShowsAnything() && screen.HasClear && !screen.HasCuts && map.ShowsAnything());

        // While the preview moves the same is drawn from rectangles.
        var random = new Random(5);
        foreach (string kind in new[] { "nothing", "a lamp", "everything", "noise", "the border" })
        {
            var cells = new bool[Side * Side];
            for (int i = 0; i < cells.Length; i++)
                cells[i] = kind switch { "everything" => true, "noise" => random.Next(3) == 0, "a lamp" => i % Side is > 90 and < 100 && i / Side is > 20 and < 60, "the border" => i % Side is 0 or Side - 1 || i / Side is 0 or Side - 1, _ => false };
            var cuts = new CutMap(cells, Side);
            const int size = 1024;
            bool[] cut = cuts.Texels(size, size);
            var areas = cuts.Shown(size);
            byte[] times = Painted(areas, size);
            report($"clear: {kind} left out, {areas.Count} rectangles, every pixel once or not at all", areas.All(a => a.X1 < a.X2 && a.Y1 < a.Y2) && !times.Where((t, i) => t != (cut[i] ? 0 : 1)).Any());
        }

        // The same with lamps, which are cut much finer than the parts of blocks.
        foreach (float metres in new[] { 1f, 2f, 10f })
        {
            var area = ClearArea.For(metres);
            for (int n = 0; n < 40; n++)
            {
                Vector2 at = new(random.NextSingle() - .5f, random.NextSingle() - .5f), along = new(random.NextSingle() * .1f - .05f, random.NextSingle() * .1f - .05f), across = new Vector2(-along.Y, along.X) * .2f;
                area.Add([at, at + along, at + along + across, at + across]);
            }
            var cells = new bool[Side * Side];
            for (int i = 0; i < cells.Length; i++)
                cells[i] = i % Side > 100 && i / Side > 70;
            var cuts = new CutMap(cells, Side, null, area);
            const int size = 1024;
            bool[] cut = cuts.Texels(size, size), lamps = new CutMap(new bool[Side * Side], Side, null, area).Texels(size, size), small = cuts.Texels(300, 300);
            var (areas, fewer) = (cuts.Shown(size), cuts.Shown(size, 700, 300));
            byte[] times = Painted(areas, size), less = Painted(fewer, size);
            report($"clear: 40 lamps on {metres:0} m, {areas.Count} rectangles, every pixel once or not at all", !times.Where((t, i) => t != (cut[i] ? 0 : 1)).Any());
            long started = System.Diagnostics.Stopwatch.GetTimestamp();
            for (int i = 0; i < 20; i++)
                cuts.Shown(size, 700, 500);
            report($"... with {fewer.Count}, in {System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds / 20:0.00} ms, nothing is painted over either", fewer.Count <= areas.Count && !less.Where((t, i) => t > 1 || t == 1 && cut[i]).Any() && fewer.All(a => new[] { a.X1, a.X2, a.Y1, a.Y2 }.All(e => e % 2 == 0)));
            report("... nor in a small picture", !lamps.Where((c, i) => c && !small[i / size * 300 / size * 300 + i % size * 300 / size]).Any());
        }

        static byte[] Painted(List<(int X1, int Y1, int X2, int Y2)> areas, int size)
        {
            var times = new byte[size * size];
            foreach (var (x1, y1, x2, y2) in areas)
                for (int y = y1; y < y2; y++)
                    for (int x = x1; x < x2; x++)
                        times[y * size + x]++;
            return times;
        }

        // What the last test in the game showed: a border as wide as the lamp itself.
        CoverageMap<string> star = new((x, y) => ("door", 0), []);
        star.KeepClear(0, Lamp(.0013f, .1007f, .004f), 10f);
        bool[] around = star.Cuts(0, false).Texels(2000, 2000, true);
        int free = around.Count(c => c);
        report($"clear: a lamp of 8 cm under a picture of 10 m: {Math.Sqrt(free) * .5:0.0} cm stay free", Math.Sqrt(free) * .5 is >= 8 and <= 11);

        // On a door leaf, together with the pieces.
        CoverageMap<string> door = new((x, y) => (x < 0f ? "wall" : "leaf", 0), []);
        door.KeepClear(0, Lamp(.3f, 0), 1f);
        PartSplit<string>? split = PartSplit<string>.Of(door, 1, b => b == "leaf" ? "door" : null);
        report("clear: a leaf with a lamp is still one piece", split is { Parts.Count: 1 } && split.Coverage.HasClear && Cut(split.Coverage.Cuts(1, true), .3f, 0) && !Cut(split.Coverage.Cuts(1, true), .3f, .2f) && !Cut(split.Coverage.Cuts(0, true), -.3f, 0));
    }

    private static void Saved(Action<string, bool> report)
    {
        CoverageMap<string> map = Two();
        map.KeepClear(1, Lamp(.3f, .2f), 1f);
        SavedPatch box = new([0, 0, 0], [0, 0, 0, 1], [1, 1, .1f], .05f, .5f, false);
        var decal = new SavedDecal
        {
            Grid = 1, Asset = "a", Name = "n", Position = [0, 0, 0], Orientation = [0, 0, 0, 1], Size = [1, 1, .1f], Front = .05f, FalloffZ = .5f, FalloffAngle = 1, Blocks = [[1, 2, 3], [4, 5, 6]],
            Cells = map.SaveCells(), Patches = [box, box], PatchOfBlock = [.. map.Patches], KeptClear = map.SaveClear(2),
        };
        using var file = new MemoryStream();
        WorldFile.Write(file, new SavedWorld([decal, decal with { KeptClear = null }], new Dictionary<int, double[]>(), new Dictionary<string, byte[]> { ["a"] = [1, 2, 3] }));
        SavedWorld read = WorldFile.Read(file.ToArray(), out int skipped);
        report("clear: saved and loaded", skipped == 0 && read.Decals is [{ KeptClear: [null, not null] }, { KeptClear: null }] && read.Decals[0].IsUsable);
        report("... a decal without is written as before", System.Text.Encoding.UTF8.GetString(file.ToArray()).Split("\"KeptClear\"").Length == 2 && WorldFile.Version == 1);
        SavedDecal back = read.Decals[0];
        var again = new CoverageMap<string>(back.Cells, map.AllBlocks, back.Gone, back.PatchOfBlock, back.KeptClear);
        report("... the hole is where it was", again.SameAs(map) && Cut(again.Cuts(1, false), .3f, .2f) && !again.SameAs(new CoverageMap<string>(back.Cells, map.AllBlocks, back.Gone, back.PatchOfBlock)));
        report("... nonsense in the file does no harm", !new CoverageMap<string>(back.Cells, map.AllBlocks, [], back.PatchOfBlock, [null, "nonsense", "AAAA", "", "300:AAAA", "256:AAAA", "x:y", "256:", "1:2:3"]).HasClear);

        CoverageMap<string> large = Two();
        for (int i = 0; i < 60; i++)
            large.KeepClear(1, Lamp(i % 10 * .04f + .05f, i / 10 * .1f - .3f, .007f), 10f);
        string?[] fine = large.SaveClear(2)!;
        report($"clear: 60 lamps on 10 m take {fine[1]!.Length} letters in the save", fine[1]!.Length < 4000 && new CoverageMap<string>(large.SaveCells(), large.AllBlocks, [], large.Patches, fine).SameAs(large));

        // As the versions before wrote it: a bit for each of the coarse cells.
        var bits = new byte[(Side * Side + 7) / 8];
        for (int y = 80; y <= 90; y++)
            for (int x = 100; x <= 110; x++)
                bits[(y * Side + x) / 8] |= (byte)(1 << (y * Side + x) % 8);
        using var packed = new MemoryStream();
        using (var deflate = new System.IO.Compression.DeflateStream(packed, System.IO.Compression.CompressionLevel.Optimal, true))
            deflate.Write(bits);
        var before = new CoverageMap<string>(back.Cells, map.AllBlocks, [], back.PatchOfBlock, [null, Convert.ToBase64String(packed.ToArray())]);
        report("clear: a save from before is still read, the hole is where it was", before.HasClearIn(1) && !before.HasClearIn(0) && Cut(before.Cuts(1, false), 105 / 128f - .5f, 85 / 128f - .5f)
            && Cut(before.Cuts(1, false), 99.7f / 128 - .5f, 79.7f / 128 - .5f) && !Cut(before.Cuts(1, false), 99.2f / 128 - .5f, 85 / 128f - .5f) && !Cut(before.Cuts(1, false), 105 / 128f - .5f, 90.8f / 128 - .5f));
    }
}
