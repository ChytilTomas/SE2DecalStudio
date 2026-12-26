using System.Collections;
using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using HarmonyLib;
using Keen.Game2.Client.GameSystems.Blueprints;
using Keen.Game2.Simulation.GameSystems.BlockPlacement;
using Keen.Game2.Simulation.GameSystems.GridId;
using Keen.Game2.Simulation.RuntimeSystems.Serialization;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Accessors;
using Keen.VRage.DCS.Components;
using Keen.VRage.DCS.Definitions;
using Keen.VRage.DCS.ObjectBuilders;
using Keen.VRage.Library.Filesystem;
using Keen.VRage.Library.Filesystem.StorageManagers;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Threading;
using Keen.VRage.Library.Utils;
using Keen.VRage.Library.Utils.Cloning;
using SE2Core;
using SE2DecalStudio.Content;
using SE2DecalStudio.Game;
using GameTask = Keen.VRage.Library.Threading.Task;
using BlueprintTask = Keen.VRage.Library.Threading.Task<Keen.Game2.Client.GameSystems.Blueprints.BlueprintEntityBundle?>;
using SpawnTask = Keen.VRage.Library.Threading.Task<Keen.VRage.DCS.Components.Entity[]>;
using Folder = Keen.VRage.Library.Filesystem.StorageManagers.Container<Keen.Game2.Client.GameSystems.Blueprints.BlueprintMetadata>;
using static Scenarios;

/// <summary>
/// The plugin's own code for copied ships and blueprints, put into the classes of the installed game by its own core, just as when the game starts.
/// Only what needs a running game is replaced: living ships, how the game writes and reads a ship, and how it makes new ones.
/// </summary>
static partial class BlueprintCode
{
    const BindingFlags Any = BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    const string Ours = "decalstudio.vrb", Native = ".container-info, grid.json.vrb, snapshot.vrb", KeptThere = "The decals that were in this blueprint before are kept in its folder.";

    static string Other(int number) => $".decalstudio-other-{number}.vrb";

    static void Set(object o, string name, object? value)
    {
        for (Type? t = o.GetType(); t != null; t = t.BaseType)
            if (t.GetProperty(name, Any | BindingFlags.DeclaredOnly)?.GetSetMethod(true) is { } set) { set.Invoke(o, [value]); return; }
            else if (t.GetField(name, Any | BindingFlags.DeclaredOnly) is { } field) { field.SetValue(o, value); return; }
        throw new MissingMemberException(o.GetType().Name, name);
    }

    static T Empty<T>() => (T)RuntimeHelpers.GetUninitializedObject(typeof(T));

    // ---- Ships

    static EntityCompositeDefinition Composite(params (Type Component, Keen.VRage.Library.Definitions.Definition? Definition)[] parts)
    {
        var b = new EntityCompositeDefinition.Builder(parts.Length);
        for (int i = 0; i < parts.Length; i++)
            (b.Ids[i], b.Types[i], b.Definitions[i], b.Tags[i]) = (new Guid(i + 1, 0, 0, new byte[8]), parts[i].Component, parts[i].Definition, [DefaultTag.Get(parts[i].Component)]);
        var composite = new EntityCompositeDefinition();
        typeof(EntityCompositeDefinition).GetMethod("Assign", Any)!.Invoke(composite, [b]);
        return composite;
    }

    static EntityObjectBuilder Make(EntityCompositeDefinition composite, params object?[] parts)
    {
        var made = new EntityObjectBuilder { Definition = composite, ObjectBuilders = [], DebugName = "test" };
        for (int i = 0; i < parts.Length; i++)
            made.ObjectBuilders.Add(composite.Ids[i], parts[i]);
        return made;
    }

    /// <summary>Kinds of blocks: most are one cell, the last ones two and three cells long.</summary>
    static readonly (CubeBlockDefinition Block, EntityCompositeDefinition Composite)[] Kinds = Enumerable.Range(0, 8).Select(i =>
    {
        var block = Empty<CubeBlockDefinition>();
        Set(block, "Guid", new Guid(i, 9, 9, new byte[8]));
        Set(block, "OccupiedGridCellsGroups", System.Collections.Immutable.ImmutableArray.Create(new BoundingBoxI(Vector3I.Zero, new Vector3I(0, 0, Math.Max(0, i - 5)))));
        return (block, Composite((typeof(CubeBlockComponent), block), (typeof(ChildTransformComponent), null)));
    }).ToArray();

    static readonly EntityCompositeDefinition GridComposite = Composite((typeof(CubeGridComponent), null), (typeof(HierarchyComponent), null), (typeof(WorldTransformComponent), null));

    static EntityObjectBuilder Block(int kind, Vector3I cell, Quaternion turn) =>
        Make(Kinds[kind].Composite, null, new ChildTransformComponentObjectBuilder { TransformWithEulerHint = new RelativeTransform(CubeGridCoords.GridToLocal(cell), turn) });

