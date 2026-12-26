using System.Buffers.Binary;
using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using SE2DecalStudio;
using SE2DecalStudio.Content;

/// <summary>Phase 7: decals in blueprints. Which ship is which, copies that do not depend on each other, and files that nobody can be sure of.</summary>
internal static class BlueprintTests
{
    private static readonly string[] BlockKinds = Enumerable.Range(0, 12).Select(i => $"{new Guid(i, 7, 7, 1, 2, 3, 4, 5, 6, 7, 8):N}/{i % 6}{(i + 2) % 6}").ToArray();

    internal static readonly DecalAsset[] Assets = Enumerable.Range(0, 4).Select(i =>
    {
        var pixels = new byte[40 * 20 * 4];
        new Random(100 + i).NextBytes(pixels);
        return DecalAsset.Of(new Raster(40, 20, pixels));
    }).ToArray();

    private static string Text(SavedDecal decal) => JsonSerializer.Serialize(decal, WorldFile.Json);

    private static string Text(IEnumerable<SavedDecal> decals) => string.Join('\n', decals.Select(Text));

    // ---- Ships and decals to test with

    /// <summary>A hull of one layer, its blocks of several kinds. The same seed is the same ship.</summary>
    internal static Dictionary<Cell, string> Hull(int seed, int length, int width = 6)
    {
        var random = new Random(seed);
        return (from x in Enumerable.Range(0, length) from y in Enumerable.Range(0, width) select new Cell(x, y, 0)).ToDictionary(c => c, _ => BlockKinds[random.Next(BlockKinds.Length)]);
    }

    internal static ShipPlan Plan(Dictionary<Cell, string> blocks) => new(blocks.Select(b => (b.Key, b.Value)));

    internal static BlueprintShip Ship(Dictionary<Cell, string> blocks, double at = 0, params SavedDecal[] decals) =>
        new(new(() => Plan(blocks)), [at, 0, 0], ShipDecals.Of(decals, Assets.ToDictionary(a => a.Id, a => a.Png)));

    /// <summary>On two blocks beside each other.</summary>
    internal static SavedDecal Decal(int x, int asset = 0, int y = 0, int grid = 7654321)
    {
        object left = new(), right = new();
        var map = new CoverageMap<object>((u, _) => u < 0f ? left : right);
        return new()
        {
            Grid = grid, Asset = Assets[asset].Id, Kind = ContentKind.Image, Name = $"d{x}.png", Position = [(x + 1) * 0.25f, (y + 0.5f) * 0.25f, 0.25f], Orientation = [0, 0, 0, 1], Size = [0.5f, 0.25f, 0.3f],
            Front = 0.1f, FalloffZ = 0.1f, FalloffAngle = 0.5f, Cells = map.SaveCells(),
            Blocks = map.AllBlocks.Select(b => new[] { ReferenceEquals(b, left) ? x : x + 1, y, 0 }).ToArray(),
        };
    }

    /// <summary>Over an edge, with a lamp in its first box and a piece on a door.</summary>
    internal static SavedDecal Wrapped(int x, int asset = 1)
    {
        object left = new(), right = new(), door = new();
        var map = new CoverageMap<object>((u, v) => v > 0.25f ? (door, 2) : u < 0f ? (left, 0) : (right, 1));
        map.KeepClear(0, [new(-0.3f, -0.3f), new(-0.2f, -0.3f), new(-0.2f, -0.2f)], 1f);
        SavedPatch Box(float turn, float[]? skew) => new([x * 0.25f, 0.1f, 0.25f], [0, MathF.Sin(turn), 0, MathF.Cos(turn)], [1f, 0.5f, 0.3f], 0.1f, 0.2f, true, skew);
        SavedPatch first = Box(0f, null);
        return new()
        {
            Grid = 7654321, Asset = Assets[asset].Id, Kind = ContentKind.Text, Name = "HULL 7", Text = new TextSpec { Text = "HULL 7", Font = "Consolas", Color = 0xFF336699, Outline = 0.05f },
            Position = first.Position, Orientation = first.Orientation, Size = first.Size, Front = first.Front, FalloffZ = first.FalloffZ, FalloffAngle = 0.5f,
            Patches = [first, Box(0.7f, [1f, 0.1f, -0.1f, 1f])], Parts = [new(1, "Door/Leaf", [0.1f, 0.2f, 0.3f], [0, 0, 0, 1])],
            Blocks = map.AllBlocks.Select(b => new[] { ReferenceEquals(b, left) ? x : ReferenceEquals(b, right) ? x + 1 : x + 2, 1, 0 }).ToArray(),
            PatchOfBlock = PartNumbers.BoxOfBlock(map.Patches, 2, [1]), PartOfBlock = PartNumbers.PartOfBlock(map.Patches, 2),
            Cells = map.SaveCells(), KeptClear = map.SaveClear(2), Aim = [x * 0.25f, 0.1f, 0.2f, 0, 0, 1, 0, 1, 0],
        };
    }

    internal static byte[] Pack(params BlueprintShip[] ships) => BlueprintDecals.Pack(ships).File!;

    private static int[] Counts(BlueprintDecals.Opened opened) => opened.Ships.Select(s => s?.Decals.Count ?? -1).ToArray();

    // ---- Which ship is which

