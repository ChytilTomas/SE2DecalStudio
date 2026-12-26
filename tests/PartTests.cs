using SE2DecalStudio;
using SE2DecalStudio.Content;

/// <summary>Decals on moving parts of blocks, such as door leaves: who has which piece, and what is saved.</summary>
internal static class PartTests
{
    public static void Run(Action<string, bool> check)
    {
        // A door between two walls. The leaves count as blocks of their own while the preview measures.
        static string At(float x) => x < -0.3f ? "wall" : x < 0f ? "door/left" : x < 0.3f ? "door/right" : "door";
        static string? BlockOf(string s) => s.Contains('/') ? string.Intern(s[..s.IndexOf('/')]) : null;
        var measured = new CoverageMap<string>((x, y) => At(x));
        string before = Describe(measured);
        PartSplit<string>? split = PartSplit<string>.Of(measured, 1, BlockOf);
        check("parts: each leaf has a patch of its own", split is { Parts.Count: 2 } && split.Parts.Select(p => p.Part).Order().SequenceEqual(["door/left", "door/right"]) && split.Parts.All(p => p is { Block: "door", Box: 0 }));
        if (split == null)
            return;
        CoverageMap<string> door = split.Coverage;
        int left = 1 + split.Parts.ToList().FindIndex(p => p.Part == "door/left"), right = 3 - left;
        check("parts: the hull keeps the rest", door.PatchAt(-.4f, 0) == 0 && door.PatchAt(.4f, 0) == 0 && door.PatchAt(-.15f, .2f) == left && door.PatchAt(.15f, -.2f) == right);
        check("parts: the decal only knows real blocks", door.Blocks.Order().SequenceEqual(["door", "wall"]) && door.PatchesOn("door").Order().SequenceEqual([0, 1, 2]) && door.PatchesOn("wall").SequenceEqual([0]));
        check("parts: what the preview measured stays as it was", Describe(measured) == before && measured.Blocks.Count == 4);

        // Opened, each leaf takes its own half along and nothing of the other's; the hull does not show it behind them.
        check("parts: a leaf shows only its own piece", Shown(door, left, -.15f) && !Shown(door, left, .15f) && !Shown(door, left, -.4f) && Shown(door, right, .15f) && !Shown(door, right, -.15f));
        check("parts: the hull does not show it behind them", Shown(door, 0, -.4f) && Shown(door, 0, .4f) && !Shown(door, 0, -.15f) && !Shown(door, 0, .15f));
        int nothing = Enumerable.Range(0, 200).Count(i => (i / 200f - .5f) is var x && !Shown(door, 0, x) && !Shown(door, left, x) && !Shown(door, right, x));
        check($"parts: closed, no gap between the pieces ({nothing})", nothing == 0);
        check("parts: the areas to highlight go with their pieces", door.Areas().Select(a => a.Patch).Distinct().Order().SequenceEqual([0, 1, 2]));

        door.Fade("door", .5f);
        check("parts: a damaged door fades with its leaves, the wall does not", door.IsFadedIn(left) && door.IsFadedIn(right) && Left(door, 0, -.4f) == 255 && Left(door, left, -.15f) is > 100 and < 150);
        door.Fade("door", 1f);
        door.Remove("door");
        check("parts: without the door its leaves have nothing", !door.IsAlive(left) && !door.IsAlive(right) && door.IsAlive(0) && door.HasCutsIn(left) && !Shown(door, 0, .4f) && Shown(door, 0, -.4f));
        check("parts: removing it changed nothing about what was measured", Describe(measured) == before && !measured.HasCuts);

        // Wrapped over an edge: the same leaf under two boxes has two pieces.
        var edge = new CoverageMap<string>((x, y) => (y > .1f ? "wall" : "door/left", x < 0f ? 0 : 1), []);
        PartSplit<string>? over = PartSplit<string>.Of(edge, 2, BlockOf);
        check("parts: a leaf under two boxes has two pieces", over is { Parts.Count: 2 } && over.Parts.Select(p => p.Box).Order().SequenceEqual([0, 1]) && over.Coverage.PatchAt(-.3f, .3f) == 0 && over.Coverage.PatchAt(.3f, .3f) == 1
            && over.Coverage.PatchAt(-.3f, -.3f) is >= 2 and var low && over.Coverage.PatchAt(.3f, -.3f) is >= 2 and var other && low != other);
        check("parts: none on plain hull", PartSplit<string>.Of(new CoverageMap<string>((x, y) => "wall"), 1, BlockOf) == null);

        // Numbers in the save and back.
        int[] boxes = over!.Parts.Select(p => p.Box).ToArray(), patches = over.Coverage.Patches.ToArray();
        int[] boxOf = PartNumbers.BoxOfBlock(patches, 2, boxes), partOf = PartNumbers.PartOfBlock(patches, 2);
        check("parts: numbers come back from a save", PartNumbers.Patches(boxOf, partOf, 2).SequenceEqual(patches) && boxOf.All(b => b is 0 or 1));
        check("parts: numbers of a flat decal come back", PartNumbers.Patches(null, [-1, 0, 1], 1).SequenceEqual([0, 1, 2]));
        var (shared, bare) = PartNumbers.Of(patches, 2, boxes);
        check("parts: boxes that share know it", shared.SequenceEqual([true, true]) && bare.SequenceEqual([false, false]));
        (shared, bare) = PartNumbers.Of([1, 2], 2, [0]);
        check("parts: a box with nothing but a leaf is bare, one without a leaf is not", shared.SequenceEqual([true, false]) && bare.SequenceEqual([true, false]));

        Saved(check, split);
    }

