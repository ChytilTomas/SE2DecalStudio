using System.Collections;
using System.Diagnostics;
using System.Reflection;
using HarmonyLib;
using Keen.Game2.Simulation.RuntimeSystems.Serialization;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.Game2.Simulation.WorldObjects.CubeGrids.BlockOctrees;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Accessors;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Collections;
using Keen.VRage.Library.Localization;
using Keen.VRage.Library.Mathematics;
using SE2Core;
using SE2DecalStudio;
using SE2DecalStudio.Content;
using SE2DecalStudio.Game;
using SE2DecalStudio.Ui;
using static Scenarios;
using Found = System.Threading.Tasks.Task<System.Collections.Generic.List<SE2DecalStudio.Content.RecoveryEntry>>;

/// <summary>
/// Ships without decals that look like a blueprint with decals: the plugin's own code, with living ships made of the game's classes. Replaced are only which ships
/// there are, where they are, and where a living block reads its place from. The plugin's own files are in the temporary folder too.
/// </summary>
static partial class BlueprintCode
{
    // ---- Living ships with blocks

    static readonly Dictionary<object, List<CubeGridComponent>> There = new(ReferenceEqualityComparer.Instance);
    static readonly Dictionary<object, RelativeTransform> PlaceOf = new(ReferenceEqualityComparer.Instance);
    static readonly Dictionary<int, double> At = [];

    static CubeBlockComponent LivingBlock((int Kind, Vector3I Cell, Quaternion Turn) made, bool generated = false)
    {
        var block = Empty<CubeBlockComponent>();
        CubeBlockDefinition definition = Kinds[made.Kind].Block;
        var place = new RelativeTransform(CubeGridCoords.GridToLocal(made.Cell), made.Turn);
        // As its Init does.
        var (box, turn) = definition.ComputeBlockBoundsAndRotation(place);
        Set(block, "<Definition>k__BackingField", definition); Set(block, "AABB", box); Set(block, "BlockOrientation", turn); Set(block, "_generated", generated);
        PlaceOf[block] = place;
        return block;
    }

    static CubeGridComponent Living(int number, string name, double at, IEnumerable<CubeBlockComponent?> blocks)
    {
        CubeGridComponent grid = Living(number);
        var (storage, list) = (Empty<BlockOctreeComponent>(), new FreeList<CubeBlockComponent>());
        foreach (CubeBlockComponent? block in blocks)
        {
            int slot = list.Allocate();
            if (block == null)
                list.Free(slot);
            else
                list[slot] = block;
        }
        Set(storage, "_cubeBlocks", list); Set(grid, "_cubeBlockStorage", storage); Set(grid, "_displayName", new LocalizableText(name));
        At[number] = at;
        return grid;
    }

    static CubeGridComponent Living(int number, string name, double at, IEnumerable<(int, Vector3I, Quaternion)> blocks) => Living(number, name, at, blocks.Select(b => LivingBlock(b)));

    static bool GridsOf(Session session, ref IEnumerable<(int Number, Entity Grid)> __result) { __result = There[session].Select(g => (Numbers[g.Entity.Data.Entity], g.Entity)).ToList(); return false; }

    static bool GetFirstOccupiedCell(CubeBlockComponent __instance, ref Vector3I __result) { __result = __instance.Definition.GetTransformedOccupiedCellGroups(PlaceOf[__instance])[0].Min; return false; }

    static bool GetBlockKinds(CubeGridComponent grid, IEnumerable<Cell> cells, ref Dictionary<Cell, string> __result)
    {
        HashSet<Cell> wanted = [.. cells];
        __result = [];
        foreach (CubeBlockComponent? block in grid.CubeBlockStorage.GetAllCubeBlocks())
            if (block != null && block.GetFirstOccupiedCell() is var c && wanted.Contains(new(c.X, c.Y, c.Z)))
                __result[new(c.X, c.Y, c.Z)] = Blueprints.KindOf(block.Definition.Guid, block.BlockOrientation);
        return false;
    }

    static bool GetWorldTransform(DEntityContext entity, ref WorldTransform __result) { __result = new WorldTransform(new Vector3D(At.GetValueOrDefault(Numbers[entity.Entity]), 0, 0), Quaternion.Identity); return false; }

    // ---- The plugin's own parts

    static object? Call(string method, params object?[] with) => typeof(WorldStore).GetMethods(Any).Single(m => m.Name == method && m.GetParameters().Length == with.Length).Invoke(null, with);
    static object? Get(string field) => typeof(WorldStore).GetField(field, Any)!.GetValue(null);
    static void Put(string field, object? value) => typeof(WorldStore).GetField(field, Any)!.SetValue(null, value);
    static object? Of(object o, string name) => o.GetType().GetField(name, Any)?.GetValue(o) ?? o.GetType().GetProperty(name, Any)?.GetValue(o);
    static object Newcomers(int? last, bool listed, params int[] open) => Activator.CreateInstance(typeof(WorldStore).GetNestedType("Newcomers", Any)!, Any, null, [last, open.ToList(), listed], null)!;