    public static void Ships(Action<string, bool> check)
    {
        Dictionary<Cell, string> hull = Hull(1, 20);
        ShipPlan plan = Plan(hull);
        var random = new Random(5);
        check("fingerprint: the order of the blocks does not count", Enumerable.Range(0, 20).All(_ => new ShipPlan(hull.OrderBy(_ => random.Next()).Select(b => (b.Key, b.Value))).Fingerprint == plan.Fingerprint));
        check("fingerprint: another kind of block, or one that is turned, in the same place is another ship", hull.Keys.All(c => Plan(new(hull) { [c] = hull[c][..^2] + "99" }).Fingerprint != plan.Fingerprint));
        check("fingerprint: one block more, less or moved is another ship", Plan(new(hull) { [new(50, 0, 0)] = BlockKinds[0] }).Fingerprint != plan.Fingerprint && Plan(hull.Skip(1).ToDictionary()).Fingerprint != plan.Fingerprint
            && Plan(hull.ToDictionary(b => b.Key with { Z = 1 }, b => b.Value)).Fingerprint != plan.Fingerprint);
        check("fingerprint: where one name ends and the next begins counts", new ShipPlan([(new(0, 0, 0), "ab"), (new(1, 0, 0), "c")]).Fingerprint != new ShipPlan([(new(0, 0, 0), "a"), (new(1, 0, 0), "bc")]).Fingerprint);
        // If one of these changes, no blueprint saved before is recognised any more.
        var fixedShip = new ShipPlan([(new(0, 0, 0), BlockKinds[0]), (new(-3, 2, 1), BlockKinds[1]), (new(100, -200, 300), BlockKinds[2])]);
        check($"fingerprint: the same in every version ({fixedShip.Fingerprint}, {Convert.ToHexString(fixedShip.Sketch())})", fixedShip.Fingerprint == FixedFingerprint && Convert.ToHexString(fixedShip.Sketch()) == FixedSketch);

        double Really(Dictionary<Cell, string> a, Dictionary<Cell, string> b) => a.Count(x => b.GetValueOrDefault(x.Key) == x.Value) is var both ? (double)both / (a.Count + b.Count - both) : 0;
        double exact = 0, about = 0;
        for (int i = 0; i < 300; i++)
        {
            bool small = i < 150;
            Dictionary<Cell, string> was = Hull(i, small ? random.Next(1, 42) : random.Next(60, 900)), now = Hull(i, random.Next(1, small ? 42 : 900), 6);
            foreach (Cell c in now.Keys.Where(_ => random.NextDouble() < i % 10 * 0.05).ToList())
                now[c] = BlockKinds[random.Next(12)];
            // The kinds are drawn row by row, so hulls of different length start with the same blocks.
            double off = Math.Abs(Plan(now).Shares(ShipPlan.Read(Plan(was).Sketch())) - Really(was, now));
            (exact, about) = small ? (Math.Max(exact, off), about) : (exact, Math.Max(about, off));
        }
        check($"what two ships share: exact for small ones ({exact:0.000}), nearly for large ones ({about:0.000})", exact < 1e-9 && about < 0.13);
        check("what two ships share: a damaged description shares nothing", new byte[]?[] { null, [], new byte[7], new byte[2049], new byte[4096] }.All(s => plan.Shares(ShipPlan.Read(s)) == 0));

        byte[] file = Pack(Ship(hull, 0, Decal(2), Decal(5, 1), Wrapped(9)));
        BlueprintDecals.Opened same = BlueprintDecals.Open(file, [Ship(hull)]);
        check("the same ship: everything is there, nothing is said", Counts(same) is [3] && same.Message == null);

        Dictionary<Cell, string> longer = new(hull);
        foreach (var (cell, kind) in Hull(77, 8))
            longer.Add(cell with { X = cell.X + 20 }, kind);
        BlueprintDecals.Opened built = BlueprintDecals.Open(file, [Ship(longer)]);
        check("built on without the plugin: everything is there", Counts(built) is [3] && built.Message == null);
        Dictionary<Cell, string> changed = new(hull) { [new(2, 0, 0)] = "other/00", [new(3, 0, 0)] = "other/00", [new(5, 0, 0)] = hull[new(5, 0, 0)][..^2] + "99" };
        BlueprintDecals.Opened part = BlueprintDecals.Open(file, [Ship(changed)]);
        check($"blocks replaced without the plugin: a decal without its blocks is left out, one with half of them is cut: \"{part.Message}\"", Counts(part) is [2]
            && part.Message == "1 of 3 decals of this blueprint is not shown: it no longer fits the ship. It stays in the blueprint. Blocks under 1 decal have changed: only the rest of it is shown."
            && part.Ships[0]!.Decals[0] is { Gone.Length: 1 } cut && cut.Blocks[cut.Gone[0]][0] == 5);
        check("blocks removed without the plugin: the same", BlueprintDecals.Open(file, [Ship(hull.Where(b => b.Key.X is not (2 or 3 or 5) || b.Key.Y > 0).ToDictionary())]) is { Ships: [{ Decals: [{ Gone.Length: 1 }, { Gone.Length: 0 }] }] });

        BlueprintDecals.Opened other = BlueprintDecals.Open(file, [Ship(Hull(2, 20))]);
        check($"replaced by another ship with blocks in the same places: none is used: \"{other.Message}\"", Counts(other) is [0] && other.Message == "The decals of this blueprint were made for another ship, so they are not shown. They stay in the blueprint.");
        // Every block under a decal has the same kind and the same turn there. Only the whole ship tells the difference.
        Dictionary<Cell, string> Solid(int length, int width) => Hull(1, length, width).ToDictionary(b => b.Key, _ => BlockKinds[3]);
        byte[] plain = Pack(Ship(Solid(10, 6), 0, Decal(2), Decal(5, 1)));
        check("replaced by a much larger ship of the same armour: none is used, although all blocks under the decals are the same", Counts(BlueprintDecals.Open(plain, [Ship(Solid(10, 6))])) is [2] && Counts(BlueprintDecals.Open(plain, [Ship(Solid(60, 6))])) is [0]);
        check("replaced by a small part of it: none is used", Counts(BlueprintDecals.Open(plain, [Ship(Solid(10, 2))])) is [0]);

        // Four wheels that are built the same, a decal on the second and one on the fourth.
        Dictionary<Cell, string> wheel = Hull(4, 1, 3);
        SavedDecal On(int number) => Decal(0, number) with { Blocks = [[0, 0, 0], [0, 1, 0]] };
        byte[] car = Pack(Ship(hull, 0, Decal(2)), Ship(wheel, 10), Ship(wheel, 20, On(2)), Ship(wheel, 30), Ship(wheel, 40, On(3)));
        bool Is(BlueprintDecals.Opened o, int ship, int asset) => o.Ships[ship]!.Decals is [var d] && d.Asset == Assets[asset].Id;
        BlueprintDecals.Opened cars = BlueprintDecals.Open(car, [Ship(hull), Ship(wheel, 10), Ship(wheel, 20), Ship(wheel, 30), Ship(wheel, 40)]);
        check("equal wheels are told apart by their place", Counts(cars) is [1, 0, 1, 0, 1] && Is(cars, 2, 2) && Is(cars, 4, 3));
        cars = BlueprintDecals.Open(car, [Ship(wheel, 40), Ship(wheel, 30), Ship(hull), Ship(wheel, 10), Ship(wheel, 20)]);
        check("the ships can come in any order", Counts(cars) is [1, 0, 1, 0, 1] && Is(cars, 0, 3) && Is(cars, 4, 2));
        cars = BlueprintDecals.Open(car, [Ship(hull), Ship(wheel, 10), Ship(wheel, 30), Ship(wheel, 40)]);
        check("a wheel that the game left out takes its decal along, the others keep theirs", Is(cars, 3, 3) && cars.Ships.Sum(s => s!.Decals.Count(d => d.Asset == Assets[2].Id)) <= 1);
        cars = BlueprintDecals.Open(car, [Ship(Hull(9, 20)), Ship(wheel, 10), Ship(wheel, 20), Ship(wheel, 30), Ship(wheel, 40)]);
        check("the same small wheels on another ship: none is used", Counts(cars) is [0, 0, 0, 0, 0] && cars.Message != null);
        Dictionary<Cell, string> docked = Hull(6, 30);
        BlueprintDecals.Opened harbour = BlueprintDecals.Open(Pack(Ship(hull, 0, Decal(2)), Ship(docked, 50, Decal(3, 1))), [Ship(Hull(9, 20)), Ship(docked, 50)]);
        check("a large ship that was docked is known by itself", Counts(harbour) is [0, 1] && harbour.Message!.StartsWith("1 of 2 decals"));
        check("decals only on a subgrid", BlueprintDecals.Open(Pack(Ship(hull), Ship(wheel, 20, On(2))), [Ship(hull), Ship(wheel, 20)]) is { Message: null } sub && Counts(sub) is [0, 1]);
        check("a blueprint of three blocks", BlueprintDecals.Open(Pack(Ship(wheel, 0, On(1))), [Ship(wheel)]) is { Message: null } tiny && Counts(tiny) is [1] && Counts(BlueprintDecals.Open(Pack(Ship(wheel, 0, On(1))), [Ship(Hull(8, 1, 3))])) is [0]);

        Dictionary<Cell, string> huge = Hull(3, 10000);
        Stopwatch time = Stopwatch.StartNew();
        ShipPlan big = Plan(huge);
        long took = time.ElapsedMilliseconds;
        check($"a ship of {big.BlockCount} blocks is described in {took} ms", took < 1500 && big.Sketch().Length == 2048);
    }

