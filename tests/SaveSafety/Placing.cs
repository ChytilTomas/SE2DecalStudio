using System.Collections;
using HarmonyLib;
using Keen.Game2.Simulation.GameSystems.GridId;
using Keen.Game2.Simulation.GameSystems.UndoRedo;
using Keen.Game2.Simulation.GameSystems.UndoRedo.EntityReferences;
using Keen.Game2.Simulation.GameSystems.UndoRedo.UndoableActions;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Accessors;
using Keen.VRage.DCS.Components;
using Keen.VRage.DCS.ObjectBuilders;
using Keen.VRage.Library.Mathematics;
using SE2Core;
using SE2DecalStudio;
using SE2DecalStudio.Content;
using SE2DecalStudio.Game;
using static Scenarios;

/// <summary>
/// Phase 7.2: ships with decals that are added to others, placed in rows and by symmetry, copied in part, and taken away and brought back by the game's undo. The bundles and what is
/// done to them are the game's own classes; the lines around them are those of BlockPlacerNetworkStories. Replaced are what makes living ships, and how a decal is drawn.
/// </summary>
static partial class BlueprintCode
{
    // ---- A living ship that can lose and get blocks, on one side

    static readonly Dictionary<(Entity Grid, Vector3I Cell), Entity> BlockAt = [];

    static CubeBlockComponent AddLiving(CubeGridComponent grid, (int Kind, Vector3I Cell, Quaternion Turn) made)
    {
        CubeBlockComponent block = LivingBlock(made);
        var entity = Empty<Entity>();
        object context = default(DEntityContext);
        typeof(DEntityContext).GetField("Entity")!.SetValue(context, (DEntity)Activator.CreateInstance(typeof(DEntity), Any, null, [Interlocked.Increment(ref _next) + 1_000_000, 1u], null)!);
        var composition = new CompositionData(1);
        composition.Add(DefaultTag.Get(typeof(CubeBlockComponent)).ID, 0);
        Set(entity, "Data", context); Set(entity, "CompositionData", composition); Set(block, "Entity", entity); Set(block, "Grid", grid);
        entity.Components = [block];
        BlockAt[(grid.Entity, block.GetFirstOccupiedCell())] = entity;
        return block;
    }

    static bool GetBlock(CubeGridComponent __instance, Vector3I position, ref Entity? __result) { __result = BlockAt.GetValueOrDefault((__instance.Entity, position)); return false; }

    /// <summary>Notes where the block is, which only a living one can say.</summary>
    static bool AddGridPastingData() => false;

    // ---- Placing, as BlockPlacerNetworkStories does it

    /// <param name="onto">The ship that gets the blocks, or null for a new one.</param>
    /// <param name="copies">Where each copy goes: cells, and how it is turned.</param>
    static (EntityBundle Bundle, Dictionary<Entity, Entity> Parents)? PlaceOnTarget(EntityBundle bundle, Entity? onto, params (Vector3I To, Quaternion Turn)[] copies)
    {
        EntityBundle? all = null, target = null;
        var parents = new Dictionary<Entity, Entity>();
        if (onto == null)
        {
            target = bundle.DeepClone().DeepClone();        // PlaceStandalone, then PlaceOnTargetImpl
            target.AssignEntity(Living(-5).Entity, target.RootBuilders[0]);
        }
        foreach (var (to, turn) in copies)
        {
            var rotation = new MatrixI(new IntegerOrientation(turn));
            Quaternion quaternion = ((RelativeTransform)rotation.GetFloatMatrix()).Orientation;
            Matrix matrix = rotation.GetFloatMatrix();
            EntityBundle copy = bundle.CloneBundle();
            EntityObjectBuilder ship = copy.Builders[0];
            copy.TransformBundle(new WorldTransform(new Vector3D(CubeGridCoords.GridToLocal(to)), quaternion));
            copy.Remove(ship);
            foreach (EntityObjectBuilder block in ship.OB<HierarchyComponent, HierarchyComponentObjectBuilder>().Children)
            {
                ChildTransformComponentObjectBuilder place = block.OB<ChildTransformComponent, ChildTransformComponentObjectBuilder>();
                Vector3 turned = Vector3.TransformNormal(place.Transform.Position, in matrix);
                place.Transform.Orientation = quaternion * place.Transform.Orientation;
                place.Transform.Position = to * 0.25f + turned;
                if (onto != null)
                {
                    Entity stub = Living(-6).Entity;
                    // Each a number of its own: the game finds them in the bundle by it.
                    copy.Add(block, stub, isRoot: true);
                    parents.Add(stub, onto);
                }
                else
                    target!.RootBuilders[0].OB<HierarchyComponent, HierarchyComponentObjectBuilder>().Children.Add(Guid.NewGuid(), block);
            }
            all ??= new EntityBundle();
            all.Add(copy);
        }
        if (target != null)
        {
            if (all != null)
                target.Add(all);
            all = target;
        }
        return all == null ? null : (all, parents);
    }

    /// <summary>The new ships' numbers, those of blocks left out.</summary>
    static int[] Put(Session server, EntityBundle bundle, CubeGridComponent? onto, bool wait, params (Vector3I To, Quaternion Turn)[] copies)
    {
        var (all, parents) = PlaceOnTarget(bundle, onto?.Entity, copies)!.Value;
        Entity[] ships = W(Spawner(server).SpawnBundle(new() { Bundle = all, EntityParents = parents }, wait));
        return [.. ships.Where((_, i) => all.Builders[i].TryGetOB<HierarchyComponent, HierarchyComponentObjectBuilder>() != null).Select(s => GridHelper.GetGridId(s.Data))];
    }

    // ---- What must be true of a copy

    static EntityObjectBuilder? BlockOf(IEnumerable<EntityObjectBuilder> blocks, int[] cell) => blocks.FirstOrDefault(b =>
        b.Definition.TryGetDefinition<CubeBlockComponent, CubeBlockDefinition>() is { } kind && kind.GetTransformedOccupiedCellGroups(b.OB<ChildTransformComponent, ChildTransformComponentObjectBuilder>().Transform)[0].Min is var c && c.X == cell[0] && c.Y == cell[1] && c.Z == cell[2]);

    /// <summary>Each box and the middle, seen from a block: the same before and after, however the ship was turned.</summary>
    static List<Vector3> SeenFrom(RelativeTransform block, SavedDecal decal)
    {
        var seen = new List<Vector3>();
        Quaternion back = Quaternion.Conjugate(block.Orientation);
        void Point(Vector3 at) => seen.Add(Vector3.Transform(at - block.Position, back));
        foreach (SavedPatch box in decal.Patches ?? [new(decal.Position, decal.Orientation, decal.Size, 0, 0, false)])
            foreach (Vector3 corner in new Vector3[] { new(1, 1, 1), new(-1, 1, 1), new(1, -1, 1), new(1, 1, -1) })
                Point(new Vector3(box.Position[0], box.Position[1], box.Position[2]) + Vector3.Transform(corner * new Vector3(box.Size[0], box.Size[1], box.Size[2]) * 0.5f, new Quaternion(box.Orientation[0], box.Orientation[1], box.Orientation[2], box.Orientation[3])));
        if (decal.Aim is { } aim)
        {
            var middle = new Vector3(aim[0], aim[1], aim[2]);
            Point(middle); Point(middle + new Vector3(aim[3], aim[4], aim[5])); Point(middle + new Vector3(aim[6], aim[7], aim[8]));
        }
        return seen;
    }