    static string Ships(object world) => Of(world, "Newcomers") is { } n ? $"last {Of(n, "LastShip") ?? "unknown"}, open {string.Join(" ", ((IEnumerable)Of(n, "Open")!).Cast<int>().Order())}{(Of(n, "Listed") is true ? "" : ", not listed")}" : "";
    static string Ships(SavedWorld saved) => $"last {saved.LastShip?.ToString() ?? "unknown"}, open {string.Join(" ", saved.Suggested.Order())}";
    static string Entries(IEnumerable<RecoveryEntry> found) => string.Join(" | ", found.Select(e => $"{e.WorldName} for {e.Ship?.Number}: {e.World.Decals.Count}{(e.Lost > 0 ? $" of {e.World.Decals.Count + e.Lost}" : "")}"));

    /// <summary>The server ticks until something is done.</summary>
    static List<double> Until(Session server, Func<bool> done, Action? also = null)
    {
        var (took, started) = (new List<double>(), Stopwatch.GetTimestamp());
        while (!done())
        {
            long at = Stopwatch.GetTimestamp();
            WorldStore.ServerTick(server);
            took.Add(Stopwatch.GetElapsedTime(at).TotalMilliseconds);
            also?.Invoke();
            Thread.Sleep(1);
            if (Stopwatch.GetElapsedTime(started).TotalSeconds > 20)
                throw new TimeoutException(string.Join(Environment.NewLine, Logged.TakeLast(12)));
        }
        took.Sort();
        return took;
    }

    static Found Compare(object world, Session server, WorldOrigin origin)
    {
        Found task = System.Threading.Tasks.Task.Run(() => (Found)Call("Compare", world, server, origin)!);
        Until(server, () => task.IsCompleted);
        return task;
    }

    static (ShipPlan? Plan, List<double> Ticks) PlanOf(Session server, int ship)
    {
        var task = System.Threading.Tasks.Task.Run(() => (System.Threading.Tasks.Task<Dictionary<int, ShipPlan>>)Call("PlansOf", server, new List<int> { ship }, TimeSpan.FromSeconds(20))!);
        List<double> ticks = Until(server, () => task.IsCompleted);
        return (task.Result.GetValueOrDefault(ship), ticks);
    }

    /// <summary>The window is open and shows what it finds.</summary>
    static RecoveryView Shown(Session server, object world)
    {
        Until(server, () => WorldStore.Recovery is { Busy: false, Comparing: false }, () => Call("TickRecovery", world));
        return WorldStore.Recovery!;
    }