    private const string FixedFingerprint = "f6b6c7af2ff48f1a90878982eda22cc6fe4ffe7d3c1f70ce5ddc1d671fa6f366", FixedSketch = "A43A05AF6213461819E945077FD5545CE4418F4112AD46EA";

    // ---- What is kept

    public static void Files(Action<string, bool> check)
    {
        Dictionary<Cell, string> hull = Hull(1, 20), door = Hull(2, 5);
        SavedDecal icon = Decal(12, 2) with { Kind = ContentKind.Icon, Icon = new IconSpec { Id = "star", Color = 0xFF00FF00 }, Name = "Star" };
        SavedDecal[] on = [Decal(2), Wrapped(9), icon], onDoor = [Decal(1, 3)];
        byte[] file = Pack(Ship(hull, 0, on), Ship(door, 5, onDoor)), before = [.. file];
        BlueprintDecals.Opened opened = BlueprintDecals.Open(file, [Ship(hull), Ship(door, 5)]);
        check("place, turn, size, wrapping, pieces on doors, lamps, text, icon and order come back exactly",
            Text(opened.Ships[0]!.Decals) == Text(on.Select(d => d with { Grid = 0 })) && Text(opened.Ships[1]!.Decals) == Text(onDoor.Select(d => d with { Grid = 1 })));
        check("the text can still be edited", opened.Ships[0]!.Decals[1].Text is { Text: "HULL 7", Font: "Consolas", Color: 0xFF336699 } && opened.Ships[0]!.Decals[2].Icon is { Id: "star", Color: 0xFF00FF00 });
        check("the pictures are in it, each ship gets its own ones", opened.Ships[0]!.Pictures.Count == 3 && opened.Ships[1]!.Pictures.Count == 1 && opened.Ships[1]!.Pictures[Assets[3].Id].SequenceEqual(Assets[3].Png));
        check("opening does not change the file", file.SequenceEqual(before));
        string json = Encoding.UTF8.GetString(file.AsSpan(16, BinaryPrimitives.ReadInt32LittleEndian(file.AsSpan(12))));
        check("no number of a grid, no world and no name of a ship is in it", !json.Contains("7654321") && json.Contains("\"Origin\":null") && JsonNode.Parse(json)!["Ships"]!.AsObject().All(s => s.Value!["Name"]!.GetValue<string>() == "" && s.Value["Marks"]!.AsArray().Count == 0));
        byte[] paths = Pack(Ship(hull, 0, Decal(2) with { Name = @"C:\Users\someone\Pictures\logo.png" }, Decal(5) with { Name = "24/7 \"A\\B\"\n" + new string('x', 200) }));
        SavedDecal[] named = [.. BlueprintDecals.Open(paths, [Ship(hull)]).Ships[0]!.Decals];
        check("no path is in it, a text with a slash is not a path", named[0].Name == "logo.png" && !Encoding.UTF8.GetString(paths).Contains("someone") && named[1].Name.StartsWith("24/7 \"A\\B\"x") && named[1].Name.Length == 100);
        check("the picture's size and one that lost a block come back", BlueprintDecals.Open(Pack(Ship(hull, 0, Decal(2) with { Picture = [0.4f, 0.2f], Gone = [1] })), [Ship(hull)]) is { Message: null, Ships: [{ Decals: [{ Picture: [0.4f, 0.2f], Gone: [1] }] }] });

        check("no decals: no file", BlueprintDecals.Pack([Ship(hull), Ship(door)]) is { File: null, TooMuch: 0, Unusable: 0 });
        var asked = new Lazy<ShipPlan>(() => throw new InvalidOperationException("looked at"));
        check("no decals: the ship is not even looked at", BlueprintDecals.Pack([new(asked, [0, 0, 0], ShipDecals.None), new(asked, [0, 0, 0])]).File == null);
        check("not known is not \"none\"", BlueprintDecals.Pack([Ship(hull, 0, Decal(2)), new(new(() => Plan(door)), [1, 0, 0])]) is { Decals: 1 });

        // Two ships from one blueprint.
        ShipDecals note = opened.Ships[0]!;
        string was = Text(note.Decals);
        List<SavedDecal> first = note.For(101), second = note.For(102);
        check("each placed ship has decals of its own", first.All(d => d.Grid == 101) && second.All(d => d.Grid == 102) && first.Concat(second).Concat(note.Decals).Select(d => d.Mark).Distinct(ReferenceEqualityComparer.Instance).Count() == 9);
        check("they look the same", Text(first.Select(d => d with { Grid = 0 })) == was && Text(second.Select(d => d with { Grid = 0 })) == was);
        first[0] = first[0] with { Name = "changed", Size = [1, 1, 1] };
        first.RemoveAt(1);
        check("changing and removing some on one ship leaves the other ship and the blueprint as they are", second.Count == 3 && Text(second.Select(d => d with { Grid = 0 })) == was && Text(note.Decals) == was
            && Text(BlueprintDecals.Open(file, [Ship(hull), Ship(door, 5)]).Ships[0]!.Decals) == was);
        check("a decal keeps its identity while it is only moved to another list", ReferenceEquals((first[0] with { Grid = 5 }).Mark, first[0].Mark));

        const string kept = "The decals that were in this blueprint before are kept in its folder.", Older = BlueprintDecals.Previous, Other = BlueprintDecals.ForAnother;
        // Saved from the world, then saved again from what was opened.
        byte[] again = BlueprintDecals.Pack([Ship(hull) with { Decals = opened.Ships[0] }, Ship(door, 5) with { Decals = opened.Ships[1] }]).File!;
        check("saved again, the file is the same byte for byte", again.SequenceEqual(file));
        Stream There(byte[] bytes) => new MemoryStream(bytes, false);
        // An ordinary blueprint: not even looked at.
        check("saving: a ship without decals into a blueprint without decals changes nothing", BlueprintDecals.Replace(null, [Ship(hull), new(asked, [0, 0, 0], ShipDecals.None)]) is { Write: null, Keep: null, Delete: false, Message: null, Log: null });
        check("saving: a new blueprint", BlueprintDecals.Replace(null, [Ship(hull, 0, on), Ship(door, 5, onDoor)]) is { Write: { } made, Keep: null, Delete: false, Message: null } && made.SequenceEqual(file));
        check("saving: the same again is not written", BlueprintDecals.Replace(There(file), [Ship(hull, 0, on), Ship(door, 5, onDoor)]) is { Write: null, Keep: null, Delete: false, Message: null });
        check("saving: the same ship with other decals takes the place of the old ones", BlueprintDecals.Replace(There(file), [Ship(hull, 0, Decal(4)), Ship(door, 5)]) is { Write: not null, Keep: null, Delete: false, Message: null });
        check("saving: without decals now, the old ones are put aside", BlueprintDecals.Replace(There(file), [Ship(hull), Ship(door, 5)]) is { Write: null, Keep: Older, Delete: true, Message: null });
        check("saving: what was made for another ship is put aside, with and without new decals, and the player is told", BlueprintDecals.Replace(There(file), [Ship(Hull(40, 30), 0, Decal(4))]) is { Write: not null, Keep: Other, Delete: false, Message: kept }
            && BlueprintDecals.Replace(There(file), [Ship(Hull(40, 30))]) is { Write: null, Keep: Other, Delete: true, Message: kept });
        Dictionary<Cell, string> changed = new(hull);
        foreach (Cell cell in on[0].Blocks.Select(b => new Cell(b[0], b[1], b[2])))
            changed.Remove(cell);
        check("saving: the same ship without the blocks under one of them: put aside, but that is nothing to be told", BlueprintDecals.Replace(There(file), [Ship(changed, 0, on[1]), Ship(door, 5, onDoor)]) is { Write: not null, Keep: Older, Delete: false, Message: null });
        check("saving: also a file that cannot be read, one from a newer version, and one without an end", new[] { There([1, 2, 3]), There(file[..^1]), There(Whole([.. "{}"u8], [], 2)), new Endless() }
            .All(s => BlueprintDecals.Replace(s, [Ship(hull, 0, on), Ship(door, 5, onDoor)]) is { Write: not null, Keep: Other, Delete: false, Message: kept }));
        check("saving: the same if the ship has no decals", BlueprintDecals.Replace(There([1, 2, 3]), [Ship(hull)]) is { Write: null, Keep: Other, Delete: true, Message: kept });
        check("saving: a file with nothing in it is not kept", BlueprintDecals.Replace(There(WorldFile.Make(SavedWorld.Empty)), [Ship(hull)]) is { Write: null, Keep: null, Delete: true, Message: null });
        string[] Kept(params int[] numbers) => [.. numbers.Select(n => $".decalstudio-previous-{n}.vrb")];
        check("put aside: under the next number, whatever else is there", BlueprintDecals.NextKept(Older, []) is (".decalstudio-previous-1", []) && BlueprintDecals.NextKept(Older, [.. Kept(2, 10), "grid.json.vrb", ".decalstudio-other-20.vrb", ".decalstudio-previous-x.vrb", ".decalstudio-previous-30", ".decalstudio-previous-.vrb", ".decalstudio-previous-99999999999.vrb"]) is (".decalstudio-previous-11", []));
        check("put aside: with it the last five are there", BlueprintDecals.NextKept(Older, Kept(3, 1, 2, 4)) is (".decalstudio-previous-5", []) && BlueprintDecals.NextKept(Older, Kept(7, 3, 4, 6, 5)) is (".decalstudio-previous-8", [".decalstudio-previous-3"]));
        check("put aside: what was made for another ship is counted by itself, so nothing else takes its place", BlueprintDecals.NextKept(Other, Kept(1, 2, 3, 4, 5, 6)) is (".decalstudio-other-1", []) && BlueprintDecals.NextKept(Older, [".decalstudio-other-1.vrb", .. Kept(1, 2, 3, 4, 5)]).Gone is [".decalstudio-previous-1"]);
        SavedDecal none = Decal(3) with { Cells = "" };
        BlueprintDecals.Change some = BlueprintDecals.Replace(There(file), [Ship(hull, 0, on[0], none)]), nothing = BlueprintDecals.Replace(There(file), [Ship(hull, 0, none with { Size = [0, 0, 0] })]);
        check($"saving: one that is damaged is left out: \"{some.Message}\"", some is { Write: not null, Message: "1 of 2 decals was not saved with the blueprint: it is damaged." });
        check($"saving: if nothing can be saved, what is there stays: \"{nothing.Message}\"", nothing is { Write: null, Keep: null, Delete: false, Message: "The decal was not saved with the blueprint: it is damaged." });

        check("decals whose picture is missing are not taken along", ShipDecals.Of([Decal(1), Decal(2, 1)], new Dictionary<string, byte[]> { [Assets[1].Id] = Assets[1].Png }) is { Decals: [{ Name: "d2.png" }], Pictures.Count: 1 });
    }