    /// <summary>Whether a decal lies on a copy of its blocks as it did on the blocks themselves. Knows nothing about how the copy was moved.</summary>
    static string Lies(SavedDecal original, IReadOnlyList<EntityObjectBuilder> ship, SavedDecal copy, IReadOnlyList<EntityObjectBuilder> blocks)
    {
        for (int i = 0; i < original.Blocks.Length; i++)
        {
            if (copy.Gone.Contains(i) != original.Gone.Contains(i))
                return $"block {i} is {(copy.Gone.Contains(i) ? "gone" : "there")}";
            if (original.Gone.Contains(i))
                continue;
            if (BlockOf(ship, original.Blocks[i]) is not { } before || BlockOf(blocks, copy.Blocks[i]) is not { } after)
                return $"no block at {string.Join(",", copy.Blocks[i])}";
            if (!ReferenceEquals(before.Definition, after.Definition))
                return "another kind of block";
            RelativeTransform from = before.OB<ChildTransformComponent, ChildTransformComponentObjectBuilder>().Transform, to = after.OB<ChildTransformComponent, ChildTransformComponentObjectBuilder>().Transform;
            if (SeenFrom(from, original).Zip(SeenFrom(to, copy)).Any(p => (p.First - p.Second).Length() > 2e-3f))
                return "somewhere else on its block";
        }
        return "as it was";
    }

    static string Judge(string[] all) => all.Distinct().ToArray() is [var one] ? $"{all.Length} {one}" : string.Join(" | ", all.GroupBy(a => a).Select(g => $"{g.Count()} {g.Key}"));

    // ---- The client's side of drawing

    static readonly List<string> Drew = [];

    /// <summary>As the plugin's own, but nothing is drawn.</summary>
    static bool RestoreDecal(SavedDecal saved, DecalAsset asset, Entity grid, bool settled, TestDecal.PlacedDecal? old, ref TestDecal.RestoreResult __result)
    {
        var blocks = new Entity?[saved.Blocks.Length];
        var gone = saved.Gone.ToHashSet();
        for (int i = 0; i < blocks.Length; i++)
        {
            if (gone.Contains(i))
                continue;
            blocks[i] = BlockAt.GetValueOrDefault((grid, new Vector3I(saved.Blocks[i][0], saved.Blocks[i][1], saved.Blocks[i][2])));
            if (blocks[i] == null && !settled) { __result = TestDecal.RestoreResult.BlocksMissing; return false; }
            if (blocks[i] == null) gone.Add(i);
        }
        if (gone.Count == blocks.Length) { __result = TestDecal.RestoreResult.Lost; return false; }
        var drawn = Empty<TestDecal.PlacedDecal>();
        Set(drawn, "_record", saved); Set(drawn, "Grid", grid); Set(drawn, "Asset", asset); Set(drawn, "Patches", Array.Empty<TestDecal.Patch>());
        Set(drawn, "Coverage", new CoverageMap<Entity>(saved.Cells, blocks, gone, null, null));
        object ledger = Ledger;
        // As its Add and Replace, without asking the owners to tell when they go.
        var all = (IList)ledger.GetType().GetField("_entries", Any)!.GetValue(ledger)!;
        object entry = Activator.CreateInstance(all.GetType().GetGenericArguments()[0], Any, null, [drawn, grid, drawn.Coverage.Blocks.ToHashSet()], null)!;
        if (old != null)
            all[all.Count - 1 - ((IEnumerable<TestDecal.PlacedDecal>)ledger.GetType().GetProperty("Decals")!.GetValue(ledger)!).ToList().IndexOf(old)] = entry;       // it says the newest first
        else
            all.Add(entry);
        Drew.Add($"{saved.Blocks[0][0]}{(old != null ? " mended" : "")}");
        __result = TestDecal.RestoreResult.Restored;
        return false;
    }

    /// <summary>As the plugin's own, with the ships that there are here.</summary>
    static bool GridOf(SavedDecal record, WeakReference<Entity> last, ref Entity? __result)
    {
        List<CubeGridComponent> grids = There[Sessions.Client!];
        __result = last.TryGetTarget(out Entity? own) && grids.Exists(g => ReferenceEquals(g.Entity, own)) ? own
            : grids.FindAll(g => Numbers[g.Entity.Data.Entity] == record.Grid) is [var one] ? one.Entity : null;
        return false;
    }

    static object Ledger => typeof(TestDecal).GetField("Ledger", Any)!.GetValue(null)!;

    /// <summary>The client notices that a block or a ship is gone.</summary>
    static void Leave(CubeGridComponent grid, params Entity[] blocks)
    {
        foreach (Entity gone in blocks.Length > 0 ? blocks : [grid.Entity])
        {
            foreach (var key in BlockAt.Where(b => ReferenceEquals(b.Value, gone) || (blocks.Length == 0 && ReferenceEquals(b.Key.Grid, gone))).Select(b => b.Key).ToList())
                BlockAt.Remove(key);
            object ledger = Ledger;
            ((IDictionary)ledger.GetType().GetField("_watched", Any)!.GetValue(ledger)!)[gone] = 1;
            object result = ledger.GetType().GetMethod("OwnerRemoved")!.Invoke(ledger, [gone])!;
            foreach (TestDecal.PlacedDecal kept in (IEnumerable)result.GetType().GetField("Item2")!.GetValue(result)!)
                kept.Coverage.Remove(gone);
            var removed = ((IEnumerable)result.GetType().GetField("Item1")!.GetValue(result)!).Cast<TestDecal.PlacedDecal>().Reverse().ToList();
            if (blocks.Length == 0)
                WorldStore.GridLeft(Sessions.Client!, gone, removed.Select(d => (d.Record, d.Asset)).ToList());
            WorldStore.Changed();
        }
    }

    // ---- The game's undo: the lists it keeps are its own, what it does to living ships is done here

    static CubeGridComponent[] _undoGrids = [];
    static Func<object, bool>? _remove, _spawn;

    static bool NoteBlocks(AddRemoveBlocksBase __instance, Entity grid, IEnumerable<Entity> entities) { Note(__instance, [grid], [.. entities]); return false; }
    static bool NoteShip(AddRemoveGridBase __instance, Entity grid) { Note(__instance, [grid, .. _undoGrids.Select(g => g.Entity)], []); return false; }

    static readonly EntityReferenceCollection References = new();

    static EntityToken Token(Entity? entity)
    {
        var (tokens, entities, uses) = ((Dictionary<Entity, EntityToken>)Of(References, "_entityToToken")!, (Dictionary<EntityToken, Entity?>)Of(References, "_tokenToEntity")!, (Dictionary<EntityToken, int>)Of(References, "_referenceCounter")!);
        if (entity != null && tokens.TryGetValue(entity, out EntityToken known))
            return known;
        var token = new EntityToken(Guid.NewGuid());
        (entities[token], uses[token]) = (entity, 1);
        if (entity != null)
            tokens[entity] = token;
        return token;
    }