    static readonly Quaternion[] Turns = (from f in Base6Directions.EnumDirections from u in Base6Directions.EnumDirections where Vector3I.Dot(f.GetIntVector(), u.GetIntVector()) == 0
                                          select Quaternion.CreateFromForwardUp(f.GetIntVector(), u.GetIntVector())).ToArray();

    /// <summary>What the game writes down for a ship. The same seed is the same ship.</summary>
    static EntityObjectBuilder Ship(int seed, int length, double at) => Ship(BlocksOf(seed, length), at);

    static IEnumerable<(int Kind, Vector3I Cell, Quaternion Turn)> BlocksOf(int seed, int length)
    {
        var random = new Random(seed);
        for (int x = 0; x < length; x++)
            for (int y = 0; y < 3; y++)
                yield return (random.Next(6), new(x, y, 0), Turns[random.Next(24)]);
    }

    static EntityObjectBuilder Ship(IEnumerable<(int Kind, Vector3I Cell, Quaternion Turn)> made, double at)
    {
        var blocks = new HierarchyComponentObjectBuilder();
        foreach (var (kind, cell, turn) in made)
            blocks.AddChild(Block(kind, cell, turn));
        return Make(GridComposite, null, blocks, new WorldTransformComponentObjectBuilder { TransformWithEulerHint = new WorldTransform(new Vector3D(at, 0, 0), Quaternion.Identity) });
    }

    static EntityBundle Bundle(params EntityObjectBuilder[] ships)
    {
        var bundle = new EntityBundle();
        foreach (EntityObjectBuilder ship in ships)
            bundle.Add(ship, null, true);
        return bundle;
    }

    /// <summary>Hull, rotor head and piston head.</summary>
    static EntityBundle Miner() => Bundle(Ship(1, 20, 0), Ship(2, 6, 7), Ship(3, 4, -4));

    // ---- Living ships: their number, and that they are ships, is all that the plugin asks for

    static readonly ConcurrentDictionary<DEntity, int> Numbers = new();
    static int _next = 100;

    static CubeGridComponent Living(int number)
    {
        var (entity, grid) = (Empty<Entity>(), Empty<CubeGridComponent>());
        var data = (DEntity)Activator.CreateInstance(typeof(DEntity), Any, null, [number, 1u], null)!;
        object context = default(DEntityContext);
        typeof(DEntityContext).GetField("Entity")!.SetValue(context, data);
        var composition = new CompositionData(1);
        composition.Add(DefaultTag.Get(typeof(CubeGridComponent)).ID, 0);
        Set(entity, "Data", context); Set(entity, "CompositionData", composition); Set(grid, "Entity", entity);
        entity.Components = [grid];
        Numbers[data] = number;
        return grid;
    }

    static Session NewSession()
    {
        var session = Empty<Session>();
        Set(session, "Lifetime", Keen.VRage.Library.Threading.LifetimeToken.FromLifetime(new CancellableLifetime("test")));
        return session;
    }

    static SimpleEntitySpawnerSessionComponent Spawner(Session session)
    {
        var spawner = Empty<SimpleEntitySpawnerSessionComponent>();
        Set(spawner, "Session", session);
        return spawner;
    }

    // ---- In place of the game's own parts

    static CubeGridComponent[] _ships = [];
    static Func<EntityBundle?> _inFile = () => null;
    static readonly List<int[]> Placed = [];
    static string? _fails;

    static bool GetGridId(DEntityContext gridData, ref int __result) { __result = Numbers.GetValueOrDefault(gridData.Entity, -1); return false; }

    /// <summary>The ships in a bundle, each with its living one, and at the end the game's own copy that does not know those.</summary>
    static bool SerializeGridToBundle(CubeGridComponent grid, ref (EntityBundle, BoundingBoxI)? __result)
    {
        if (_fails == "copying") { __result = null; return false; }
        EntityBundle living = Miner();
        for (int i = 0; i < _ships.Length; i++)
            living.AssignEntity(_ships[i].Entity, i);
        __result = (living.DetachBundleFromLivingEntities(), default);
        return _fails != "copying, at the end" ? false : throw new InvalidOperationException(_fails);
    }

    /// <summary>The game copies marked blocks of a ship in another way, see BlockPlacerNetworkStories.PartialCopyGrid.</summary>
    static EntityBundle CopyPart()
    {
        EntityBundle living = Miner();
        for (int i = 0; i < _ships.Length; i++)
            living.AssignEntity(_ships[i].Entity, i);
        return living.DetachBundleFromLivingEntities();
    }

    static bool UpdateGridData(BlueprintWriter __instance, ref GameTask __result) { __result = BlueprintFiles.WriteShip(__instance.Blueprint.Container, _fails == "writing"); return false; }

    static bool TryLoadGridAsync(object lifetime, ref BlueprintTask __result)
    {
        __result = Read(lifetime, _inFile());
        return false;
        static async BlueprintTask Read(object lifetime, EntityBundle? ship)
        {
            await GameTask.SetLifetime(lifetime);
            await System.Threading.Tasks.Task.Delay(20);
            return ship == null ? null : new(ship);
        }
    }