    /// <summary>The plugin's own code in the game's classes, on the temporary folder. Which ships there are is in <see cref="There"/>.</summary>
    static void Prepare(string root)
    {
        BlueprintFiles.Start(root);
        foreach (string folder in new[] { "OwnFolder", "GameFolder" })
            if (typeof(WorldStore).GetProperty(folder, Any)!.GetValue(null) is not string at || !Path.GetFullPath(at).StartsWith(Path.GetFullPath(root), StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"{folder} is not in the temporary folder");
        Hooks.BlueprintFeature = Start();
        var replaced = new Harmony("living");
        replaced.Patch(AccessTools.DeclaredMethod(typeof(WorldStore), nameof(GridsOf)), new HarmonyMethod(typeof(BlueprintCode), nameof(GridsOf)));
        replaced.Patch(AccessTools.DeclaredMethod(typeof(CubeBlockComponent), nameof(GetFirstOccupiedCell)), new HarmonyMethod(typeof(BlueprintCode), nameof(GetFirstOccupiedCell)));
        replaced.Patch(AccessTools.DeclaredMethod(typeof(EntityTransformFunctions), nameof(GetWorldTransform), [typeof(DEntityContext)]), new HarmonyMethod(typeof(BlueprintCode), nameof(GetWorldTransform)));
        replaced.Patch(AccessTools.DeclaredMethod(typeof(WorldStore), "Kinds"), new HarmonyMethod(typeof(BlueprintCode), nameof(GetBlockKinds)));     // the game finds a block by its cell in a tree that is not made here
    }

    public static void Recovery(string root)
    {
        Prepare(root);
        Put("_looksFailed", true);          // describing ships asks more of some of these than they can answer
        Session server = NewSession(), client = NewSession(), other = NewSession();
        typeof(Sessions).GetProperty("Server", Any)!.GetSetMethod(true)!.Invoke(null, [server]);
        typeof(Sessions).GetProperty("Client", Any)!.GetSetMethod(true)!.Invoke(null, [client]);
        There[client] = []; There[other] = [];

        Console.WriteLine("-- a living ship and what the game writes down for it are the same to the plugin");
        List<(int, Vector3I, Quaternion)> every = [.. from kind in Enumerable.Range(0, Kinds.Length) from turn in Enumerable.Range(0, Turns.Length) select (kind, new Vector3I(kind * 5, turn * 5, (kind * 7 + turn) % 40 - 20), Turns[turn])];
        ShipPlan written = Blueprints.PlanOf(Ship(every, 0));
        // As in a living ship: gaps where blocks were removed, and blocks that the game makes itself.
        There[server] = [Living(30, "All", 0, every.SelectMany((b, i) => (CubeBlockComponent?[])[LivingBlock(b), i % 9 == 0 ? null : i % 7 == 0 ? LivingBlock((0, new(i, -50, 0), Turns[0]), true) : LivingBlock((1, new(i, -60, 0), Turns[1]), true)]))];
        ShipPlan? lives = PlanOf(server, 30).Plan;
        Is("all kinds of blocks in all directions", lives?.Fingerprint == written.Fingerprint ? $"same, {lives.BlockCount} blocks" : $"OTHER, {lives?.BlockCount} blocks", $"same, {every.Count} blocks");
        List<(int, Vector3I, Quaternion)> large = [.. BlocksOf(9, 20000)];
        There[server] = [Living(31, "Large", 0, large)];
        var (big, took) = PlanOf(server, 31);
        Is($"60 000 blocks, spread over {took.Count} ticks, as a rule {took[took.Count / 2]:0.0} ms each, the longest {took[^1]:0.0} ms", big?.Fingerprint == Blueprints.PlanOf(Ship(large, 0)).Fingerprint && took.Count > 2 ? "same, over several ticks" : "NO", "same, over several ticks");
        Is("a ship that is not there", PlanOf(server, 32).Plan == null ? "nothing" : "SOMETHING", "nothing");

        Console.WriteLine("-- a world in which ships were placed while the plugin was off");
        SavedDecal[] hull = [BlueprintTests.Decal(2, grid: 7), BlueprintTests.Wrapped(9) with { Grid = 7 }, BlueprintTests.Decal(5, 2, 1, 7)], head = [BlueprintTests.Decal(1, 3, 2, 8)];
        object world = World(server, [.. hull, .. head]);
        var origin = new WorldOrigin { World = Guid.NewGuid(), Name = "Test", Folder = "Test", Seed = 5 };
        Set(world, "Origin", origin);
        _ships = [Living(7), Living(8), Living(9)];
        Save("Miner", HandOver(GridSerializationExtensions.SerializeGridToBundle(_ships[0], null, server)!.Value.Item1));
        byte[] file = File.ReadAllBytes(Path.Combine(BlueprintFiles.Dir("Miner"), Ours));
        List<(int Kind, Vector3I Cell, Quaternion Turn)> miner = [.. BlocksOf(1, 20)];
        // Another block under the first decal, and some elsewhere.
        List<(int, Vector3I, Quaternion)> changed = [.. miner.Select(b => b.Cell is { X: 2 or 3 or 15, Y: 0 } ? ((b.Kind + 1) % 6, b.Cell, b.Turn) : b)];
        There[server] =
        [
            Living(5, "Old one", 50, miner), Living(7, "Miner", 0, miner), Living(8, "Miner head", 7, BlocksOf(2, 6)), Living(9, "Miner piston", -4, BlocksOf(3, 4)),
            Living(200, "Miner", 80, miner), Living(201, "Miner", 90, miner), Living(202, "Something else", 100, BlocksOf(40, 25)), Living(203, "Head", 110, BlocksOf(2, 6)),
            Living(204, "Changed {1}", 20, changed), Living(-1, "not known yet", 0, miner),
        ];
        WorldStore.Arrive(server, 201, ShipDecals.Of([BlueprintTests.Decal(1)], BlueprintTests.Assets.ToDictionary(a => a.Id, a => a.Png)));     // it has some already, although the client does not know yet
        Set(world, "Newcomers", Newcomers(null, false));
        Is("from an older version of the plugin nobody knows which ones are new", Entries(Compare(world, server, origin).Result), "");
        Is("  from now on it is known", Ships(world), "last 204, open ");
        Set(world, "Newcomers", Newcomers(100, false));
        Found found = Compare(world, server, origin);
        Is("found: those that came later, have no decals, are not too small and look like it", Entries(found.Result), "Miner for 204: 2 of 3 | Miner for 200: 3");
        Is("  they stay open", Ships(world), "last 204, open 200 204");
        Is("  nothing came onto any ship by itself", Counts(server, 5, 7, 8, 9, 200, 201, 202, 203, 204), "0 3 1 0 0 1 0 0 0");
        Said(); Call("Suggest", world, found);
        Is("  the player is told", Said(), "2 ships have no decals, but look like blueprints that have some. Decal Studio > Recover."); Is("  and Recover is lit", WorldStore.Offered ? "yes" : "NO", "yes");
        There[server].RemoveAll(g => Numbers[g.Entity.Data.Entity] == 204);
        Set(world, "Newcomers", Newcomers(100, false));
        found = Compare(world, server, origin); Call("Suggest", world, found);
        Is("  a single one is named, with the blueprint and the number of decals", Said(), "\"Miner\" has no decals. It looks like the blueprint \"Miner\", which has 4. Decal Studio > Recover.");
        There[server] = [.. There[server].Where(g => Numbers[g.Entity.Data.Entity] != 200), Living(204, "Changed {1}", 20, changed)];
        Set(world, "Newcomers", Newcomers(100, false));
        found = Compare(world, server, origin); Call("Suggest", world, found);
        Is("  so it is for a changed ship: the number is the blueprint's, not how many fit", Said(), "\"Changed {1}\" has no decals. It looks like the blueprint \"Miner\", which has 4. Decal Studio > Recover.");
        There[server].Add(Living(200, "Miner", 80, miner));
        Set(world, "Newcomers", Newcomers(201, false, 200));
        Is("the next time: what is still open, and what came since", Entries(Compare(world, server, origin).Result), "Miner for 204: 2 of 3 | Miner for 200: 3");
        Is("in the log", Wrong(), "nothing");

        Console.WriteLine("-- saving and loading");
        SavedWorld Saved()
        {
            object snapshot = Call("Everything", world)!;
            return DecalFile.Examine(WorldFile.Make((SavedWorld)Call("ForSave", world, snapshot, server)!)).World!;
        }
        Is("the highest number and what is open go into the save", Ships(Saved()), "last 204, open 200 204");
        There[server].RemoveAll(g => Numbers[g.Entity.Data.Entity] == 204); There[server].Add(Living(210, "New", 300, BlocksOf(50, 10)));
        Is("  a deleted ship is not open any more, a new one counts", Ships(Saved()), "last 210, open 200");
        Feature on = Hooks.BlueprintFeature; Hooks.BlueprintFeature = null!;
        Is("  while ships come without their decals, the last number stays", Ships(Saved()), "last 204, open 200 204");
        Hooks.BlueprintFeature = on;
        Set(world, "Newcomers", Newcomers(204, false, 200, 204));
        Is("  and also before the server has said which ones there are", Ships(Saved()), "last 204, open 200 204");
        Set(world, "Newcomers", Newcomers(null, false));
        Is("  not known stays not known", Ships(Saved()), "last unknown, open ");
        Is("  the decals themselves are saved as always", Saved().Decals.Count + "", "5");

        // Which of these numbers count after loading: only those of this very world.
        string Loaded(LoadAction action, bool own, WorldOrigin? from, WorldRelation relation)
        {
            SavedWorld with = SavedWorld.Empty with { Origin = from, LastShip = 77, Suggested = [70] };
            object loaded = Activator.CreateInstance(WorldType)!;
            if (own)
                Set(loaded, "Own", new DecalFile(DecalFileState.Empty, with));
            object findings = Activator.CreateInstance(typeof(WorldStore).GetNestedType("Findings", Any)!, Any, null, [origin, own ? DecalFile.Missing : new DecalFile(action == LoadAction.StartEmpty ? DecalFileState.Empty : DecalFileState.HasDecals, with), null, DateTime.UtcNow, relation, 0], null)!;
            typeof(WorldStore).GetMethods(Any).Single(m => m.Name == "Carry" && m.GetParameters().Length == 4).Invoke(null, [loaded, findings, new LoadDecision(action, null, false), Array.Empty<FitResult>()]);
            return Ships(loaded);
        }
        const string Known = "last 77, open 70, not listed", NotKnown = "last unknown, open , not listed";
        Is("loaded from its own file", Loaded(LoadAction.UseOwn, true, origin, WorldRelation.Same), Known);
        Is("  its decals are still missing, but not its ships", Loaded(LoadAction.StartEmpty, true, origin, WorldRelation.Same), Known);
        Is("  from the file of a world with another seed", Loaded(LoadAction.UseOwn, true, origin with { Seed = 6 }, WorldRelation.Same), NotKnown);
        Is("  from a file that does not say of which world it is", Loaded(LoadAction.UseOwn, true, null, WorldRelation.Same), NotKnown);
        Is("  a backup, from the main save", Loaded(LoadAction.UseMain, false, origin, WorldRelation.Same), Known);
        Is("  a backup, from a main save without decals", Loaded(LoadAction.StartEmpty, false, origin, WorldRelation.Same), Known);
        Is("  a backup, the main save is held back", Loaded(LoadAction.Hold, false, origin, WorldRelation.Same), NotKnown);
        Is("  a copy, from the save it was made from", Loaded(LoadAction.UseMain, false, origin, WorldRelation.Copy), NotKnown);
        Said(); Logged.Clear();

        Console.WriteLine("-- the player looks at them in the window");
        There[server].RemoveAll(g => Numbers[g.Entity.Data.Entity] is 204 or 210); There[server].Add(Living(204, "Changed {1}", 20, changed));
        Set(world, "Newcomers", Newcomers(204, true, 200, 204));
        Put("_current", world);
        Set(world, "Decided", true);
        Put("_aimed", ((int?)null, new Vector3D(10, 0, 0)));
        WorldStore.OpenRecovery();
        RecoveryView view = Shown(server, world);
        string Rows(RecoveryView v) => string.Join(" | ", v.Entries.Select(i => $"{i.Entry.WorldName}, {i.All} decals, {i.Where}, {i.Status}"));
        Is("the nearest first", Rows(view), "Miner, 3 decals, Blueprint · for \"Changed {1}\", 10 m away, 2 of 3 fit | Miner, 3 decals, Blueprint · for \"Miner\", 70 m away, All fit");
        Put("_aimed", ((int?)5, new Vector3D(10, 0, 0)));
        WorldStore.OpenRecovery();
        view = Shown(server, world);
        Is("an old ship that the player aims at comes first of all", Rows(view), "Miner, 3 decals, Blueprint · for the aimed ship \"Old one\", All fit | Miner, 3 decals, Blueprint · for \"Changed {1}\", 10 m away, 2 of 3 fit | Miner, 3 decals, Blueprint · for \"Miner\", 70 m away, All fit");
        foreach (var (ship, what) in new[] { (7, "that has the decals"), (201, "that has others"), (202, "that is another one") })
        {
            Put("_aimed", ((int?)ship, new Vector3D(10, 0, 0)));
            WorldStore.OpenRecovery();
            Is($"a ship {what}: nothing for it", string.Join(" ", Shown(server, world).Entries.Select(i => i.Entry.Ship!.Number)), "204 200");
        }
        Put("_aimed", ((int?)203, new Vector3D(10, 0, 0)));
        WorldStore.OpenRecovery();
        Is("a small part of a blueprint alone proves nothing: many ships have the same rotor head", string.Join(" ", Shown(server, world).Entries.Select(i => i.Entry.Ship!.Number)), "204 200");

        Console.WriteLine("-- dismissing");
        Put("_aimed", ((int?)null, new Vector3D(10, 0, 0)));
        WorldStore.OpenRecovery();
        view = Shown(server, world);
        WorldStore.Dismiss(view.Entries[0].Entry);
        Is("it goes, the other one stays", $"{Entries(WorldStore.Recovery!.Entries.Select(i => i.Entry))}, {WorldStore.Recovery.Result}", "Miner for 200: 3, This ship will not be suggested again.");
        Is("  it is not open any more", Ships(world), "last 204, open 200");
        string list = Path.Combine(root, "DecalStudio", "dismissed-ships.json");
        Until(server, () => File.Exists(list));
        Set(world, "Newcomers", Newcomers(100, false));
        Is("  the world is left without saving and loaded again: it does not come back", $"{Entries(Compare(world, server, origin).Result)}, {Ships(world)}", "Miner for 200: 3, last 204, open 200");
        Set(world, "Newcomers", Newcomers(100, false));
        Is("  nor in a copy of the world", Entries(Compare(world, server, origin.Copied("Copy")).Result), "Miner for 200: 3");
        Set(world, "Newcomers", Newcomers(100, false));
        Is("  in another world the same number is another ship", Entries(Compare(world, server, origin with { World = Guid.NewGuid() }).Result), "Miner for 204: 2 of 3 | Miner for 200: 3");
        Set(world, "Newcomers", Newcomers(204, true, 200));
        Put("_aimed", ((int?)204, new Vector3D(10, 0, 0)));
        WorldStore.OpenRecovery();
        view = Shown(server, world);
        Is("  aimed at, it can still be recovered", Entries(view.Entries.Select(i => i.Entry)), "Miner for 204: 2 of 3 | Miner for 200: 3");
        WorldStore.Dismiss(view.Entries[0].Entry);
        Is("  what was not suggested cannot be dismissed", $"{view.Entries[0].Entry.Ship!.Suggested}, {WorldStore.Recovery!.Entries.Count} left", "False, 2 left");
        Put("_aimed", ((int?)200, new Vector3D(10, 0, 0)));
        WorldStore.OpenRecovery();
        view = Shown(server, world);
        WorldStore.Dismiss(view.Entries[0].Entry);
        Is("  one that is suggested and aimed at stays in the list, but is not suggested any more", $"{Entries(WorldStore.Recovery!.Entries.Select(i => i.Entry))}, {WorldStore.Recovery.Entries[0].Entry.Ship!.Suggested}, {Ships(world)}", "Miner for 200: 3, False, last 204, open ");

        Console.WriteLine("-- recovering, only what was confirmed");
        Is("until here nothing came onto a ship", Counts(server, 5, 7, 8, 9, 200, 201, 202, 203, 204), "0 3 1 0 0 1 0 0 0");
        ClientTick("TakeOver", null, world);
        string Do(RecoveryEntry entry, int[] decals, bool replace = false)
        {
            WorldStore.Recover(entry, decals, replace);
            return Shown(server, world).Result ?? "nothing";
        }
        RecoveryEntry for200 = WorldStore.Recovery.Entries[0].Entry;
        SavedDecal[] before = [.. WorldStore.Now(server)!.Decals];
        Is("all three", Do(for200, [0, 1, 2]), "Recovered 3 decals.");
        Is("  they are there", Counts(server, 5, 7, 8, 9, 200, 201, 202, 203, 204), "0 3 1 0 3 1 0 0 0");
        Is("  the same as on the ship of the blueprint, and each its own", $"{Content(On(server, 200)) == Content(hull)}, {WorldStore.Now(server)!.Decals.Select(d => d.Mark).Distinct().Count()} of {WorldStore.Now(server)!.Decals.Count}", "True, 8 of 8");
        Is("  all others are as they were", before.All(b => WorldStore.Now(server)!.Decals.Any(d => ReferenceEquals(d, b))) ? "yes" : "NO", "yes");
        Is("  there is nothing more to recover for it, and no new state of the world in the list", WorldStore.Recovery!.Entries.Count + "", "0");
        Is("the same again: nothing comes twice", $"{Do(for200, [0, 1, 2])} {Counts(server, 200)}", "Nothing was changed: this ship has decals now. 3");
        TestDecal.Undo(client); ClientTick("Publish", world);
        Is("undo takes them all away, and nothing else", Counts(server, 5, 7, 8, 9, 200, 201, 202, 203, 204), "0 3 1 0 0 1 0 0 0");
        TestDecal.Redo(client); ClientTick("Publish", world);
        Is("redo brings them back", Counts(server, 200), "3");
        TestDecal.Undo(client); ClientTick("Publish", world);
        Is("undone, they can be recovered again, now two of them", $"{Do(for200, [0, 2])} {Counts(server, 200)}, {Content(On(server, 200)) == Content([hull[0], hull[2]])}", "Recovered 2 decals. 2, True");
        Is("  the third one is still offered while the player aims at the ship", string.Join(" | ", WorldStore.Recovery.Entries.Select(i => $"{i.Entry.WorldName}: {string.Join(" ", i.Fits.Select(f => f.Fit))}")), "Miner: Here Fits Here");
        Is("  and comes alone, whatever is asked for", $"{Do(for200, [0, 1, 2])} {Counts(server, 200)}", "Recovered 1 decal. 3");
        Is("two ships of the same blueprint have nothing to do with each other", $"{Do(Entry(5), [0, 1, 2])} {Counts(server, 5, 7, 200)}", "Recovered 3 decals. 3 3 3");
        TestDecal.Undo(client); ClientTick("Publish", world);
        Is("  undoing the last one", Counts(server, 5, 7, 200), "0 3 3");
        Is("the blueprint itself is as it was", file.AsSpan().SequenceEqual(File.ReadAllBytes(Path.Combine(BlueprintFiles.Dir("Miner"), Ours))) ? "yes" : "NO", "yes");

        RecoveryEntry Entry(int ship)
        {
            Put("_aimed", ((int?)ship, new Vector3D(10, 0, 0)));
            WorldStore.OpenRecovery();
            return Shown(server, world).Entries.First(i => i.Entry.Ship!.Number == ship).Entry;
        }
        RecoveryEntry for5 = Entry(5);
        ((IList)WorldType.GetField("Waiting", Any)!.GetValue(world)!).Add(Activator.CreateInstance(WaitingType, BlueprintTests.Decal(12, grid: 5)));
        Is("the player has put a decal on the ship meanwhile: it is left alone", $"{Do(for5, [0, 1, 2])} {Counts(server, 5)}", "Nothing was changed: this ship has decals now. 1");
        RecoveryEntry for204 = Entry(204);
        Is("a changed ship gets what fits", $"{Do(for204, [0, 1], replace: true)} {Counts(server, 7, 200, 204)}", "Recovered 2 decals. 3 3 2");
        There[server].RemoveAll(g => Numbers[g.Entity.Data.Entity] == 204);
        Is("  the ship is deleted: they are not saved", Saved().Decals.Count(d => d.Grid == 204) + "", "0");
        Is("in the log", Wrong(), "nothing");

        Console.WriteLine("-- the server has much to do");
        Call("KeepNow", world, WorldStore.Now(server), origin with { Saved = DateTime.UtcNow }, null, RecoveryReason.Saved);
        There[server].Add(Living(230, "Late", 30, miner));
        bool busy = true;
        void Occupy() => ((System.Collections.Concurrent.ConcurrentQueue<Func<Session, bool>>)Get("Questions")!).Enqueue(_ => !busy);
        Occupy();
        Put("_aimed", ((int?)230, default(Vector3D)));
        WorldStore.OpenRecovery();
        Until(server, () => WorldStore.Recovery is { Busy: false }, () => Call("TickRecovery", world));
        RecoveryView early = WorldStore.Recovery!;
        Is("the states of the world do not wait for the blueprints", $"{string.Join(" | ", early.Entries.Select(i => i.Source))}, still comparing: {early.Comparing}", "Recovery copy, still comparing: True");
        busy = false;
        view = Shown(server, world);
        Is("  these come on top when they are there, and nothing else changes", $"{Entries(view.Entries.Take(1).Select(i => i.Entry))}, {view.Entries.Count}, {ReferenceEquals(view.Entries[^1], early.Entries[0])}", "Miner for 230: 3, 2, True");
        busy = true; Occupy();
        WorldStore.OpenRecovery();
        Until(server, () => WorldStore.Recovery is { Busy: false }, () => Call("TickRecovery", world));
        Is("  while they are compared again, they stay in the list", $"{Entries(WorldStore.Recovery!.Entries.Take(1).Select(i => i.Entry))}, {WorldStore.Recovery.Entries.Count}, still comparing: {WorldStore.Recovery.Comparing}", "Miner for 230: 3, 2, still comparing: True");
        busy = false;
        Is("  and are there only once then", Shown(server, world).Entries.Count + "", "2");
        busy = true; Occupy(); Put("_patience", TimeSpan.FromMilliseconds(200));
        WorldStore.OpenRecovery();
        view = Shown(server, world);
        Is("  it takes too long: the player is told", $"{view.Entries.Count}, {view.Result}", "1, The blueprints could not be compared. Open Recover again.");
        busy = false;
        Until(server, () => ((ICollection)Get("Questions")!).Count == 0);
        Is("in the log", Wrong(), "nothing");
        Put("_patience", TimeSpan.FromSeconds(20));
        There[server].AddRange(Enumerable.Range(301, 105).Select(n => Living(n, "Many", n, miner)));
        Set(world, "Newcomers", Newcomers(300, false));
        found = Compare(world, server, origin);
        Is("more than a hundred ships: the others stay open for the next time", $"{found.Result.Count} found, {((ICollection<int>)Of(Of(world, "Newcomers")!, "Open")!).Count} open", "100 found, 105 open");
        Set(world, "Newcomers", Newcomers(405, false, 301, 302, 303, 304, 305));
        Is("  and are compared then", Compare(world, server, origin).Result.Count + "", "5");
        There[server].RemoveAll(g => Numbers[g.Entity.Data.Entity] is 230 or > 300);
        Said(); Logged.Clear();

        Console.WriteLine("-- what can happen in between");
        // A small ship that is exactly like a blueprint.
        File.WriteAllBytes(Path.Combine(Directory.CreateDirectory(BlueprintFiles.Dir("Small")).FullName, Ours), BlueprintDecals.Pack([new BlueprintShip(new(Blueprints.PlanOf(Ship(2, 6, 0))), [0, 0, 0])
        {
            Decals = ShipDecals.Of([BlueprintTests.Decal(1)], BlueprintTests.Assets.ToDictionary(a => a.Id, a => a.Png)),
        }]).File!);
        There[server] = [Living(7, "Miner", 0, miner), Living(240, "Miner", 80, miner), Living(241, "Miner", 95, miner), Living(244, "Changed", 20, changed), Living(250, "Small", 5, BlocksOf(2, 6))];
        string For() => string.Join(" ", WorldStore.Recovery!.Entries.Where(i => i.Entry.Ship != null).Select(i => i.Entry.Ship!.Number + (i.Entry.Ship.Suggested ? "" : " (not suggested)")));
        void Look(int? aimed)
        {
            Put("_aimed", (aimed, new Vector3D(10, 0, 0)));
            WorldStore.OpenRecovery();
            Until(server, () => WorldStore.Recovery is { Busy: false }, () => Call("TickRecovery", world));
        }
        Set(world, "Newcomers", Newcomers(250, true, 240, 241, 244));
        Look(null); Shown(server, world);
        busy = true; Occupy(); Look(null);
        Is("opened again, it still compares", $"{For()}, {WorldStore.Recovery!.Comparing}", "244 240 241, True");
        WorldStore.Dismiss(WorldStore.Recovery.Entries.First(i => i.Entry.Ship?.Number == 244).Entry);
        busy = false; Shown(server, world);
        Is("  one is dismissed meanwhile: it does not come back", $"{For()}, {WorldStore.Recovery!.Result} {Ships(world)}", "240 241, This ship will not be suggested again. last 250, open 240 241");
        var waits = (IList)WorldType.GetField("Waiting", Any)!.GetValue(world)!;
        object own = Activator.CreateInstance(WaitingType, BlueprintTests.Decal(12, grid: 240))!;
        waits.Add(own); ClientTick("Publish", world); waits.Remove(own); ClientTick("Publish", world);
        Is("the player puts a decal on a suggested ship and takes it off again: it is not suggested any more", Ships(world), "last 250, open 241");
        Look(240); Shown(server, world);
        Is("  aimed at, it can have those of the blueprint", For(), "240 (not suggested) 241");
        WorldStore.Recover(WorldStore.Recovery!.Entries[0].Entry, [0, 1, 2], false);
        waits.Add(own);
        Is("  but not if it gets another decal in the moment after the click", $"{Shown(server, world).Result} {Counts(server, 240)}", "Nothing was changed: this ship has decals now. 1");
        waits.Remove(own); ClientTick("Publish", world);
        ((Dismissed)Get("Unwanted")!).Add(origin, 244, Blueprints.PlanOf(Ship(changed, 0)).Fingerprint);
        Set(world, "Newcomers", Newcomers(230, false, 241, 244, 250));
        Look(null); Shown(server, world);
        Is("Recover is opened before the ships were compared after loading: no dismissed or small one", For(), "241");
        Look(250); Shown(server, world);
        Is("  a small one that is exactly the same only if the player aims at it", For(), "250 (not suggested) 241");
        Is("  and it is not suggested later either", Entries(Compare(world, server, origin).Result), "Miner for 241: 3 | Miner for 240: 3");
        Look(null);
        RecoveryEntry lost = Shown(server, world).Entries.First(i => i.Entry.Ship?.Number == 241).Entry;
        There[server].RemoveAll(g => Numbers[g.Entity.Data.Entity] == 241);
        long since = Stopwatch.GetTimestamp();
        Until(server, () => Stopwatch.GetElapsedTime(since).TotalSeconds > 0.7);
        Is("the ship is destroyed while the question is open", $"{Do(lost, [0, 1, 2])} {Counts(server, 241)}, {For()}", "Nothing was changed: this ship is not here any more. 0, 240");
        Is("in the log", Wrong(), "nothing");

        Console.WriteLine("-- back in an older save the game gives numbers a second time");
        There[server] = [Living(7, "Miner", 0, miner), Living(11, "Another one", 0, miner)];
        ((Dismissed)Get("Unwanted")!).Add(origin, 11, "what the first one was built of");
        Set(world, "Newcomers", Newcomers(10, false));
        Is("a ship was dismissed: not the other one that has its number now", Entries(Compare(world, server, origin).Result), "Miner for 11: 3");
        // An autosave without decals takes what is known from the main save, which is newer: that one has seen ships up to 20.
        Set(world, "Newcomers", Newcomers(20, false));
        Compare(world, server, origin);
        Is("the numbers of a newer save do not hide ships that come later", $"{Ships(world)} | {Ships(Saved())}", "last 11, open  | last 11, open ");
        There[server].Add(Living(12, "Placed later", 0, miner));
        Set(world, "Newcomers", Newcomers(11, false));
        Is("  this one came later", Entries(Compare(world, server, origin).Result), "Miner for 12: 3");
        Directory.Delete(BlueprintFiles.Dir("Small"), true);
        There[server] = [Living(5, "Old one", 50, miner), Living(200, "Miner", 80, miner)];
        Set(world, "Newcomers", Newcomers(210, true));
        Said(); Logged.Clear();

        Console.WriteLine("-- all decals of a ship or of the world are only removed if the player says so");
        int done = 0;
        var question = Dialog.Question("Remove decals?", DecalWheel.RemoveQuestion(5, "A {0} ship"), "Remove", () => done++);
        Is("what it says", $"{question.Title} | {question.Content} | {question.ConfirmOptionText} | {question.CancelOption} | first {question.Definition.SelectedOption}",
            "Remove decals? | Remove all 5 decals on \"A (0) ship\"? You can undo this. | Remove | Cancel | first Cancel");
        question.Option2(); question.OnCloseRequested(new System.ComponentModel.HandledEventArgs()); Dialog.Tick();
        Is("Cancel and Escape do nothing", done + "", "0");
        question.Option1();
        Is("Remove does it with the next tick, once", $"{done} {Then()} {Then()}", "0 1 1");
        question.Option1(); Dialog.Close(); Dialog.Tick();
        Is("  not if the paint gun was put away meanwhile", done + "", "1");
        int Then() { Dialog.Tick(); return done; }
        int all = WorldStore.WaitingCount;
        typeof(DecalMode).GetField("_removeAll", Any)!.SetValue(null, (true, (Entity?)null));
        typeof(DecalMode).GetMethod("AskToRemoveAll", Any)!.Invoke(null, [client]);
        Is("the game cannot show it: nothing is removed, and the player is told", $"{WorldStore.WaitingCount == all && all > 0}, {Dialog.IsOpen}, {Said()}", "True, False, The decals were not removed: the game could not show the question.");
        Logged.Clear();

        Console.WriteLine("-- when something is not as expected");
        Found left = System.Threading.Tasks.Task.Run(() => (Found)Call("Compare", world, server, origin)!);
        Until(other, () => left.IsCompleted);
        Said(); Call("Suggest", world, left);
        Is("the world is closed before its server has answered", $"{left.Status}, said {Said()}", "Canceled, said nothing");
        Put("_aimed", ((int?)5, default(Vector3D)));
        Put("_patience", TimeSpan.FromMilliseconds(200));
        var alone = System.Threading.Tasks.Task.Run(() => (Found)Call("OfBlueprints", world, origin, server, ((int?)200, default(Vector3D)))!);
        Is("the server does not answer: the window goes on without blueprints", alone.Wait(TimeSpan.FromSeconds(8)) ? alone.Result == null ? "not known" : "SOMETHING" : "WAITS", "not known");
        Until(server, () => ((ICollection)Get("Questions")!).Count == 0);
        File.WriteAllBytes(Path.Combine(BlueprintFiles.Dir("Miner"), Ours), file[..^5]);
        Set(world, "Newcomers", Newcomers(100, false));
        There[server].Add(Living(220, "Miner", 0, miner));
        Is("the file of the blueprint is damaged: nothing is suggested", Entries(Compare(world, server, origin).Result), "");
        Directory.Delete(BlueprintFiles.Dir("Miner"), true);
        Set(world, "Newcomers", Newcomers(100, false));
        Is("the blueprint was deleted", Entries(Compare(world, server, origin).Result), "");
    }
}