    /// <summary>The entity behind a token is gone, or another one has come in its place.</summary>
    static void Become(Entity was, Entity? now)
    {
        var (tokens, entities) = ((Dictionary<Entity, EntityToken>)Of(References, "_entityToToken")!, (Dictionary<EntityToken, Entity?>)Of(References, "_tokenToEntity")!);
        if (!tokens.Remove(was, out EntityToken token))
            token = entities.First(e => e.Value == null).Key;
        entities[token] = now;
        if (now != null)
            tokens[now] = token;
    }

    static readonly Dictionary<object, (Entity Grid, List<EntityToken> Blocks)> Steps = new(ReferenceEqualityComparer.Instance);

    static void Note(object step, Entity[] grids, Entity[] blocks)
    {
        var (builder, tokens) = (new EntityBundle(), new Dictionary<EntityObjectBuilder, EntityToken>());
        foreach (Entity grid in blocks.Length > 0 ? _undoGrids.Select(g => g.Entity) : grids)
        {
            EntityObjectBuilder written = Written[grid];
            builder.Add(written, null, true);
            tokens.Add(written, Token(grid));
        }
        List<EntityToken> list = [.. blocks.Select(Token)];
        Set(step, "_references", References); Set(step, "_grid", Token(grids[0])); Set(step, "_builder", builder); Set(step, "_collectedTokens", tokens);
        if (step is AddRemoveBlocksBase)
            Set(step, "_blocks", list);
        Steps[step] = (grids[0], list);
    }

    /// <summary>What the game writes down for a living ship.</summary>
    static readonly Dictionary<Entity, EntityObjectBuilder> Written = new(ReferenceEqualityComparer.Instance);

    static UndoRedoResult Result(bool done) => UndoRedoResult.WithEmptyResultParameter(done ? UndoRedoResultStates.Success : UndoRedoResultStates.CriticalFailure);
    static bool Removes(object __instance, ref UndoRedoResult __result) { __result = Result(_remove!(__instance)); return false; }
    static bool Spawns(object __instance, ref UndoRedoResult __result) { __result = Result(_spawn!(__instance)); return false; }

    static string Say(Session server, params int[] grids) => string.Join("; ", grids.Select(g => string.Join(" ", On(server, g).Select(d => $"{d.Blocks[0][0]}{(d.Gone.Length > 0 ? "-" + string.Join("", d.Gone) : "")}"))));

    /// <param name="undo">The game's undo, or everything else. Two parts, so that they can run at the same time.</param>
    public static void Placing(string root, bool undo)
    {
        Prepare(root);
        PreparePlacing();
        if (undo)
            TakenBack();
        else
        {
            Merging();
            PartsOfShips();
        }
        Is("still on after all of this", $"{_merging.On} {_undoing.On} {Hooks.BlueprintFeature.On}", "True True True");
    }

    /// <summary>What living blocks, ships and the game's undo are here.</summary>
    static void PreparePlacing()
    {
        var replaced = new Harmony("placing");
        void Replace(System.Reflection.MethodBase of, string by) => replaced.Patch(of, new HarmonyMethod(typeof(BlueprintCode), by) { priority = Priority.Last });
        Replace(AccessTools.DeclaredMethod(typeof(CubeGridComponent), "GetBlock", [typeof(Vector3I)]), nameof(GetBlock));
        Replace(AccessTools.DeclaredMethod(typeof(GridSerializationExtensions), "AddGridPastingData"), nameof(AddGridPastingData));
        foreach (string name in new[] { nameof(SessionOf), nameof(GameOf) })
            Replace(AccessTools.DeclaredMethod(typeof(WorldStore), name), name);
        Replace(AccessTools.DeclaredMethod(typeof(TestDecal), "GridOf"), nameof(GridOf));
        Replace(AccessTools.DeclaredMethod(typeof(TestDecal), "Restore"), nameof(RestoreDecal));
        Replace(AccessTools.DeclaredConstructor(typeof(AddRemoveBlocksBase), [typeof(Entity), typeof(IEnumerable<Entity>)]), nameof(NoteBlocks));
        Replace(AccessTools.DeclaredConstructor(typeof(AddRemoveGridBase), [typeof(Entity)]), nameof(NoteShip));
        foreach (Type type in new[] { typeof(AddRemoveBlocksBase), typeof(AddRemoveGridBase) })
        {
            Replace(AccessTools.DeclaredMethod(type, type == typeof(AddRemoveGridBase) ? "RemoveGrid" : "RemoveBlocks"), nameof(Removes));
            Replace(AccessTools.DeclaredMethod(type, type == typeof(AddRemoveGridBase) ? "SpawnGrid" : "SpawnBlocks"), nameof(Spawns));
        }
    }

    /// <summary>A ship with long blocks, and a decal on many of them.</summary>
    static readonly List<(int Kind, Vector3I Cell, Quaternion Turn)> Long = [.. from x in Enumerable.Range(0, 8) from y in Enumerable.Range(0, 3) select ((x * 5 + y * 3) % 8, new Vector3I(x * 4, y * 4 - 4, (x + y) % 3), Turns[(x * 7 + y * 11) % 24])];

    /// <summary>On the given blocks of this ship, from one side to the other.</summary>
    static SavedDecal OnBlocks(int grid, int asset, params int[] blocks)
    {
        object[] things = [.. blocks.Select(_ => new object())];
        var map = new CoverageMap<object>((u, _) => things[Math.Clamp((int)((u + 0.5f) * things.Length), 0, things.Length - 1)]);
        int[] First(int block)
        {
            Vector3I c = Kinds[Long[block].Kind].Block.GetTransformedOccupiedCellGroups(new RelativeTransform(CubeGridCoords.GridToLocal(Long[block].Cell), Long[block].Turn))[0].Min;
            return [c.X, c.Y, c.Z];
        }
        Vector3 at = CubeGridCoords.GridToLocal(Long[blocks[0]].Cell) + new Vector3(0.1f, 0.05f, 0.2f);
        return BlueprintTests.Decal(0, asset, 0, grid) with
        {
            Name = $"on {string.Join(" ", blocks)}", Position = [at.X, at.Y, at.Z], Orientation = [0.5f, 0.5f, -0.5f, 0.5f], Size = [blocks.Length, 0.5f, 0.3f], Cells = map.SaveCells(),
            Blocks = [.. map.AllBlocks.Select(b => First(blocks[Array.IndexOf(things, b)]))], Aim = [at.X, at.Y, at.Z, 0, 0, 1, 0, 1, 0],
        };
    }

    static (int, int, int)? KindCell(EntityObjectBuilder block) =>
        block.Definition.TryGetDefinition<CubeBlockComponent, CubeBlockDefinition>() is { } kind && block.TryGetOB<ChildTransformComponent, ChildTransformComponentObjectBuilder>() is { } place
            ? kind.GetTransformedOccupiedCellGroups(place.Transform)[0].Min is var c ? (c.X, c.Y, c.Z) : null : null;