    private static void Saved(Action<string, bool> check, PartSplit<string> split)
    {
        CoverageMap<string> door = split.Coverage;
        var plain = new SavedDecal { Asset = "a", Position = [1, 2, 3], Orientation = [0, 0, 0, 1], Size = [1, 1, .3f], Blocks = [[1, 2, 3]], Cells = door.SaveCells() };
        SavedDecal flat = plain with
        {
            Blocks = door.AllBlocks.Select(b => b == "door" ? new[] { 4, 5, 6 } : [1, 2, 3]).ToArray(), Gone = [.. door.Gone],
            Parts = [new(0, "leaf#0", [.5f, 0, 0], [0, 0, 0, 1]), new(0, "leaf#1", [-.5f, 0, 0], [0, 0, 0, 1])], PartOfBlock = PartNumbers.PartOfBlock(door.Patches, 1),
        };
        using var file = new MemoryStream();
        WorldFile.Write(file, new SavedWorld([plain, flat], new Dictionary<int, double[]>(), new Dictionary<string, byte[]> { ["a"] = [1, 2, 3] }));
        SavedWorld read = WorldFile.Read(file.ToArray(), out int skipped);
        SavedDecal? back = read.Decals.LastOrDefault();
        check("parts: saved and loaded", skipped == 0 && back is { Parts: [{ Id: "leaf#0", Position: [.5f, 0f, 0f] }, { Id: "leaf#1", Box: 0 }], PatchOfBlock: null, Patches: null } && back.PartOfBlock!.SequenceEqual(flat.PartOfBlock!));
        string text = System.Text.Encoding.UTF8.GetString(file.ToArray());
        check("parts: a decal on plain hull is written as before", text.Split("\"Parts\"").Length == 2 && text.Split("\"PartOfBlock\"").Length == 2 && WorldFile.Version == 1);
        var again = new CoverageMap<string>(flat.Cells, door.AllBlocks, flat.Gone, PartNumbers.Patches(null, flat.PartOfBlock!, 1));
        check("parts: every part of the picture is where it was", Enumerable.Range(0, 100).All(i => again.PatchAt(i / 100f - .5f, .1f) == door.PatchAt(i / 100f - .5f, .1f)));
        // What a version that knows no parts makes of it: one box on all these blocks.
        check("parts: earlier versions can use it", (flat with { Parts = null, PartOfBlock = null }).IsUsable);
        var damaged = new[]
        {
            flat with { PartOfBlock = null }, flat with { Parts = null }, flat with { Parts = [] }, flat with { PartOfBlock = [0] }, flat with { Parts = [flat.Parts[0]] }, flat with { Parts = [flat.Parts[0], null!] },
            flat with { Parts = [flat.Parts[0], flat.Parts[1] with { Box = 1 }] }, flat with { Parts = [flat.Parts[0], flat.Parts[1] with { Id = null! }] },
            flat with { Parts = [flat.Parts[0], flat.Parts[1] with { Orientation = [0, 0, 0, 0] }] }, flat with { Parts = [flat.Parts[0], flat.Parts[1] with { Position = [float.NaN, 0, 0] }] },
        };
        check("parts: damaged ones are noticed", flat.IsUsable && !damaged.Any(d => d.IsUsable));
    }

    private const int Side = 256;
    private static int Column(float x) => Math.Clamp((int)((x + .5f) * Side), 0, Side - 1);
    private static bool Shown(CoverageMap<string> map, int patch, float x) => !map.Cuts(patch, true).Texels(Side, Side, true)[Side / 2 * Side + Column(x)];
    private static byte Left(CoverageMap<string> map, int patch, float x) => map.Cuts(patch, true).Faded(Side, Side) is { } left ? left[Side / 2 * Side + Column(x)] : (byte)255;
    private static string Describe(CoverageMap<string> map) => map.SaveCells() + string.Join(",", map.AllBlocks) + string.Join(",", map.Patches);
}