    static bool SpawnBundle(GameEntitySerializer.BundleInitArgs bundle, bool allowAsyncSpawn, ref SpawnTask __result)
    {
        Entity[] ships = [.. Enumerable.Range(0, bundle.Bundle.Roots).Select(_ => Living(Interlocked.Increment(ref _next)).Entity)];
        __result = allowAsyncSpawn ? Later(ships, _fails) : _fails != null ? GameTask.FromException<Entity[]>(new InvalidOperationException(_fails)) : new SpawnTask(ships);
        return false;
        static async SpawnTask Later(Entity[] ships, string? fails)
        {
            await GameTask.SetLifetime(BlueprintFiles.Lifetime);
            await System.Threading.Tasks.Task.Delay(20);
            return fails != null ? throw new InvalidOperationException(fails) : ships;
        }
    }

    /// <summary>What goes from the player's side to the server's and back is copied by the game's own cloner if both are in one process, see NetworkStoryPatchPlan.</summary>
    static EntityBundle HandOver(EntityBundle bundle)
    {
        var context = new CloningContext();
        return CloningHelper.Clone(new BlockPlacerEntityBundle(bundle, default), ref context).Bundle;
    }

    /// <summary>The player's tool makes a copy, hands it to the server, and that makes two more.</summary>
    static int[] Place(EntityBundle bundle, Session where, bool wait = true)
    {
        Entity[] ships = W(Spawner(where).SpawnBundle(new() { Bundle = HandOver(bundle.CloneBundle()).DeepClone().DeepClone() }, wait));
        int[] numbers = [.. ships.Select(s => GridHelper.GetGridId(s.Data))];
        Placed.Add(numbers);
        return numbers;
    }

    /// <summary>In survival the game takes all but the main ship out before placing: these are the lines of BlockPlacerNetworkStories.TryRemoveSubgrids.</summary>
    static EntityBundle WithoutSubgrids(EntityBundle bundle)
    {
        bundle = bundle.CloneBundle();
        for (int num = bundle.RootBuilders.Length - 1; num > 0; num--)
            bundle.RemoveAt(num);
        return bundle;
    }

    /// <summary>What the plugin wrote into its log. Lines with something in capitals tell that something went wrong.</summary>
    static readonly ConcurrentQueue<string> Logged = new();

    /// <summary>What the player was told. There is no screen here to show it on, and the plugin says so.</summary>
    static readonly ConcurrentQueue<string> Announced = new();

    static bool Write(string __0)
    {
        Logged.Enqueue(__0);
        if (__0.StartsWith("Message: ") && !__0.StartsWith("Message: could not be shown"))
            Announced.Enqueue(__0[9..]);
        return false;
    }

    static string Wrong()
    {
        string[] wrong = [.. Logged.Where(l => l.Contains(" error: ") || l.Contains("OFF") || l.Contains("LOST") || l.Contains("FAILED") || l.Contains("DID NOT"))];
        Logged.Clear();
        return wrong.Length == 0 ? "nothing" : string.Join(" | ", wrong);
    }

    // ---- The world

    static readonly ConcurrentQueue<string> Messages = (ConcurrentQueue<string>)typeof(WorldStore).GetField("Messages", Any)!.GetValue(null)!;
    static readonly Type WorldType = typeof(WorldStore).GetNestedType("World", Any)!, WaitingType = typeof(WorldStore).GetNestedType("Waiting", Any)!;

    static string Said()
    {
        string all = string.Join(" | ", Messages);
        Messages.Clear();
        return all == "" ? "nothing" : all;
    }

    static object World(Session server, params SavedDecal[] decals)
    {
        object world = Activator.CreateInstance(WorldType)!;
        Set(world, "ServerSession", new WeakReference<Session>(server)); Set(world, "Decided", true);
        foreach (SavedDecal decal in decals)
            ((IList)WorldType.GetField("Waiting", Any)!.GetValue(world)!).Add(Activator.CreateInstance(WaitingType, decal));
        var pictures = (Dictionary<string, byte[]>)WorldType.GetField("Pictures", Any)!.GetValue(world)!;
        foreach (DecalAsset asset in BlueprintTests.Assets)
            pictures[asset.Id] = asset.Png;
        ((IList)typeof(WorldStore).GetField("Worlds", Any)!.GetValue(null)!).Add(world);
        ClientTick("Publish", world);
        return world;
    }

    static void ClientTick(string what, params object?[] with) => typeof(WorldStore).GetMethod(what, Any)!.Invoke(null, with);

    static SavedDecal[] On(Session server, int grid) => [.. WorldStore.Now(server)!.Decals.Where(d => d.Grid == grid)];

    static string Content(IEnumerable<SavedDecal> decals) => string.Join('\n', decals.Select(d => JsonSerializer.Serialize(d with { Grid = 0 }, WorldFile.Json)));