    static void Merging()
    {
        Session server = NewSession(), client = NewSession();
        typeof(Sessions).GetProperty("Server", Any)!.GetSetMethod(true)!.Invoke(null, [server]);
        typeof(Sessions).GetProperty("Client", Any)!.GetSetMethod(true)!.Invoke(null, [client]);
        There[client] = [];
        SavedDecal[] ours = [OnBlocks(7, 0, 0, 3, 6), OnBlocks(7, 1, 7) with { Size = [2f, 3f, 0.3f] }, OnBlocks(7, 2, 21, 22, 23)], theirs = [BlueprintTests.Decal(40, grid: 50), BlueprintTests.Decal(42, 1, grid: 50)], head = [BlueprintTests.Decal(1, 3, 2, 8)];
        Console.WriteLine("-- a ship with decals is added to another one that has some, in all 24 directions");
        EntityObjectBuilder hull = Ship(Long, 0);
        EntityObjectBuilder[] parts = [.. hull.TryGetDirectChilds()];
        var (all, order, marks) = (new List<string>(), true, true);
        CubeGridComponent dock = Living(50);
        foreach (Quaternion turn in Turns)
            foreach (bool wait in new[] { true, false })
            {
                ((IList)Get("Worlds")!).Clear();
                World(server, [.. ours, .. head, .. theirs]);
                EntityBundle bundle = Bundle(hull.DeepClone());
                Blueprints.Tie(bundle.Builders[0], WorldStore.Now(server)!, 7, false);
                var to = new Vector3I(100, -30, 17);
                var (made, parents) = PlaceOnTarget(HandOver(bundle.CloneBundle()), dock.Entity, (to, turn))!.Value;
                EntityObjectBuilder[] blocks = [.. made.Builders];
                W(Spawner(server).SpawnBundle(new() { Bundle = made, EntityParents = parents }, wait));
                SavedDecal[] on = On(server, 50);
                order &= Content(on.Take(2)) == Content(theirs) && on.Skip(2).Select(d => d.Name).SequenceEqual(ours.Select(d => d.Name)) && on.Take(2).Select(d => d.Mark).SequenceEqual(theirs.Select(d => d.Mark));
                marks &= on.Skip(2).All(d => ours.All(o => !ReferenceEquals(o.Mark, d.Mark))) && Content(On(server, 7)) == Content(ours);
                all.AddRange(ours.Zip(on.Skip(2)).Select(p => Lies(p.First, parts, p.Second, blocks)));
            }
        Is("each decal lies on the copy of its blocks", Judge([.. all]), $"{Turns.Length * 2 * 3} as it was");
        Is("the other ship keeps its own below them, in their order", order ? "yes" : "NO", "yes");
        Is("they are decals of their own, the first ship keeps its", marks ? "yes" : "NO", "yes");

        Console.WriteLine("-- rows and symmetry");
        ((IList)Get("Worlds")!).Clear();
        World(server, [.. ours, .. head, .. theirs]);
        EntityBundle two = Bundle(hull.DeepClone(), Ship(2, 6, 7));
        foreach (var (builder, number) in new[] { (two.Builders[0], 7), (two.Builders[1], 8) })
            Blueprints.Tie(builder, WorldStore.Now(server)!, number, false);
        (Vector3I, Quaternion)[] row = [.. Enumerable.Range(0, 5).Select(i => (new Vector3I(i * 40, 0, 0), Turns[0])), (new Vector3I(0, 90, 0), Turns[9])];
        var (rowBundle, rowParents) = PlaceOnTarget(two, dock.Entity, row)!.Value;
        EntityObjectBuilder[] rowBlocks = [.. rowBundle.Builders];
        Entity[] came = W(Spawner(server).SpawnBundle(new() { Bundle = rowBundle, EntityParents = rowParents }));
        SavedDecal[] rowOn = On(server, 50)[2..];
        Is("a row of five and a turned one onto a ship", $"{rowOn.Length} decals, {rowOn.Select(d => d.Mark).Distinct().Count()} of their own, {Judge([.. rowOn.Select((d, i) => Lies(ours[i % 3], parts, d, rowBlocks))])}", "18 decals, 18 of their own, 18 as it was");
        // The game is given only what came with them as known: the dock's own blocks are cut out of the picture where they lie in its box.
        HashSet<(int, int, int)> cameAlong = [.. rowBlocks.Where(b => !ReferenceEquals(b.Definition, GridComposite)).Select(b => KindCell(b)).OfType<(int, int, int)>()];
        Is("  each knows which blocks beside it came along", $"{rowOn.Count(d => d.Beside == null)} do not, {rowOn.Sum(d => d.Beside?.Length ?? 0) > 0} {rowOn.SelectMany(d => d.Beside ?? []).All(c => cameAlong.Contains((c[0], c[1], c[2])))} {rowOn.All(d => !d.Beside!.Any(c => d.Blocks.Any(b => b.SequenceEqual(c))))}", "0 do not, True True True");
        int[] heads = [.. came.Select((s, i) => (Number: GridHelper.GetGridId(s.Data), Head: ReferenceEquals(rowBlocks[i].Definition, GridComposite))).Where(s => s.Head).Select(s => s.Number)];
        Is("  with what hangs on each of them", $"{heads.Length}: {Counts(server, heads)}", "6: 1 1 1 1 1 1");

        (rowBundle, _) = PlaceOnTarget(two, null, row[1..])!.Value;
        rowBlocks = [.. rowBundle.Builders[0].TryGetDirectChilds()];
        int ship = GridHelper.GetGridId(W(Spawner(server).SpawnBundle(new() { Bundle = rowBundle, EntityParents = [] }))[0].Data);
        rowOn = On(server, ship);
        Is("a row as a new ship: the first one and five more", $"{rowOn.Length} decals, {rowOn.Select(d => d.Mark).Distinct().Count()} of their own, {Judge([.. rowOn.Select((d, i) => Lies(ours[i % 3], parts, d, rowBlocks))])}", "18 decals, 18 of their own, 18 as it was");
        var (supported, _) = PlaceOnTarget(two, null, row[1..])!.Value;
        var (onto, ontoParents) = PlaceOnTarget(supported, dock.Entity, (new Vector3I(0, 0, 200), Turns[13]))!.Value;
        int before = On(server, 50).Length;
        W(Spawner(server).SpawnBundle(new() { Bundle = onto, EntityParents = ontoParents }));
        Is("  that is then added to a ship as a whole, as with supports", Judge([.. On(server, 50)[before..].Select((d, i) => Lies(ours[i % 3], parts, d, onto.Builders))]), "18 as it was");
        Is("what was copied keeps its decals for the next time", Counts(server, Place(two, server)), "3 1");

        var many = ShipDecals.Of([.. Enumerable.Range(0, 900).Select(i => ours[i % 3])], WorldStore.Now(server)!.Pictures);
        EntityBundle heavy = Bundle(hull.DeepClone());
        ((System.Runtime.CompilerServices.ConditionalWeakTable<EntityObjectBuilder, ShipDecals>)typeof(Blueprints).GetField("Tied", Any)!.GetValue(null)!).AddOrUpdate(heavy.Builders[0], many);
        Said();
        before = On(server, 50).Length;
        Put(server, heavy, dock, true, row[..4]);
        Is("too many at once: whole copies only, and the player is told", $"{On(server, 50).Length - before}, {Said()}", "1800, 1800 decals were left out: at most 2000 can be placed at once.");
        ship = Put(server, heavy, null, true, row[1..4])[0];
        Is("  the same for a new ship", $"{On(server, ship).Length}, {Said()}", "1800, 1800 decals were left out: at most 2000 can be placed at once.");

        Console.WriteLine("-- what must not get any");
        before = On(server, 50).Length;
        Put(server, Bundle(hull.DeepClone()), dock, true, row);
        Is("a ship without decals", On(server, 50).Length - before + "", "0");
        EntityBundle odd = two.CloneBundle();
        var (bent, bentParents) = PlaceOnTarget(odd, dock.Entity, (new Vector3I(0, 0, 0), Turns[0]))!.Value;
        W(Spawner(client).SpawnBundle(new() { Bundle = bent, EntityParents = bentParents }));
        Is("a preview on the client's side", On(server, 50).Length - before + "", "0");
        EntityBundle taken = two.CloneBundle();
        taken.Remove(taken.Builders[1]);
        W(Spawner(server).SpawnBundle(new() { Bundle = taken, EntityParents = new() { [Living(-6).Entity] = dock.Entity } }));
        Is("a rotor head that was taken out and not put in again", On(server, 50).Length - before + "", "0");
        Entity elsewhere = Living(-6).Entity;       // not a ship: a projection
        elsewhere.Components = []; Set(elsewhere, "CompositionData", new CompositionData(0));
        var (shown, shownParents) = PlaceOnTarget(two, elsewhere, row[0])!.Value;
        W(Spawner(server).SpawnBundle(new() { Bundle = shown, EntityParents = shownParents }));
        Is("a projection", $"{On(server, 50).Length - before}, {Counts(server, -6)}", "0, 0");
        Is("in the log", Wrong(), "nothing");

        var watch = System.Diagnostics.Stopwatch.StartNew();
        EntityBundle large = Bundle(Ship([.. BlocksOf(9, 5000)], 0));
        double bare = 0, tied = 0;
        foreach (bool with in new[] { false, true, false, true })
        {
            if (with)
                ((System.Runtime.CompilerServices.ConditionalWeakTable<EntityObjectBuilder, ShipDecals>)typeof(Blueprints).GetField("Tied", Any)!.GetValue(null)!).AddOrUpdate(large.Builders[0],
                    ShipDecals.Of([.. Enumerable.Range(0, 1000).Select(i => BlueprintTests.Decal(i * 4))], WorldStore.Now(server)!.Pictures));
            watch.Restart();
            Put(server, large, dock, true, (new Vector3I(0, 0, 500), Turns[5]));
            if (with) tied = watch.Elapsed.TotalMilliseconds; else bare = watch.Elapsed.TotalMilliseconds;
            Blueprints.Tie(large.Builders[0], WorldStore.Now(server)!, -99, false);
        }
        Is($"15 000 blocks with 1000 decals are added: {tied:0} ms, without decals {bare:0} ms", tied - bare < 400 ? "quick" : "SLOW", "quick");
    }