    // ---- Files that somebody made or that are broken

    /// <summary>A file with a description of one's own and a checksum that is right.</summary>
    private static byte[] Forged(byte[] file, Action<JsonNode> change, Func<byte[], byte[]>? pictures = null)
    {
        int length = BinaryPrimitives.ReadInt32LittleEndian(file.AsSpan(12));
        JsonNode json = JsonNode.Parse(file.AsSpan(16, length))!;
        change(json);
        byte[] rest = file[(16 + length)..^32];
        return Whole(JsonSerializer.SerializeToUtf8Bytes(json), pictures?.Invoke(rest) ?? rest);
    }

    private static byte[] Whole(byte[] json, byte[] pictures, int version = 1)
    {
        byte[] all = [.. "SE2DECAL"u8, .. BitConverter.GetBytes(version), .. BitConverter.GetBytes(json.Length), .. json, .. pictures];
        return [.. all, .. SHA256.HashData(all)];
    }

    private static byte[] Chunk(string type, byte[] data)
    {
        byte[] named = [.. Encoding.ASCII.GetBytes(type), .. data], length = new byte[4], sum = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(length, (uint)data.Length);
        uint crc = 0xFFFFFFFF;
        foreach (byte b in named)
        {
            crc ^= b;
            for (int i = 0; i < 8; i++)
                crc = (crc & 1) != 0 ? crc >> 1 ^ 0xEDB88320 : crc >> 1;
        }
        BinaryPrimitives.WriteUInt32BigEndian(sum, ~crc);
        return [.. length, .. named, .. sum];
    }