    static string Counts(Session server, params int[] grids) => string.Join(" ", grids.Select(g => On(server, g).Length));

    static Folder Save(string name, EntityBundle bundle, bool commit = true)
    {
        Folder c = W(FileSystem.AppData.TryGetContainer<BlueprintMetadata>(new ContainerId(name))) ?? W(FileSystem.AppData.CreateContainer<BlueprintMetadata>(new ContainerId(name)));
        BlueprintWriter w = BlueprintFiles.Writer(c); w.UserInfo.DisplayName = name;
        W(w.UpdateGridData(new BlueprintEntityBundle(bundle)));
        W(commit ? w.CommitAsync() : w.DiscardAsync());
        return c;
    }

    static EntityBundle Open(string name, object? lifetime = null) => W(BlueprintFiles.Writer(BlueprintFiles.Open(name)).Blueprint.TryLoadGridAsync(lifetime ?? BlueprintFiles.Lifetime))!.Bundle;

    static Feature _merging = null!, _undoing = null!, _holograms = null!;

    static Feature Start()
    {
        Console.WriteLine("\n== The plugin's own code for blueprints ==");
        var replaced = new Harmony("replaced");
        foreach (var (type, name) in new[] { (typeof(GridHelper), nameof(GetGridId)), (typeof(GridSerializationExtensions), nameof(SerializeGridToBundle)), (typeof(BlueprintWriter), nameof(UpdateGridData)),
                     (typeof(Blueprint), nameof(TryLoadGridAsync)), (typeof(SimpleEntitySpawnerSessionComponent), nameof(SpawnBundle)) })
            replaced.Patch(AccessTools.DeclaredMethod(type, name), new HarmonyMethod(typeof(BlueprintCode), name) { priority = Priority.Last });
        replaced.Patch(AccessTools.DeclaredMethod(typeof(SE2Core.Log), "Write"), new HarmonyMethod(typeof(BlueprintCode), nameof(Write)));
        Feature feature = Feature.Define("Blueprints", Blueprints.Declare);
        (_merging, _undoing) = (Feature.Define("Merging", Blueprints.DeclareMerging, feature), Feature.Define("Undo", NativeUndo.Declare, feature));
        _holograms = Feature.Define("Holograms", Blueprints.DeclareHolograms, _merging);
        Feature.InstallAll(new Harmony("plugin"));
        Is("put into the game", string.Join(", ", new[] { feature, _merging, _undoing, _holograms }.Select(f => f.On ? "on" : "OFF: " + f.OffReason)), "on, on, on, on");
        return feature;
    }