    static void PartsOfShips()
    {
        Console.WriteLine("-- a part of a ship is copied");
        Session server = Sessions.Server!;
        ((IList)Get("Worlds")!).Clear();
        SavedDecal[] ours = [OnBlocks(7, 0, 0, 3, 6), OnBlocks(7, 1, 7), OnBlocks(7, 2, 21, 22, 23), OnBlocks(7, 1, 0) with { Blocks = [[]], Name = "unknown block" }];
        World(server, [.. ours, BlueprintTests.Decal(4, grid: 8)]);
        CubeGridComponent hull = Living(7);
        CubeBlockComponent target = AddLiving(hull, Long[3]);
        EntityObjectBuilder[] whole = [.. Ship(Long, 0).TryGetDirectChilds()];
        // The same call as at the end of PartialCopyGrid: the blocks stay where they are in the ship.
        EntityBundle Part(params int[] blocks)
        {
            EntityObjectBuilder part = Make(GridComposite, null, new HierarchyComponentObjectBuilder(), new WorldTransformComponentObjectBuilder());
            foreach (int block in blocks)
                part.OB<HierarchyComponent, HierarchyComponentObjectBuilder>().AddChild(whole[block].DeepClone());
            EntityBundle bundle = Bundle(part);
            GridSerializationExtensions.AddGridPastingData(bundle, target, new Vector3I(1, 2, 3));
            return bundle;
        }
        EntityBundle copy = HandOver(Part(3, 6, 7, 20));
        int ship = Place(copy, server)[0];
        SavedDecal[] on = On(server, ship);
        Is("only what is on these blocks, without the parts on others", string.Join(" | ", on.Select(d => $"{d.Name}: {d.Blocks.Length - d.Gone.Length} of {d.Blocks.Length}")), "on 0 3 6: 2 of 3 | on 7: 1 of 1");
        Is("  on their blocks", Judge([.. on.Select(d => Lies(ours.First(o => o.Name == d.Name) with { Gone = d.Gone }, whole, d, whole))]), "2 as it was");
        Is("  the ship itself has all of its own", Counts(server, 7), "4");
        CubeGridComponent dock = Living(51);
        var (made, parents) = PlaceOnTarget(copy, dock.Entity, (new Vector3I(-40, 5, 6), Turns[17]), (new Vector3I(40, 5, 6), Turns[2]))!.Value;
        W(Spawner(server).SpawnBundle(new() { Bundle = made, EntityParents = parents }));
        on = On(server, 51);
        Is("  added to a ship twice", $"{on.Length}, {string.Join(" ", on.Select(d => d.Blocks.Count(b => b.Length == 0)))} blocks forgotten", "4, 1 0 1 0 blocks forgotten");
        Is("a part without decals", Counts(server, Place(Part(10, 11), server)), "0");
        Is("a part that only has a part of one", string.Join(" ", On(server, Place(Part(22), server)[0]).Select(d => $"{d.Name}: {d.Blocks.Length - d.Gone.Length}")), "on 21 22 23: 1");
        EntityBundle none = Bundle(Make(GridComposite, null, new HierarchyComponentObjectBuilder(), new WorldTransformComponentObjectBuilder()));
        GridSerializationExtensions.AddGridPastingData(none, null);
        Is("not from a ship at all", Counts(server, Place(none, server)), "0");
        Save("Part", copy);
        _inFile = () => Bundle(Ship([Long[3], Long[6], Long[7], Long[20]], 0));
        Is("saved as a blueprint and placed from there", $"{Counts(server, Place(Open("Part"), server))}, {Said()}", "2, nothing");
        Is("in the log", Wrong(), "nothing");
    }