    public static void Attacks(Action<string, bool> check)
    {
        Dictionary<Cell, string> hull = Hull(1, 20);
        BlueprintShip[] ships = [Ship(hull)];
        byte[] file = Pack(Ship(hull, 0, Decal(2), Wrapped(9), Decal(5, 2)));
        BlueprintDecals.Opened good = BlueprintDecals.Open(file, ships);
        check("attacks: the untouched file is fine", Counts(good) is [3] && good.Message == null && Counts(BlueprintDecals.Open(Forged(file, _ => { }), ships)) is [3]);

        check("damaged: cut off anywhere, nothing is shown and it is not \"no decals\"", Enumerable.Range(0, 400).Select(i => file.Length * i / 400).Concat([0, 1, 15, 16, 31, 47]).All(n => BlueprintDecals.Open(file[..n], ships) is { Message: not null, Ships: [null] }));
        var random = new Random(3);
        check("damaged: 400 times one wrong byte is always noticed", Enumerable.Range(0, 400).All(_ =>
        {
            byte[] bad = [.. file];
            bad[random.Next(bad.Length)] ^= (byte)random.Next(1, 256);
            return BlueprintDecals.Open(bad, ships) is { Message: not null, Ships: [null] };
        }));
        check("damaged: something behind the end", BlueprintDecals.Open([.. file, 1], ships).Ships is [null]);
        BlueprintDecals.Opened newer = BlueprintDecals.Open(Whole([.. "{}"u8], [], 2), ships);
        check($"from a newer version: \"{newer.Message}\"", newer is { Ships: [null], Message: "The decals of this blueprint need a newer version of Decal Studio. The ship itself is complete." });
        check("without a checksum: not read", BlueprintDecals.Open(file[..^32], ships).Ships is [null]);
        BlueprintDecals.Opened broken = BlueprintDecals.Open(file[..^1], ships);
        check($"damaged: \"{broken.Message}\"", broken.Message == "The decals of this blueprint cannot be shown: the file is damaged. The ship itself is complete.");

        // Small files that would become very large, or would never end.
        long used = 0;
        bool Refused(byte[] bomb)
        {
            long start = GC.GetAllocatedBytesForCurrentThread();
            bool refused = BlueprintDecals.Open(bomb, ships) is { Ships: [null], Message: not null };
            used = Math.Max(used, GC.GetAllocatedBytesForCurrentThread() - start);
            return refused;
        }
        byte[] Json(string start, string part, int count, string end) => Whole(Encoding.UTF8.GetBytes(start + string.Concat(Enumerable.Repeat(part, count)) + end), []);
        check("too much: five million empty decals", Refused(Json("{\"Pictures\":[],\"Grids\":{},\"Decals\":[", "{},", 5_000_000, "{}]}")));
        check("too much: four million lists", Refused(Json("{\"Pictures\":[],\"Grids\":{},\"Decals\":[{\"Blocks\":[", "[0],", 4_000_000, "[0]]}]}")));
        check("too much: names without end", Refused(Json("{\"Pictures\":[],\"Grids\":{},\"Decals\":[],\"Ships\":{\"0\":{\"Kinds\":[", "\"\",", 5_000_000, "\"\"]}}}")));
        check("too much: a description of 17 MB", Refused(Json("{\"Pictures\":[],\"Grids\":{},\"Decals\":[{\"Name\":\"", "xxxxxxxxxxxxxxxxx", 1 << 20, "\"}]}")));
        check("too deep: a million brackets", Refused(Json("{\"Decals\":", "[", 1_000_000, "")) && Refused(Json("{\"Unknown\":", "{\"a\":", 1_000_000, "")));
        check($"none of these takes much memory ({used >> 20} MB)", used < 64L << 20);
        check("a file without an end is not read to its end", BlueprintDecals.ReadAll(new Endless()) == null && BlueprintDecals.ReadAll(new MemoryStream(file))!.SequenceEqual(file));

        // One value that makes no sense: that decal is left out, the others stay.
        void Out(string name, Action<JsonNode> change, int left = 2)
        {
            BlueprintDecals.Opened opened = BlueprintDecals.Open(Forged(file, j => change(j["Decals"]![1]!)), ships);
            check($"left out: {name}", opened.Ships[0]?.Decals.Count == left && opened.Message == "1 of 3 decals of this blueprint is not shown: it is damaged. It stays in the blueprint.");
        }
        Out("900 m large", d => d["Size"]![0] = 900f);
        Out("a box 900 m large", d => d["Patches"]![1]!["Size"]![0] = 900f);
        Out("no size", d => d["Size"]![0] = 0f);
        Out("far away", d => d["Position"]![0] = 1e30f);
        Out("a box far away", d => d["Patches"]![1]!["Position"]![2] = -1e30f);
        Out("a piece far from its door", d => d["Parts"]![0]!["Position"]![2] = 1e30f);
        Out("a front that is far away", d => d["Patches"]![0]!["Front"] = 1e30f);
        Out("values the graphics card cannot use", d => d["Patches"]![0]!["FalloffZ"] = 1e30f);
        Out("an angle that is none", d => d["FalloffAngle"] = -3f);
        Out("a kind that does not exist", d => d["Kind"] = 77);
        Out("on no block", d => { d["Blocks"] = new JsonArray(); d["PatchOfBlock"] = new JsonArray(); d["PartOfBlock"] = new JsonArray(); });
        Out("blocks that nobody knows", d => { for (int i = 0; i < 3; i++) d["Blocks"]![i] = new JsonArray(); });
        Out("lost blocks that it does not have", d => d["Gone"] = new JsonArray(99));
        Out("no map of its parts", d => d["Cells"] = "");
        Out("a map that is damaged", d => d["Cells"] = "AAAA");
        Out("more places for lamps than boxes", d => d["KeptClear"] = new JsonArray(null, null, null));
        Out("a box that it does not have", d => d["PatchOfBlock"]![0] = 9);
        Out("not turned at all", d => d["Orientation"] = new JsonArray(0, 0, 0, 0));
        Out("no picture of that name", d => d["Asset"] = "0123");
        Out("nothing", d => { foreach (string key in d.AsObject().Select(p => p.Key).ToList()) d.AsObject().Remove(key); });

        void Stays(string name, Action<JsonNode> change, Func<SavedDecal, bool> right)
        {
            BlueprintDecals.Opened opened = BlueprintDecals.Open(Forged(file, j => change(j["Decals"]![1]!)), ships);
            check($"put right: {name}", opened is { Message: null, Ships: [{ Decals.Count: 3 }] } && right(opened.Ships[0]!.Decals[1]));
        }
        Stays("a text of many lines and a size without end", d => { d["Text"]!["Text"] = string.Join('\n', Enumerable.Repeat("a\u0007", 5000)); d["Text"]!["Size"] = 1e30f; }, d => d.Text!.Text.Length < 5000 && !d.Text.Text.Contains('\a') && d.Text.Size < 1000f);
        Stays("an icon that this version does not have: it shows, but as a picture", d => { d["Text"] = null; d["Kind"] = "Icon"; d["Icon"] = new JsonObject { ["Id"] = "no-such-icon" }; }, d => d is { Icon: null, Kind: ContentKind.Image });
        Stays("an icon without a name", d => { d["Text"] = null; d["Kind"] = "Icon"; d["Icon"] = new JsonObject { ["Id"] = null }; }, d => d.Icon == null);
        Stays("aimed at nowhere", d => d["Aim"]![0] = 1e30f, d => d.Aim == null);
        Stays("no name", d => d["Name"] = null, d => d.Name == "");

        // Pictures.
        byte[] png = Assets[0].Png;
        check("pictures: the size is in the header", PngFile.SizeOf(png) is (40, 20) && PngFile.SizeOf(new Raster(3, 5, new byte[60]).ToPng()) is (3, 5));
        check("pictures: cut off anywhere, or with something behind the end", Enumerable.Range(0, png.Length).All(n => PngFile.SizeOf(png[..n]) == null) && PngFile.SizeOf([.. png, 0]) == null);
        byte[] Claims(uint width, uint height)
        {
            byte[] head = png[16..29];
            BinaryPrimitives.WriteUInt32BigEndian(head, width);
            BinaryPrimitives.WriteUInt32BigEndian(head.AsSpan(4), height);
            return [.. png[..8], .. Chunk("IHDR", head), .. png[33..]];
        }
        check("pictures: too large ones are refused by their header, the largest allowed is not", PngFile.SizeOf(Claims(8193, 10)) == null && PngFile.SizeOf(Claims(4100, 2050)) == null && PngFile.SizeOf(Claims(uint.MaxValue, uint.MaxValue)) == null
            && PngFile.SizeOf(Claims(0, 10)) == null && PngFile.SizeOf(Claims(2048, 2048)) is (2048, 2048) && PngFile.SizeOf(Claims(4096, 2048)) is (4096, 2048) && PngFile.SizeOf(Claims(8192, 8192)) is (8192, 8192));
        using var packed = new MemoryStream();
        using (var zlib = new ZLibStream(packed, CompressionLevel.SmallestSize))
            zlib.Write(new byte[50 << 20]);
        byte[] With(string type) => [.. png[..33], .. Chunk(type, [.. "a\0\0"u8, .. packed.ToArray()]), .. png[33..]];
        check("pictures: packed text of any size inside", new[] { "zTXt", "iTXt", "iCCP", "eXIf", "tEXt", "abCD" }.All(t => PngFile.SizeOf(With(t)) == null));

        // The first decal's picture is replaced by something else; the description says how long it is.
        byte[] Replaced(byte[] by) => Forged(file, j => j["Pictures"]![0]!["Length"] = by.Length, rest => [.. by, .. rest[png.Length..]]);
        check("pictures: replaced by the same one is fine", Counts(BlueprintDecals.Open(Replaced(png), ships)) is [3]);
        check("pictures: another one under the same name, one that claims to be large, one with a text, one that is none: only its decal is left out",
            new[] { Assets[1].Png, Claims(2048, 2048), Claims(100000, 100000), With("zTXt"), [.. png[..60], .. new byte[200]], [1, 2, 3] }.All(p => BlueprintDecals.Open(Replaced(p), ships) is { Ships: [{ Decals: [{ Name: "HULL 7" }, { Name: "d5.png" }] }], Message: not null }));

        // Anything at all. What comes out must be usable, and nothing may be thrown.
        int shown = 0, nothing = 0;
        bool calm = true;
        for (int i = 0; i < 3000; i++)
        {
            byte[] forged = Forged(file, j => { for (int n = random.Next(1, 4); n > 0; n--) Spoil(j, random); });
            BlueprintDecals.Opened opened = BlueprintDecals.Open(forged, ships);
            if (opened.Ships[0] is not { } some)
            {
                nothing++;
                calm &= opened.Message != null;
                continue;
            }
            shown += some.Decals.Count;
            calm &= some.Decals.All(d => d.IsUsable && some.Pictures.ContainsKey(d.Asset) && BlueprintDecals.Pack([Ship(hull) with { Decals = ShipDecals.Of([d], some.Pictures) }]).Decals == 1);
            foreach (SavedDecal d in some.Decals)
                d.AimedAt();
        }
        check($"3000 files with random values: never an error, {shown} decals of them are usable, {nothing} files are not", calm && shown > 4000 && nothing > 100);
        check("a blueprint without any ship", BlueprintDecals.Open(file, []).Ships.Count == 0 && BlueprintDecals.Open(file, [Ship([])]) is { Message: not null, Ships: [{ Decals.Count: 0 }] });
    }