    public static int All()
    {
        Feature feature = Start();
        Blocks();
        Session server = NewSession(), client = NewSession();
        typeof(Sessions).GetProperty("Server", Any)!.GetSetMethod(true)!.Invoke(null, [server]);
        SavedDecal[] hull = [BlueprintTests.Decal(2, grid: 7), BlueprintTests.Wrapped(9) with { Grid = 7 }, BlueprintTests.Decal(5, 2, 1, 7)], head = [BlueprintTests.Decal(1, 3, 2, 8)], other = [BlueprintTests.Decal(0, grid: 55)];
        object world = World(server, [.. hull, .. head, .. other]);
        _ships = [Living(7), Living(8), Living(9)];

        Console.WriteLine("-- a ship with a rotor and a piston is copied and pasted twice");
        EntityBundle copy = HandOver(GridSerializationExtensions.SerializeGridToBundle(_ships[0], null, server)!.Value.Item1);
        int[] first = Place(copy, server), second = Place(copy, server, wait: false);
        Is("decals on hull, rotor, piston of the first and the second", Counts(server, [.. first, .. second]), "3 1 0 3 1 0");
        Is("they are the same as on the original", first.Concat(second).Chunk(3).All(s => Content(On(server, s[0])) == Content(hull) && Content(On(server, s[1])) == Content(head)) ? "yes" : "no", "yes");
        SavedDecal[] all = [.. WorldStore.Now(server)!.Decals];
        Is("each has its own identity", $"{all.Select(d => d.Mark).Distinct().Count()} of {all.Length}", "13 of 13");
        Is("the original ship", Counts(server, 7, 8, 9, 55), "3 1 0 1");
        ClientTick("TakeOver", null, world);
        Is("after the client has taken them over", Counts(server, [7, 8, 9, 55, .. first, .. second]), "3 1 0 1 3 1 0 3 1 0");
        var waiting = (IList)WorldType.GetField("Waiting", Any)!.GetValue(world)!;
        foreach (object gone in waiting.Cast<object>().Where(w => ((SavedDecal)WaitingType.GetField("Decal", Any)!.GetValue(w)!).Grid == first[0]).ToList())
            waiting.Remove(gone);
        ClientTick("Publish", world);
        Is("all removed from the first hull: only there", Counts(server, [7, 8, .. first, .. second]), "3 1 0 1 0 3 1 0");
        Is("the player's copy still has them", Counts(server, Place(copy, server)), "3 1 0");
        Is("the game leaves out rotor and piston, as in survival: the hull keeps its own", Counts(server, Place(WithoutSubgrids(copy), server)), "3");
        Is("  and in creative after that all three have theirs", Counts(server, Place(copy, server)), "3 1 0");
        Is("a preview on the client's side gets none", Counts(server, Place(copy, client)), "0 0 0");
        Is("one block of it gets none", Counts(server, Place(GridSerializationExtensions.SerializeGridToBundle(_ships[0], null, server, new Vector3I(2, 0, 0))!.Value.Item1, server)), "0 0 0");
        _fails = "copying";
        Is("a ship that cannot be copied leaves nothing behind", $"{(GridSerializationExtensions.SerializeGridToBundle(_ships[0], null, server) == null ? "no copy" : "copy")}, {(typeof(Blueprints).GetField("_copying", Any)!.GetValue(null) == null ? "nothing" : "SOMETHING")}", "no copy, nothing");
        _fails = "copying, at the end"; string stop = "none";
        try { GridSerializationExtensions.SerializeGridToBundle(_ships[0], null, server); } catch (InvalidOperationException ex) { stop = ex.Message; }
        _fails = null;
        Is("the game breaks off while it copies: whoever asked is told as always", stop, "copying, at the end");
        Is("  a part of the ship copied after that gets none of its decals", Counts(server, Place(CopyPart(), server)), "0 0 0");
        Is("  and the whole ship gets them again", Counts(server, Place(GridSerializationExtensions.SerializeGridToBundle(_ships[0], null, server)!.Value.Item1, server)), "3 1 0");
        foreach (bool wait in new[] { true, false })
        {
            _fails = "the game's own problem";
            string problem = "none";
            try { Place(copy, server, wait); } catch (Exception ex) { problem = (ex.InnerException ?? ex).Message; }
            Is($"the game cannot make the ships{(wait ? "" : ", at once")}: whoever asked is told as always", problem, "the game's own problem");
        }
        _fails = null;
        Is("whoever cannot wait gets the ships at once", Spawner(server).SpawnBundle(new() { Bundle = copy.CloneBundle() }, false).IsCompleted ? "yes" : "no", "yes");

        Is("in the log", Wrong(), "nothing");

        Console.WriteLine("-- it is saved as a blueprint and placed twice from there");
        Save("Miner", copy);
        Is("files", BlueprintFiles.Files(BlueprintFiles.Dir("Miner")), ".container-info, decalstudio.vrb, grid.json.vrb, snapshot.vrb"); Is("said", Said(), "nothing");
        byte[] file = File.ReadAllBytes(Path.Combine(BlueprintFiles.Dir("Miner"), Ours));
        _inFile = Miner;
        EntityBundle opened = Open("Miner"); Is("said", Said(), "nothing");
        first = Place(opened, server); second = Place(opened, server);
        Is("decals", Counts(server, [.. first, .. second]), "3 1 0 3 1 0");
        Is("the same as on the ship that was saved", Content(On(server, first[0]).Concat(On(server, second[1]))) == Content(hull.Concat(head)) ? "yes" : "no", "yes");
        Is("pictures", string.Join(" ", WorldStore.Now(server)!.Decals.Where(d => d.Grid == first[0]).Select(d => WorldStore.Now(server)!.Pictures[d.Asset].AsSpan().SequenceEqual(BlueprintTests.Assets.First(a => a.Id == d.Asset).Png) ? "same" : "OTHER").Distinct()), "same");
        Is("the game leaves out rotor and piston of the blueprint", $"{Counts(server, Place(WithoutSubgrids(opened), server))}, said {Said()}", "3, said nothing");
        Is("placing changes nothing in the blueprint", file.AsSpan().SequenceEqual(File.ReadAllBytes(Path.Combine(BlueprintFiles.Dir("Miner"), Ours))) ? "same" : "CHANGED", "same");
        DateTime written = File.GetLastWriteTimeUtc(Path.Combine(BlueprintFiles.Dir("Miner"), Ours));
        Save("Miner", opened);
        Is("saved again as it is", $"{BlueprintFiles.Files(BlueprintFiles.Dir("Miner"))}, {(file.AsSpan().SequenceEqual(File.ReadAllBytes(Path.Combine(BlueprintFiles.Dir("Miner"), Ours))) ? "same" : "CHANGED")}", ".container-info, decalstudio.vrb, grid.json.vrb, snapshot.vrb, same");

        Is("in the log", Wrong(), "nothing");

        Console.WriteLine("-- the ship in it is replaced while the plugin is off");
        _inFile = () => Bundle(Ship(40, 20, 0), Ship(41, 6, 7));
        opened = Open("Miner");
        Is("said", Said(), "The decals of this blueprint were made for another ship, so they are not shown. They stay in the blueprint.");
        Is("decals", Counts(server, Place(opened, server)), "0 0");
        Is("the file", file.AsSpan().SequenceEqual(File.ReadAllBytes(Path.Combine(BlueprintFiles.Dir("Miner"), Ours))) ? "same" : "CHANGED", "same");
        Save("Miner", opened);
        Is("saved again: what was made for the other ship is put aside", BlueprintFiles.Files(BlueprintFiles.Dir("Miner")), $".container-info, {Other(1)}, grid.json.vrb, snapshot.vrb"); Is("said", Said(), KeptThere);
        Is("  and is whole", file.AsSpan().SequenceEqual(File.ReadAllBytes(Path.Combine(BlueprintFiles.Dir("Miner"), Other(1)))) ? "yes" : "NO", "yes");
        File.Copy(Path.Combine(BlueprintFiles.Dir("Miner"), Other(1)), Path.Combine(BlueprintFiles.Dir("Miner"), Ours));
        _inFile = Miner;
        Is("  and works again if it is renamed by hand", $"{Counts(server, Place(Open("Miner"), server))}, {Said()}", "3 1 0, nothing");

        Is("in the log", Wrong(), "nothing");

        Console.WriteLine("-- files that cannot be used, and a ship that cannot be read");
        byte[] broken = (byte[])file.Clone(); broken[file.Length / 2] ^= 1;
        foreach (var (what, bytes) in new[] { ("damaged", broken), ("cut off", file[..200]), ("empty", []), ("larger than allowed", new byte[BlueprintDecals.MaxFile + 1]) })
        {
            File.WriteAllBytes(Path.Combine(BlueprintFiles.Dir("Miner"), Ours), bytes);
            Is(what, $"{Counts(server, Place(Open("Miner"), server))}, {Said()}", "0 0 0, The decals of this blueprint cannot be shown: " + (what switch
            {
                "damaged" => "the file is damaged", "larger than allowed" => "there is more in it than is allowed", "empty" => "not a decal file", _ => "the file is cut off",
            }) + ". The ship itself is complete.");
            Is("  the file", new FileInfo(Path.Combine(BlueprintFiles.Dir("Miner"), Ours)).Length + "", bytes.Length + "");
        }
        Save("Miner", copy);
        Is("the ship is saved again: decals of its own, the unusable file is put aside", $"{Counts(server, Place(Open("Miner"), server))}, {new FileInfo(Path.Combine(BlueprintFiles.Dir("Miner"), Other(2))).Length == BlueprintDecals.MaxFile + 1}, {Said()}", $"3 1 0, True, {KeptThere}");
        for (byte i = 3; i <= 7; i++)
        {
            File.WriteAllBytes(Path.Combine(BlueprintFiles.Dir("Miner"), Ours), [i]);
            Save("Miner", copy);
        }
        Said();
        Is("again and again: the last five are kept", string.Join(" ", Directory.GetFiles(BlueprintFiles.Dir("Miner"), ".decalstudio*").Order().Select(f => $"{Path.GetFileName(f)[19..^4]}:{File.ReadAllBytes(f)[0]}")), "3:3 4:4 5:5 6:6 7:7");
        _inFile = () => null;
        Is("the game cannot read the ship", W(BlueprintFiles.Writer(BlueprintFiles.Open("Miner")).Blueprint.TryLoadGridAsync(BlueprintFiles.Lifetime)) == null ? $"no ship, {Said()}" : "ship", "no ship, nothing");
        var tool = new CancellableLifetime("tool");
        _inFile = Miner;
        BlueprintTask stopped = BlueprintFiles.Writer(BlueprintFiles.Open("Miner")).Blueprint.TryLoadGridAsync(tool);
        tool.Cancel();
        string end = "a ship";
        try { W(stopped); } catch (Exception ex) { end = (ex.InnerException ?? ex).GetType().Name; }
        Is("the player puts the tool away while it is being read", $"{end}, {Said()}", "TaskCanceledException, nothing");

        Is("in the log", Wrong(), "nothing");

        Console.WriteLine("-- saving that is given up, that fails, and ships without decals");
        file = File.ReadAllBytes(Path.Combine(BlueprintFiles.Dir("Miner"), Ours));
        _ships = [Living(55), Living(56), Living(57)];
        EntityBundle plain = GridSerializationExtensions.SerializeGridToBundle(_ships[1], null, server)!.Value.Item1;      // ship 55 is only beside it
        _ships = [Living(60), Living(61), Living(62)];
        plain = GridSerializationExtensions.SerializeGridToBundle(_ships[0], null, server)!.Value.Item1;
        Save("Miner", plain, commit: false);
        Is("given up: the decals are still there", file.AsSpan().SequenceEqual(File.ReadAllBytes(Path.Combine(BlueprintFiles.Dir("Miner"), Ours))) ? "yes" : "NO", "yes");
        _fails = "writing"; string failed = "nothing";
        try { Save("Failed", copy); } catch (Exception ex) { failed = (ex.InnerException ?? ex).Message; }
        Is("the game cannot write the ship: whoever asked is told as always", failed, "the game's own problem"); _fails = null;

        // As if the disk were full.
        static void Full(Stream output) { output.Write(new byte[5000]); output.Flush(); throw new IOException("no space"); }
        foreach (string name in new[] { "Miner", "Fresh" })
        {
            Folder at = name == "Miner" ? BlueprintFiles.Open(name) : W(FileSystem.AppData.CreateContainer<BlueprintMetadata>(new ContainerId(name)));
            BlueprintWriter saving = BlueprintFiles.Writer(at); saving.UserInfo.DisplayName = name;
            W(BlueprintFiles.WriteShip(at, false));
            string problem = "none";
            try { W(BlueprintFile.Write(at, "decalstudio", Full, BlueprintFiles.Lifetime)); } catch (Exception ex) { problem = (ex.InnerException ?? ex).Message; }
            W(saving.CommitAsync());
            string[] files = [.. BlueprintFiles.Files(BlueprintFiles.Dir(name)).Split(", ").Where(f => !f.StartsWith(".decalstudio-other"))];
            Is($"the disk is full while our file is written, {(name == "Miner" ? "over an older one: that one stays, whole" : "a new blueprint: no half file")}",
                $"{problem} | {string.Join(", ", files)} | {(files.Contains(Ours) ? file.AsSpan().SequenceEqual(File.ReadAllBytes(Path.Combine(BlueprintFiles.Dir(name), Ours))) ? "same" : "OTHER" : "none")}",
                name == "Miner" ? $"no space | .container-info, {Ours}, grid.json.vrb, snapshot.vrb | same" : $"no space | {Native} | none");
        }
        Folder locked = BlueprintFiles.Open("Fresh");
        BlueprintWriter writer = BlueprintFiles.Writer(locked);
        using (var files = new FileContainerAdapter<BlueprintMetadata>(locked))
        {
            Stream inUse = W(files.OpenWriteStream(".decalstudio-new"));
            W(writer.UpdateGridData(new BlueprintEntityBundle(copy)));
            Is("our file cannot be written at all: the player is told", Said(), "The decals could not be saved with the blueprint. The ship is saved.");
            inUse.Dispose();
            W(files.DeleteFileIfPresent(".decalstudio-new"));
        }
        W(writer.CommitAsync());
        Is("  and the ship is saved", BlueprintFiles.Files(BlueprintFiles.Dir("Fresh")), Native);
        Save("Fresh", copy);
        Is("  the next time it works", $"{BlueprintFiles.Files(BlueprintFiles.Dir("Fresh"))} | {Said()}", ".container-info, decalstudio.vrb, grid.json.vrb, snapshot.vrb | nothing");

        Save("Plain", plain);
        Is("an ordinary blueprint", BlueprintFiles.Files(BlueprintFiles.Dir("Plain")), Native);
        Is("  placed", $"{Counts(server, Place(Open("Plain"), server))}, {Said()}", "0 0 0, nothing");
        Save("Unknown", Miner());
        Is("a ship of which nothing is known, into a new blueprint", BlueprintFiles.Files(BlueprintFiles.Dir("Unknown")), Native);
        Save("Miner", Miner());
        Is("  and over one with decals: they stay", file.AsSpan().SequenceEqual(File.ReadAllBytes(Path.Combine(BlueprintFiles.Dir("Miner"), Ours))) ? "yes" : "NO", "yes");
        Folder c = W(FileSystem.AppData.CreateContainer<BlueprintMetadata>(new ContainerId("Wrong")));
        W(BlueprintFiles.Writer(c).UpdateGridData(null!));
        Is("an error of ours before anything is written: the game's own part is done", feature.On && BlueprintFiles.Read(c, "grid.json") != null ? "yes" : "NO", "yes");
        W(c.RollbackAsync());
        string[] logged = [.. Logged.Where(l => l.Contains(" error: ") || l.Contains("FAILED")).Select(l => l.Split('\n')[0].Split(':')[0])];
        Is("in the log: only what was done on purpose", $"{string.Join(" | ", logged)}{(Logged.Any(l => l.Contains("LOST") || l.Contains("DID NOT") || l.Contains("OFF")) ? " AND MORE" : "")}",
            "Blueprint | Feature \"Blueprints\" error");
        Logged.Clear();

        Twice(server);
        Together(server);
        Is("in the log", Wrong(), "nothing");
        Is("still on after all of this", feature.On ? "on" : "OFF: " + feature.OffReason, "on");
        return Bad;
    }