    static void TakenBack()
    {
        Console.WriteLine("-- the game's own undo and redo, on both sides");
        ((IList)Get("Worlds")!).Clear();
        BlockAt.Clear(); Drew.Clear();
        (int Kind, Vector3I Cell, Quaternion Turn)[] made = [.. Enumerable.Range(0, 12).Select(x => (0, new Vector3I(x, 0, 0), Turns[0]))];
        CubeGridComponent dock = Living(50, "Dock", 0, made), drawn = Living(50, "Dock", 0, made);        // the server's, and the client's
        CubeBlockComponent[] onServer = [.. made.Select(b => AddLiving(dock, b))], onClient = [.. made.Select(b => AddLiving(drawn, b))];
        var play = new Playing(null, dock);
        There[play.Client] = [drawn];
        typeof(TestDecal).GetMethod("Use", Any)!.Invoke(null, [play.Client]);       // as the first decal does
        Session server = play.Server;
        SavedDecal first = BlueprintTests.Decal(0, grid: 50), both = BlueprintTests.Decal(3, 1, grid: 50), added = BlueprintTests.Decal(5, 2), last = BlueprintTests.Decal(9, 3, grid: 50);
        // Of the ship itself: on 0 1, on 3 4, and on 9 10. What is added is 4 to 7, with a decal on 5 6. The one on 3 4 is on both.
        foreach (SavedDecal decal in new[] { first, both, last })
            WorldStore.Wait(decal, BlueprintTests.Assets.First(a => a.Id == decal.Asset));
        play.Until(() => TestDecal.Count == 3 && Drew.Count == 3);
        WorldStore.Arrive(server, 50, ShipDecals.Of([added], BlueprintTests.Assets.ToDictionary(a => a.Id, a => a.Png)), true);
        play.Until(() => Drew.Count == 4);
        SavedDecal mine = On(server, 50)[^1];
        Is("as it is", Say(server, 50), "0 3 9 5");
        Entity[] moving = [.. onServer[4..8].Select(b => b.Entity)];
        var step = new AddBlocksActionStandIn(dock.Entity, [.. moving]);
        var context = new UndoContext { Session = server };
        string Do(string what) { var done = (UndoRedoResult)typeof(AddRemoveBlocksBase).GetMethod(what, Any)!.Invoke(step.Step, [context])!; return done.State + ""; }
        List<Entity> shown = [.. onClient[4..8].Select(b => b.Entity)];
        void ClientLoses() { Leave(drawn, [.. shown]); shown.Clear(); }
        void ClientGets() => shown.AddRange(made[4..8].Select(b => AddLiving(drawn, b).Entity));
        void Settle() { play.Wait(); play.Wait(); }
        string Seen() => string.Join(" ", TestDecal.ToSave().Select(d => $"{d.Decal.Blocks[0][0]}{(d.Decal.Gone.Length > 0 ? "-" + string.Join("", d.Decal.Gone) : "")}"));

        _remove = _ => false;
        Is("the game cannot undo it: nothing changes", $"{Do("RemoveBlocks")}, {Say(server, 50)}", "CriticalFailure, 0 3 9 5");
        _remove = _ => { foreach (Entity block in moving) Become(block, null); return true; };
        _spawn = _ => { moving = [.. made[4..8].Select(b => AddLiving(dock, b).Entity)]; return true; };
        Is("undo", $"{Do("RemoveBlocks")}, {Say(server, 50)}", "Success, 0 3-1 9");
        ClientLoses(); Settle();
        Is("  on the client too", $"{Seen()} | {Say(server, 50)}, {TestDecal.Count} in all", "0 3-1 9 | 0 3-1 9, 3 in all");
        SavedWorld file = play.Save("Undone");
        Is("  and in the save", string.Join(" ", file.Decals.Select(d => d.Blocks[0][0])), "0 3 9");
        Drew.Clear();
        Is("redo", $"{Redo()}, {Say(server, 50)}", "Success, 0 3 9 5");
        Settle();
        Is("  the client does not have the blocks yet: nothing is drawn there, but it is not lost", $"{Seen()} | {Say(server, 50)}, drawn {Drew.Count}", "0 3-1 9 | 0 3 9 5, drawn 0");
        Is("  it waits long enough for a slow one", string.Join(" ", ((IEnumerable)Of(play.World, "Waiting")!).Cast<object>().Select(w => Of(w, "Patience") + " s")), "60 s");
        ClientGets(); Settle();
        Is("  and then", $"{Order(Seen())} | {Order(Say(server, 50))}, drawn {string.Join(", ", Drew.Order())}", "0 3 5 9 | 0 3 5 9, drawn 3 mended, 5");
        Is("  they are the very same decals", $"{ReferenceEquals(On(server, 50).First(d => d.Blocks[0][0] == 5).Mark, mine.Mark)} {ReferenceEquals(On(server, 50).First(d => d.Blocks[0][0] == 3).Mark, both.Mark)}", "True True");

        for (int i = 0; i < 3; i++) { Undo(); ClientLoses(); Redo(); ClientGets(); }
        Settle(); play.Until(() => ((ICollection)Of(play.World, "Mending")!).Count == 0);       // what the client already had again counts as old for some seconds
        Is("three times each, before the client has done anything about it", $"{Order(Seen())} | {Order(Say(server, 50))}", "0 3 5 9 | 0 3 5 9");
        Undo(); Redo(); play.Wait();
        Is("both before the client has even lost the old blocks: it waits for the new ones", $"{Order(Seen())} | {Order(Say(server, 50))}", "0 3 9 | 0 3 5 9");
        ClientLoses(); ClientGets(); Settle();
        Is("  and then", $"{Order(Seen())} | {Order(Say(server, 50))}", "0 3 5 9 | 0 3 5 9");
        Undo(); ClientLoses(); Settle(); Redo(); Undo(); Settle();
        Is("redo and undo again at once", $"{Seen()} | {Say(server, 50)}, {TestDecal.Count} in all", "0 3-1 9 | 0 3-1 9, 3 in all");
        Redo(); ClientGets(); Settle();

        Console.WriteLine("-- the player does something with them in between");
        TestDecal.Take(both.Mark); WorldStore.Changed(); play.Wait();
        Undo(); ClientLoses(); Settle(); Redo(); ClientGets(); Settle();
        Is("a decal that the player removed does not come back", $"{Order(Seen())} | {Order(Say(server, 50))}", "0 5 9 | 0 5 9");
        Is("in the log", Wrong(), "nothing");

        Console.WriteLine("-- the player removes blocks with the tool, then undoes that");
        Entity[] tool = [.. onServer[9..11].Select(b => b.Entity)];
        var removal = new RemoveBlocksAction(dock.Entity, [.. tool]);
        foreach (Entity block in tool) Become(block, null);
        Leave(drawn, [.. onClient[9..11].Select(b => b.Entity)]); Settle();
        Is("they are gone", $"{Seen()} | {Say(server, 50)}", "0 5 | 0 5");
        _spawn = _ => true;
        foreach (var block in made[9..11]) { AddLiving(dock, block); AddLiving(drawn, block); }
        typeof(AddRemoveBlocksBase).GetMethod("SpawnBlocks", Any)!.Invoke(removal, [context]); Settle();
        Is("  and back", $"{Order(Seen())} | {Order(Say(server, 50))}", "0 5 9 | 0 5 9");

        Console.WriteLine("-- one block after the other, before the client notices, under decals that lie on each other");
        CubeBlockComponent Server(int x) => BlockAt[(dock.Entity, new Vector3I(x, 0, 0))].Components.OfType<CubeBlockComponent>().Single();
        RemoveBlocksAction Remove(params int[] at)
        {
            List<Entity> go = [.. at.Select(x => Server(x).Entity)];
            var done = new RemoveBlocksAction(dock.Entity, go);
            foreach (Entity block in go) Become(block, null);
            return done;
        }
        void Lose(params int[] at) => Leave(drawn, [.. at.Select(x => BlockAt[(drawn.Entity, new Vector3I(x, 0, 0))])]);
        void Back(RemoveBlocksAction done, params int[] at)
        {
            foreach (int x in at) { AddLiving(dock, made[x]); AddLiving(drawn, made[x]); }
            typeof(AddRemoveBlocksBase).GetMethod("SpawnBlocks", Any)!.Invoke(done, [context]);
        }
        RemoveBlocksAction five = Remove(5); play.Wait();
        Is("the first: a part is gone for the next step, although it is still drawn", $"{Say(server, 50)} | {Seen()}", "0 5-0 9 | 0 5 9");
        RemoveBlocksAction six = Remove(6); play.Wait();
        Is("  the second: gone", $"{Say(server, 50)} | {Seen()}", "0 9 | 0 9");
        Lose(5, 6); Settle(); Back(six, 6); Settle();
        Is("  the second is undone", $"{Order(Say(server, 50))} | {Order(Seen())}", "0 5-0 9 | 0 5-0 9");
        Back(five, 5); Settle();
        Is("  the first too: whole again", $"{Order(Say(server, 50))} | {Order(Seen())}", "0 5 9 | 0 5 9");
        SavedDecal over = BlueprintTests.Decal(10, 1, grid: 50), beside = BlueprintTests.Decal(7, 1, grid: 50);
        foreach (SavedDecal decal in new[] { beside, over })
            WorldStore.Wait(decal, BlueprintTests.Assets.First(a => a.Id == decal.Asset));
        play.Until(() => TestDecal.Placed(over.Mark) != null && TestDecal.Placed(beside.Mark) != null);
        Is("a newer one lies on the one on 9 10", string.Join(" ", Seen().Split(" ")[^4..]), "9 5 7 10");
        RemoveBlocksAction lower = Remove(9, 10); Lose(9, 10); Settle();
        Is("  its blocks go", $"{Order(Seen())}", "0 10-0 5 7");
        Drew.Clear(); Back(lower, 9, 10); Settle();
        Is("  and come back: it lies below that one again", $"{string.Join(" ", Seen().Split(' ')[^2..])} | {string.Join(" ", Say(server, 50).Split(' ')[^2..])}, {TestDecal.Count} in all", "9 10 | 9 10, 5 in all");
        Is("  nothing else was touched", string.Join(", ", Drew.Where(d => !d.StartsWith("9") && !d.StartsWith("10"))), "");
        TestDecal.Take(over.Mark); TestDecal.Take(beside.Mark); WorldStore.Changed(); Settle();
        Is("in the log", Wrong(), "nothing");

        Console.WriteLine("-- a whole ship");
        CubeGridComponent hangs = Living(51, "Hangs", 5, made), hangsDrawn = Living(51, "Hangs", 5, made);
        foreach (var block in made) { AddLiving(hangs, block); AddLiving(hangsDrawn, block); }
        There[server].Add(hangs); There[play.Client].Add(hangsDrawn);
        WorldStore.Arrive(server, 51, ShipDecals.Of([BlueprintTests.Decal(2)], BlueprintTests.Assets.ToDictionary(a => a.Id, a => a.Png))); Settle();
        Written[dock.Entity] = Ship(made, 0); Written[hangs.Entity] = Ship(made, 5); _undoGrids = [hangs];
        object[] identities = [.. On(server, 50).Concat(On(server, 51)).Select(d => d.Mark)];
        SavedDecal kept = On(server, 50)[0];
        // The player's own history has a decal that was removed before.
        TestDecal.RemoveOn(hangsDrawn.Entity); play.Wait(); TestDecal.Undo(play.Client); play.Wait(); TestDecal.Redo(play.Client); play.Wait();
        TestDecal.Undo(play.Client); Settle();
        Is("as it is", Say(server, 50, 51), "0 5 9; 2");
        // One was removed by the player before the ship goes.
        object keptStep = Activator.CreateInstance(typeof(TestDecal).GetNestedType("Kept", Any)!, Any, null, [TestDecal.Placed(kept.Mark)!], null)!;
        bool Step(string what) => (bool)keptStep.GetType().GetMethod(what)!.Invoke(keptStep, null)!;
        Step("TakeAway"); WorldStore.Changed(); play.Wait();
        var gone = new RemoveGridAction(dock.Entity);
        There[server].Clear(); There[play.Client].Clear();
        play.Wait(); Leave(drawn); Leave(hangsDrawn); play.Wait();
        file = play.Save("Gone");
        Is("removed: nothing in the save", file.Decals.Count + "", "0");
        Become(dock.Entity, null); Become(hangs.Entity, null);
        int[] numbers = [];
        _spawn = instance =>
        {
            EntityBundle bundle = ((EntityBundle)AccessTools.Field(instance.GetType(), "_builder").GetValue(instance)!).CloneBundleCollectClonedInstances().Bundle;
            Entity[] ships = W(Spawner(server).SpawnBundle(new() { Bundle = bundle }, false));
            numbers = [.. ships.Select(s => GridHelper.GetGridId(s.Data))];
            return true;
        };
        typeof(AddRemoveGridBase).GetMethod("SpawnGrid", Any)!.Invoke(gone, [context]);
        Is("undone: back under new numbers", $"{Say(server, numbers)}, and {Counts(server, 50, 51)} under the old ones", "5 9; 2, and 0 0 under the old ones");
        Is("  the very same decals", On(server, numbers[0]).Concat(On(server, numbers[1])).Select(d => d.Mark).Append(kept.Mark).ToHashSet().SetEquals(identities) ? "yes" : "NO", "yes");
        CubeGridComponent[] back = [Living(numbers[0], "Dock", 0, made), Living(numbers[1], "Hangs", 5, made)];
        foreach (var block in made) { AddLiving(back[0], block); AddLiving(back[1], block); }
        There[server].AddRange(back); There[play.Client].AddRange(back);
        Settle();
        file = play.Save("Back");
        Is("  drawn, and in the save", $"{TestDecal.CountOn(back[0].Entity)} {TestDecal.CountOn(back[1].Entity)}, {string.Join(" ", file.Decals.Select(d => d.Grid == numbers[0] ? "a" : d.Grid == numbers[1] ? "b" : "OTHER").Order())}", "2 1, a a b");
        Is("  the player takes back the removal from before: it goes onto the new one", $"{Step("PutBack")} {Step("PutBack")}", "True False"); Settle();
        Is("    once", $"{Counts(server, numbers)}, {TestDecal.CountOn(back[0].Entity)}", "3 1, 3");
        TestDecal.Redo(play.Client); play.Wait();
        Is("  the player's own redo still finds its decal", Counts(server, numbers), "3 0");
        TestDecal.Undo(play.Client); Settle();
        Is("  and undo puts it on the ship with the new number", $"{Counts(server, numbers)}, {TestDecal.CountOn(back[1].Entity)}", "3 1, 1");
        Is("nothing is left behind", $"{((ICollection)Of(play.World, "Waiting")!).Count} {((ICollection)Of(play.World, "Mending")!).Count} {((ICollection)Of(play.World, "Arriving")!).Count}, {TestDecal.Count} in all", "0 0 0, 4 in all");
        Written[back[1].Entity] = Ship(made, 5); _undoGrids = [back[1]];
        var last2 = new RemoveBlocksAction(back[0].Entity, [BlockAt[(back[0].Entity, new Vector3I(11, 0, 0))]]);
        string Noted() => ((System.Runtime.CompilerServices.ConditionalWeakTable<EntityObjectBuilder, ShipDecals>)typeof(Blueprints).GetField("Tied", Any)!.GetValue(null)!).TryGetValue(Written[back[1].Entity], out ShipDecals? tied) ? tied.Decals.Count + "" : "none";
        string with = Noted();
        TestDecal.RemoveAll(); WorldStore.Changed(); play.Wait();
        var last3 = new RemoveBlocksAction(back[0].Entity, [BlockAt[(back[0].Entity, new Vector3I(11, 0, 0))]]);
        Is("what hangs on the blocks forgets its decals when there are none any more", $"{with}, then {Noted()}", "1, then 0");
        TestDecal.SessionUnloading(play.Client);
        play.Leave();
        Is("in the log", Wrong(), "nothing");
        Forgotten();
        SharedCuts();

        string Undo() => Do("RemoveBlocks");
        string Redo()
        {
            string done = Do("SpawnBlocks");
            // As the game does at the end: its list means the new blocks from now on.
            Set(step.Step, "_blocks", moving.Select(m => Token(m)).ToList());
            return done;
        }
        static string Order(string all) => string.Join(" ", all.Split(' ').Order());
    }