    /// <summary>Files that keep to every limit and are made to keep the game waiting: it does not go on before they are read.</summary>
    public static void Slow(Action<string, bool> check)
    {
        byte[] png = Assets[0].Png, file = Pack(Ship(Hull(1, 20), 0, Decal(2)));
        string Json(Action<JsonNode> change)
        {
            JsonNode json = JsonNode.Parse(file.AsSpan(16, BinaryPrimitives.ReadInt32LittleEndian(file.AsSpan(12))))!;
            change(json);
            return json.ToJsonString();
        }
        string decal = Json(_ => { }) is var plain ? JsonNode.Parse(plain)!["Decals"]![0]!.ToJsonString() : "";
        (BlueprintDecals.Opened? Opened, long Time) Within(byte[] bad, BlueprintShip[] ships)
        {
            Stopwatch time = Stopwatch.StartNew();
            Task<BlueprintDecals.Opened> reading = Task.Run(() => BlueprintDecals.Open(bad, ships));
            return (reading.Wait(TimeSpan.FromSeconds(8)) ? reading.Result : null, time.ElapsedMilliseconds);
        }

        // A picture of 2.6 million empty parts, and many decals that show it.
        byte[] empty = Chunk("IDAT", []), parts = new byte[empty.Length * 2_600_000];
        for (int i = 0; i < parts.Length; i += empty.Length)
            empty.CopyTo(parts, i);
        byte[] picture = [.. png[..33], .. parts, .. png[33..]];
        string many = string.Join(',', Enumerable.Repeat(decal, 5000));
        var (opened, time) = Within(Whole(Encoding.UTF8.GetBytes(Json(j => { j["Pictures"]![0]!["Length"] = picture.Length; j["Decals"] = "HERE"; }).Replace("\"HERE\"", $"[{many}]")), picture), [Ship(Hull(1, 20))]);
        check($"5000 decals with a picture of 2.6 million parts, {picture.Length >> 20} MB: {time} ms", opened != null);

        // A ship with a long list of blocks that is every ship of the blueprint.
        BlueprintShip[] same = [.. Enumerable.Range(0, 30).Select(i => Ship(Hull(1, 20), i))];
        string blocks = string.Join(',', Enumerable.Range(0, 300_000).Select(i => $"[{i},0,0,0,0]"));
        byte[] listed = Whole(Encoding.UTF8.GetBytes(Json(j => { j["Ships"]!["0"]!["Fingerprint"] = "another"; j["Ships"]!["0"]!["Blocks"] = "HERE"; }).Replace("\"HERE\"", $"[{blocks}]")), png);
        long before = GC.GetTotalAllocatedBytes(true);
        (opened, time) = Within(listed, same);
        long taken = GC.GetTotalAllocatedBytes(true) - before;
        check($"300,000 blocks under decals, for 30 ships that are built the same: {time} ms, {taken >> 20} MB", opened is { Ships.Count: 30 } && taken < 300L << 20);

        // As many ships as fit in, each of them like each one in the blueprint.
        JsonNode ship = JsonNode.Parse(plain)!["Ships"]!["0"]!;
        ship["Fingerprint"] = "another";
        string one = ship.ToJsonString();
        const int ships = 6000;
        string all = Json(j => { j["Ships"] = "SHIPS"; j["Decals"] = "HERE"; })
            .Replace("\"SHIPS\"", "{" + string.Join(',', Enumerable.Range(0, ships).Select(i => $"\"{i}\":{one}")) + "}")
            .Replace("\"HERE\"", "[" + string.Join(',', Enumerable.Range(0, ships).Select(i => decal.Replace("\"Grid\":0", $"\"Grid\":{i}"))) + "]");
        (opened, time) = Within(Whole(Encoding.UTF8.GetBytes(all), png), [.. Enumerable.Range(0, 200).Select(i => Ship(Hull(1, 20), i))]);
        check($"{ships} ships in the file, 200 in the blueprint, all the same: {time} ms, {all.Length >> 20} MB", opened != null);
        check($"what goes into the log stays short: {opened?.Log.Length} letters", opened?.Log.Length < 1000);
        BlueprintShip[] heads = [.. Enumerable.Range(0, 6000).Select(i => Ship(Hull(1, 20), i))];
        foreach (BlueprintShip head in heads)
            _ = head.Plan.Value;
        before = GC.GetTotalAllocatedBytes(true);
        (opened, time) = Within(Whole(Encoding.UTF8.GetBytes(all), png), heads);
        taken = GC.GetTotalAllocatedBytes(true) - before;
        check($"the same file and a blueprint of {heads.Length} ships: {time} ms, {taken >> 20} MB", opened != null && taken < 300L << 20);
    }