    static void Blocks()
    {
        Console.WriteLine("-- which cell a block is known by, all kinds in all 24 directions");
        var random = new Random(3);
        var blocks = new HierarchyComponentObjectBuilder();
        var expected = new Dictionary<Cell, string>();
        for (int n = 0; n < 24 * Kinds.Length; n++)
        {
            var at = new Vector3I(n * 5, random.Next(-20, 20), random.Next(-20, 20));
            (int kind, Quaternion turn) = (n / 24, Turns[n % 24]);
            blocks.AddChild(Block(kind, at, turn));
            // Its cells one by one, instead of the game's formula for the whole box.
            Vector3I[] cells = [.. Enumerable.Range(0, Math.Max(0, kind - 5) + 1).Select(z => at + Vector3I.Round(Vector3.Transform(new Vector3(0, 0, z), turn)))];
            expected[new(cells.Min(c => c.X), cells.Min(c => c.Y), cells.Min(c => c.Z))] = $"{kind}/{n % 24}";
        }
        ShipPlan plan = Blueprints.PlanOf(Make(GridComposite, null, blocks, new WorldTransformComponentObjectBuilder()));
        Is("cells", plan.Kinds.Keys.ToHashSet().SetEquals(expected.Keys) ? "as expected" : "OTHERS", "as expected");
        Is("each kind and each direction has its own name", plan.Kinds.Values.Distinct().Count() + "", 24 * Kinds.Length + "");
        Is("a ship and its copy", Blueprints.PlanOf(Ship(1, 20, 0)).Fingerprint == Blueprints.PlanOf(Ship(1, 20, 3).DeepClone()).Fingerprint ? "same" : "DIFFERENT", "same");
        Is("a ship without blocks", Blueprints.PlanOf(Make(GridComposite, null, new HierarchyComponentObjectBuilder(), null)).BlockCount + "", "0");
    }