    /// <summary>All that the plugin's own static fields lead to, after a world was left. Which session is open the pump looks up every second.</summary>
    static void Forgotten()
    {
        Type[] own = [.. typeof(TestDecal).Assembly.GetTypes().Where(t => t.Namespace?.StartsWith("SE2DecalStudio") == true)];
        (List<string> Found, bool All) Look() => Holds.Find(own, o => o is Entity or Session or Component, t => t.Assembly != typeof(TestDecal).Assembly && t.Namespace?.StartsWith("System") != true, 20);
        var (found, all) = Look();
        Is("nothing of the plugin holds on to the world that was left", $"{(found.Count == 0 ? "nothing" : string.Join(", ", found))}{(all ? "" : ", not all looked at")}", "nothing");
        System.Reflection.FieldInfo rays = typeof(VisibleSurface).GetField("Result", Any)!;
        ((List<VisibleSurface.Hit>)rays.GetValue(null)!).Add(new VisibleSurface.Hit(default, default, 0, Empty<Entity>(), null!, null, true));
        string before = string.Join(", ", Look().Found);
        VisibleSurface.Forget();
        Is("  it would be found, and is let go of", $"{before}, then {Look().Found.Count}", "VisibleSurface.Result._items[].Grid, then 0");
        PreviewForgets(() => Look().Found.Count);
    }