    /// <summary>One value somewhere becomes another one, mostly of the same sort: then the file can still be read.</summary>
    private static void Spoil(JsonNode root, Random random)
    {
        JsonNode node = root;
        while (true)
        {
            string? key = node is JsonObject o ? o.ElementAt(random.Next(o.Count)).Key : null;
            int at = node is JsonArray a ? random.Next(a.Count) : 0;
            JsonNode? old = key != null ? node[key] : node[at];
            if (old is JsonObject { Count: > 0 } or JsonArray { Count: > 0 } && random.Next(8) > 0)
            {
                node = old;
                continue;
            }
            if (node is JsonArray list && random.Next(4) == 0)
            {
                if (random.Next(2) == 0)
                    list.RemoveAt(at);
                else
                    list.Insert(at, old?.DeepClone());
                return;
            }
            JsonNode? value = random.Next(40) == 0 ? new JsonArray(1, "a", null) : old switch
            {
                JsonValue v when v.TryGetValue(out string? text) => random.Next(6) switch { 0 => "", 1 => null, 2 => new string('A', 500), 3 => text[..(text.Length / 2)], 4 => "256:" + text, _ => "\u0001x" },
                JsonValue v when v.TryGetValue(out bool yes) => !yes,
                JsonValue v when v.TryGetValue(out int _) => random.Next(9) switch { 0 => -1, 1 => 0, 2 => 1, 3 => 2, 4 => 99, 5 => int.MaxValue, 6 => int.MinValue, 7 => 1025, _ => 0.3f },
                JsonValue => random.Next(6) switch { 0 => 1e30f, 1 => -1e30f, 2 => 0f, 3 => -0.5f, 4 => 60f, _ => 1e-30f },
                JsonArray => new JsonArray(),
                _ => null,
            };
            if (key != null)
                node[key] = value;
            else
                node[at] = value;
            return;
        }
    }