    static void Twice(Session server)
    {
        ((IList)typeof(WorldStore).GetField("Worlds", Any)!.GetValue(null)!).Clear();
        object world = World(server, BlueprintTests.Decal(0, grid: 5));
        WorldStore.Arrive(server, 70, ShipDecals.Of([BlueprintTests.Decal(1), BlueprintTests.Wrapped(2)], BlueprintTests.Assets.ToDictionary(a => a.Id, a => a.Png)));
        object? grids = WorldType.GetField("Grids", Any)!.GetValue(world);
        for (int i = 0; i < 3; i++)
        {
            Set(world, "Grids", null);
            try { ClientTick("TakeOver", null, world); Is("it fails", "NO", "yes"); } catch (TargetInvocationException) { }
        }
        string before = Counts(server, 5, 70);
        Set(world, "Grids", grids);
        ClientTick("TakeOver", null, world);
        Is("taking a ship over fails three times: its decals are there all the time, and once", $"{before}, {Counts(server, 5, 70)}, {((IList)WorldType.GetField("Waiting", Any)!.GetValue(world)!).Count} wait, {((ICollection)WorldType.GetField("Arriving", Any)!.GetValue(world)!).Count} arrive", "1 2, 1 2, 3 wait, 0 arrive");
    }

    /// <summary>Ships arrive on the server's thread while the client takes them over and the game saves the world.</summary>
    static void Together(Session server)
    {
        Console.WriteLine("-- ships are placed while the client takes them over and the world is saved, each on its own thread");
        const int ships = 1500;
        ((IList)typeof(WorldStore).GetField("Worlds", Any)!.GetValue(null)!).Clear();
        object world = World(server, BlueprintTests.Decal(0, grid: 5));
        ShipDecals decals = ShipDecals.Of([BlueprintTests.Decal(1), BlueprintTests.Wrapped(2)], BlueprintTests.Assets.ToDictionary(a => a.Id, a => a.Png));
        var queue = (ICollection)WorldType.GetField("Arriving", Any)!.GetValue(world)!;
        int arrived = 0, looked = 0, wrong = 0;
        var arriving = System.Threading.Tasks.Task.Run(() => { for (int i = 0; i < ships; i++) { WorldStore.Arrive(server, 1000 + i, decals); Volatile.Write(ref arrived, i + 1); if (i % 7 == 0) Thread.Sleep(1); } });
        var client = System.Threading.Tasks.Task.Run(() => { while (!arriving.IsCompleted || queue.Count > 0) { if (queue.Count > 0) ClientTick("TakeOver", null, world); else ClientTick("Publish", world); } });
        var saving = System.Threading.Tasks.Task.Run(() =>
        {
            while (!client.IsCompleted)
            {
                int before = Volatile.Read(ref arrived);
                SavedWorld now = WorldStore.Now(server)!;
                looked++;
                var on = now.Decals.GroupBy(d => d.Grid).ToDictionary(g => g.Key, g => g.Count());
                if (now.Decals.Select(d => d.Mark).Distinct().Count() != now.Decals.Count || on.GetValueOrDefault(5) != 1 || Enumerable.Range(1000, before).Any(g => on.GetValueOrDefault(g) != 2) || now.Decals.Any(d => !now.Pictures.ContainsKey(d.Asset)))
                    wrong++;
            }
        });
        System.Threading.Tasks.Task.WaitAll([arriving, client, saving], TimeSpan.FromSeconds(60));
        Is($"decals missing, doubled or without a picture in one of {looked} looks", wrong + "", "0");
        Is("in the end", WorldStore.Now(server)!.Decals.Count + "", 2 * ships + 1 + "");
    }
}