    /// <summary>The preview counts on which ship it was. It kept the last one of a world that was left.</summary>
    static void PreviewForgets(Func<int> look)
    {
        object stats = typeof(DecalPreview).GetField("_stats", Any)!.GetValue(null)!;
        stats.GetType().GetField("_planesOf", Any)!.SetValue(stats, Empty<Entity>());
        int before = look();
        typeof(DecalPreview).GetField("_client", Any)!.SetValue(null, Empty<Session>());
        DecalPreview.End("test");
        Is("  nor the preview, once it has ended", $"{before}, then {look()}", "1, then 0");
    }

    /// <summary>Phase 9: the same ship pasted several times needs the same cut pictures.</summary>
    static void SharedCuts()
    {
        var pixels = new byte[256 * 256 * 4];
        Array.Fill(pixels, (byte)200);
        DecalAsset asset = DecalAsset.Of(new Raster(256, 256, pixels));
        (string, PictureArea) Cut(int ship, string gone)
        {
            var map = new CoverageMap<string>((x, _) => (string.Intern($"{(x < 0 ? "a" : "b")} of {ship}"), 0), []);
            map.Remove(string.Intern($"{gone} of {ship}"));
            return WrapMasks.Write(asset, map.Cuts(0, true), true, null, PicturePieces.Plan(256, 256, [(PicturePieces.All, null)], PicturePieces.Usual)[0], TextureUse.Worn);
        }
        (int asked, int made) = (WrapMasks.Asked, WrapMasks.Different);
        long bytes = DecalTexture.Written(TextureUse.Worn);
        var same = new (string, PictureArea)[20];
        Parallel.For(0, 20, i => same[i] = Cut(i, "a"));
        long one = DecalTexture.Written(TextureUse.Worn) - bytes;
        (string, PictureArea) other = Cut(99, "b");
        Is("the same cut on twenty ships at once is one file", $"{same.Distinct().Count()} picture(s), {WrapMasks.Asked - asked} asked for, {WrapMasks.Different - made} made with the other cut, {(one > 0 && DecalTexture.Written(TextureUse.Worn) - bytes == one * 2 ? "each written once" : "WRITTEN AGAIN")}, {(other.Item1 != same[0].Item1 ? "that one is another" : "MIXED UP")}",
            "1 picture(s), 21 asked for, 2 made with the other cut, each written once, that one is another");

        // A block was damaged and repaired: nothing is cut, so the picture is the one that is there already, compressed. Its border is wider than that of one that is not.
        var large = new byte[2560 * 2560 * 4];
        Array.Fill(large, (byte)90);
        DecalAsset whole = DecalAsset.Of(new Raster(2560, 2560, large));
        DecalTexture.Write(PicturePieces.Source(whole, 1));
        var (id, area) = WrapMasks.Write(whole, new CoverageMap<string>((_, _) => ("a", 0), []).Cuts(0, false), true, null, PicturePieces.Plan(2560, 2560, [(PicturePieces.All, null)], PicturePieces.Budget(2560 * 2560))[0], TextureUse.Worn);
        PictureArea around = Dds.Around(2560, 2560, true), exact = Dds.Around(2560, 2560, false);
        Is("a repaired large picture keeps its place and size", $"{(id == whole.Id ? "same file" : "another file")}, {(area.Equals(around) || Math.Abs(area.Size.Y - around.Size.Y) + Math.Abs(area.Middle.Y - around.Middle.Y) < 1e-5 ? "its border" : "ANOTHER BORDER")}, would differ by {(int)MathF.Round(Math.Abs(around.Size.Y - exact.Size.Y) * 1000)} of 1000", "same file, its border, would differ by 44 of 1000");
    }

    /// <summary>What the game remembers after blocks were added.</summary>
    sealed class AddBlocksActionStandIn
    {
        public readonly AddBlocksAction Step = Empty<AddBlocksAction>();
        public AddBlocksActionStandIn(Entity grid, Entity[] blocks) => Note(Step, [grid], blocks);
    }
}