    private sealed class Endless : Stream
    {
        private long _given;
        public override int Read(byte[] buffer, int offset, int count) => (_given += count) < 100L << 20 ? count : throw new InvalidOperationException("read on and on");
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    // ---- How much is allowed

    public static void Limits(Action<string, bool> check)
    {
        Dictionary<Cell, string> hull = Hull(1, 20);
        BlueprintShip[] ships = [Ship(hull)];
        Stopwatch time = Stopwatch.StartNew();
        BlueprintDecals.Packed full = BlueprintDecals.Pack([Ship(hull, 0, [.. Enumerable.Range(0, 1002).Select(i => Decal(i % 18, i % 4, i % 6))])]);
        long saving = time.ElapsedMilliseconds;
        check($"1002 decals: 1000 are saved, 2 are not, in {saving} ms, {full.File!.Length / 1024} KB", full is { Decals: 1000, TooMuch: 2, Unusable: 0 });
        time.Restart();
        BlueprintDecals.Opened opened = BlueprintDecals.Open(full.File, ships);
        check($"1000 decals: all are loaded in {time.ElapsedMilliseconds} ms", Counts(opened) is [1000] && opened.Message == null);
        // A station with a door in each of its walls. As long as nothing has changed, each is compared with itself only.
        BlueprintShip[] doors = [.. Enumerable.Range(0, 1000).Select(i => Ship(Hull(2, 5), i * 0.5, Decal(1, i % 4)))];
        time.Restart();
        BlueprintDecals.Opened same = BlueprintDecals.Open(Pack(doors), doors), shifted = BlueprintDecals.Open(Pack(doors), doors[1..]);
        check($"1000 equal ships, each with a decal: each has its own again, also if one ship is missing ({time.ElapsedMilliseconds} ms for both)", Counts(same).All(c => c == 1) && same.Message == null
            && Enumerable.Range(0, 1000).All(i => same.Ships[i]!.Decals[0].Asset == Assets[i % 4].Id) && Enumerable.Range(0, 249).All(i => shifted.Ships[i] is not { Decals: [{ } d] } || d.Asset == Assets[(i + 1) % 4].Id));
        BlueprintDecals.Opened more = BlueprintDecals.Open(Forged(full.File, j => { for (int i = 0; i < 250; i++) j["Decals"]!.AsArray().Add(j["Decals"]![i]!.DeepClone()); }), ships);
        check($"a file with 1250: \"{more.Message}\"", Counts(more) is [1000] && more.Message == "250 of 1250 decals of this blueprint are not shown: they are more than a blueprint can have. They stay in the blueprint.");

        SavedDecal wrapped = Wrapped(3) with { KeptClear = null };
        SavedDecal large = wrapped with { Patches = [.. Enumerable.Repeat(wrapped.Patches![0], 60), wrapped.Patches[1]], PatchOfBlock = [.. wrapped.PatchOfBlock!.Select(p => p == 1 ? 60 : p)], Parts = [wrapped.Parts![0] with { Box = 60 }] };
        BlueprintDecals.Packed boxes = BlueprintDecals.Pack([Ship(hull, 0, [.. Enumerable.Repeat(large, 100), Decal(1)])]);
        check($"5000 boxes are {5000 / 62} decals of 61 boxes and a piece: later small ones still fit", boxes is { Decals: 81, TooMuch: 20 } && Counts(BlueprintDecals.Open(boxes.File!, ships)) is [81]);

        // Eight pictures of 16 megapixels are all that a blueprint may have.
        time.Restart();
        DecalAsset[] big = [.. Enumerable.Range(0, 9).AsParallel().WithDegreeOfParallelism(3).Select(i =>
        {
            var pixels = new byte[4096 * 4096 * 4];
            Array.Fill(pixels, (byte)(i + 100));
            return DecalAsset.Of(new Raster(4096, 4096, pixels));
        })];
        long made = time.ElapsedMilliseconds;
        ShipDecals many = ShipDecals.Of(big.Select((a, i) => Decal(i % 18) with { Asset = a.Id }).Concat([Decal(2) with { Asset = big[3].Id }]), big.ToDictionary(a => a.Id, a => a.Png));
        BlueprintDecals.Packed pictures = BlueprintDecals.Pack([Ship(hull) with { Decals = many }]);
        time.Restart();
        BlueprintDecals.Opened loaded = BlueprintDecals.Open(pictures.File!, ships);
        check($"9 pictures of 4096 x 4096: 8 are saved, one that is there already costs nothing; checked in {time.ElapsedMilliseconds} ms (made in {made})", pictures is { Decals: 9, TooMuch: 1 } && loaded.Message == null && Counts(loaded) is [9]);
        // With masks 64 decals of the most expensive kind. They share one picture, so that is not what stops them.
        DecalAsset exact = DecalAsset.Of(new Raster(2048, 2048, [.. Enumerable.Repeat((byte)77, 2048 * 2048 * 4)]));
        ShipDecals cut = ShipDecals.Of(Enumerable.Range(0, 70).Select(_ => Wrapped(3) with { Asset = exact.Id }), new Dictionary<string, byte[]> { [exact.Id] = exact.Png });
        check("what is made for wrapped decals counts too", BlueprintDecals.Pack([Ship(hull) with { Decals = cut }]) is { Decals: 64, TooMuch: 6 });
    }
}
