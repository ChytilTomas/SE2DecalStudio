using System.Collections;
using HarmonyLib;
using Keen.Game2.Simulation.GameSystems.BlockPlacement;
using Keen.Game2.Simulation.GameSystems.BlockPlacement.Projections;
using Keen.Game2.Simulation.GameSystems.GridId;
using Keen.Game2.Simulation.GameSystems.UndoRedo;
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
/// Phase 7.3: a blueprint is placed in survival and built block by block. The holograms, their bundles and what is added to and taken from them are the game's own classes. Replaced are what
/// makes living things of them, how a block is found by its cell, and what the game asks before it lets a block be built.
/// </summary>
static partial class BlueprintCode
{
    /// <summary>The holograms that there are, each with the ship it is attached to.</summary>
    static readonly List<(ProjectionSourceComponent Hologram, CubeGridComponent? Ship)> Holograms = [];

    static bool HologramsOf(ref IEnumerable<Entity> __result) { __result = [.. Holograms.Select(h => h.Hologram.Entity)]; return false; }
    static bool ShipUnder(ProjectionSourceComponent hologram, ref int? __result) { __result = Holograms.Find(h => h.Hologram == hologram).Ship is { } ship ? Numbers[ship.Entity.Data.Entity] : null; return false; }

    static ProjectionSourceComponent Hologram(int number, EntityBundle bundle, CubeGridComponent? ship)
    {
        Entity entity = Living(number).Entity;
        var (source, box) = (Empty<ProjectionSourceComponent>(), Empty<GridProjectionAABBComponent>());
        var composition = new CompositionData(2);
        composition.Add(DefaultTag.Get(typeof(ProjectionSourceComponent)).ID, 0); composition.Add(DefaultTag.Get(typeof(GridProjectionAABBComponent)).ID, 1);
        Set(entity, "CompositionData", composition); entity.Components = [source, box];
        Set(source, "Entity", entity); Set(box, "Entity", entity); Set(source, "_projectionData", bundle);
        Holograms.Add((source, ship));
        return source;
    }

    // The game tells the parts of an entity about each of these; here only the one that has the blocks.
    // Not through AddChild: in the game's compiled code that has become part of whoever calls it, so what is hooked there never runs. That was not noticed here before.
    static void AddTo(ProjectionSourceComponent hologram, ProjectionSourceComponent.ChildRef at, Guid id, EntityObjectBuilder block)
    {
        System.Reflection.MethodInfo added = AccessTools.Method(typeof(ProjectionSourceComponent), "OnChildAdded");
        added.Invoke(hologram, [at, id, Activator.CreateInstance(added.GetParameters()[2].ParameterType, Any | System.Reflection.BindingFlags.CreateInstance, null, [block], null)]);
    }
    static bool AddChild(ProjectionSourceComponent __instance, object[] __args) { AccessTools.Method(typeof(ProjectionSourceComponent), "OnChildAdded").Invoke(__instance, __args); return false; }
    static bool RemoveChild(ProjectionSourceComponent __instance, object[] __args) { AccessTools.Method(typeof(ProjectionSourceComponent), "OnChildRemoved").Invoke(__instance, __args); return false; }

    static EntityObjectBuilder[] BlocksOf(ProjectionSourceComponent hologram) => [.. hologram.ProjectionData!.RootBuilders[0].TryGetDirectChilds()];
    static CubeBlockDefinition KindOf(EntityObjectBuilder block) => block.Definition.TryGetDefinition<CubeBlockComponent, CubeBlockDefinition>()!;
    static RelativeTransform PlaceOfBlock(EntityObjectBuilder block) => block.OB<ChildTransformComponent, ChildTransformComponentObjectBuilder>().Transform;

    static bool TryGetBlockAt(GridProjectionAABBComponent __instance, Vector3I position, ref ProjectionSourceComponent.ChildRef? __result)
    {
        EntityObjectBuilder[] blocks = BlocksOf(__instance.Entity.Components.OfType<ProjectionSourceComponent>().Single());
        int at = Array.FindIndex(blocks, b => KindOf(b).GetTransformedOccupiedCellGroups(PlaceOfBlock(b))[0] is var c && position.X >= c.Min.X && position.X <= c.Max.X && position.Y >= c.Min.Y && position.Y <= c.Max.Y && position.Z >= c.Min.Z && position.Z <= c.Max.Z);
        __result = at < 0 ? null : new ProjectionSourceComponent.ChildRef([0, at]);
        return false;
    }

    /// <summary>The lines of the game's own that change the bundle.</summary>
    static bool PrepareGridProjection(EntityBundle projectionData, ref EntityObjectBuilder __result)
    {
        if (projectionData.RootBuilders[0].Definition != GridComposite)
        {
            EntityObjectBuilder grid = Make(GridComposite, null, new HierarchyComponentObjectBuilder(), new WorldTransformComponentObjectBuilder());
            foreach (EntityObjectBuilder block in projectionData.RootBuilders)
                grid.AddDirectChild(block);
            projectionData.Roots = 0;
            projectionData.Add(grid, null, isRoot: true);
        }
        __result = null!;
        return false;
    }

    static CubeBlockComponent? _built;
    static bool TryMaterializeBlock(ref (BuildResultEnum, Entity?) __result) { __result = _built == null ? (BuildResultEnum.FailedGameplayRules, null) : (BuildResultEnum.Success, _built.Entity); return false; }

    static bool KindsAt(CubeGridComponent grid, IEnumerable<Cell> cells, ref Dictionary<Cell, string> __result)
    {
        __result = [];
        foreach (Cell c in cells)
            if (BlockAt.TryGetValue((grid.Entity, new Vector3I(c.X, c.Y, c.Z)), out Entity? there) && there.Components.OfType<CubeBlockComponent>().Single() is var block)
                __result[c] = Blueprints.KindOf(block.Definition.Guid, block.BlockOrientation);
        return false;
    }

    /// <param name="later">Building, or what comes after: copies, undo, removing, saving. Two parts, so that they can run at the same time.</param>
    public static void Survival(string root, bool later)
    {
        Prepare(root);
        PreparePlacing();
        var first = new Harmony("survival");
        void Replace(Type type, string name, string? by = null, Type[]? args = null) => first.Patch(AccessTools.DeclaredMethod(type, name, args), new HarmonyMethod(typeof(BlueprintCode), by ?? name) { priority = Priority.First });
        Replace(typeof(WorldStore), "HologramsOf"); Replace(typeof(WorldStore), "ShipUnder"); Replace(typeof(WorldStore), "Kinds", nameof(KindsAt));
        Replace(typeof(ProjectionSourceComponent), "AddChild"); Replace(typeof(ProjectionSourceComponent), "RemoveChild");
        Replace(typeof(GridProjectionAABBComponent), "TryGetBlockAt", null, [typeof(int), typeof(Vector3I)]);
        Replace(typeof(GridProjectionsSessionComponent), "PrepareGridProjection"); Replace(typeof(GridProjectionsSessionComponent), "TryMaterializeBlock");
        Hooks.HologramFeature = _holograms;

        (int Kind, Vector3I Cell, Quaternion Turn)[] made = [.. Enumerable.Range(0, 12).Select(x => (x % 5, new Vector3I(x, 0, 0), Turns[x % 24]))];
        Dictionary<string, byte[]> pictures = BlueprintTests.Assets.ToDictionary(a => a.Id, a => a.Png);
        var play = new Playing(null);
        typeof(TestDecal).GetMethod("Use", Any)!.Invoke(null, [play.Client]);
        play.Until(() => Of(play.World, "Decided") is true);
        GridProjectionsSessionComponent game = Empty<GridProjectionsSessionComponent>();
        Set(game, "Session", play.Server);
        int next = 300;
        void Settle() { play.Wait(); play.Wait(); }
        string Shows(int ship) => $"{Say(play.Server, ship)} | {string.Join(" ", TestDecal.ToSave().Where(d => d.Decal.Grid == ship).Select(d => $"{d.Decal.Blocks[0][0]}{(d.Decal.Gone.Length > 0 ? "-" + string.Join("", d.Decal.Gone) : "")}"))}";

        // A blueprint of the ship with these decals. What the tool hands to the server is a copy.
        EntityBundle Drawn(params SavedDecal[] decals)
        {
            EntityBundle bundle = Bundle(Ship(made, 0));
            ((System.Runtime.CompilerServices.ConditionalWeakTable<EntityObjectBuilder, ShipDecals>)typeof(Blueprints).GetField("Tied", Any)!.GetValue(null)!).AddOrUpdate(bundle.Builders[0], ShipDecals.Of(decals, pictures));
            return HandOver(bundle);
        }
        ProjectionSourceComponent Place(EntityBundle blueprint)
        {
            EntityBundle bundle = HandOver(blueprint).DeepClone();
            game.PrepareGridProjection(bundle, default);
            return Hologram(next++, bundle, null);
        }
        ProjectionSourceComponent.ChildRef? At(ProjectionSourceComponent hologram, int x) => hologram.Entity.Components.OfType<GridProjectionAABBComponent>().Single().TryGetBlockAt(0, new Vector3I(x, 0, 0));
        void TakeOut(ProjectionSourceComponent hologram, params int[] at) { foreach (int x in at) hologram.RemoveChild(At(hologram, x)!.Value); }
        CubeGridComponent NewShip(int number)
        {
            CubeGridComponent onServer = Living(number, "Built", 0, made), onClient = Living(number, "Built", 0, made);
            There[play.Server].Add(onServer); There[play.Client].Add(onClient);
            return onServer;
        }
        // As the tool: the block becomes a real one, then it is taken out of the hologram.
        void Build(ProjectionSourceComponent hologram, CubeGridComponent ship, params int[] at)
        {
            CubeGridComponent drawn = There[play.Client].Find(g => Numbers[g.Entity.Data.Entity] == Numbers[ship.Entity.Data.Entity])!;
            foreach (int x in at)
            {
                ProjectionSourceComponent.ChildRef block = At(hologram, x)!.Value;
                _built = AddLiving(ship, made[x]); AddLiving(drawn, made[x]);
                game.TryMaterializeBlock(hologram, block, default, false);
                hologram.RemoveChild(block);
            }
            _built = null;
            int i = Holograms.FindIndex(h => h.Hologram == hologram);
            Holograms[i] = (hologram, ship);
        }
        void Gone(ProjectionSourceComponent hologram) => Holograms.RemoveAll(h => h.Hologram == hologram);

        EntityBundle blueprint = Drawn(BlueprintTests.Decal(1), BlueprintTests.Decal(6, 1));
        if (later)
            Later();
        else
            Building();
        play.Leave();

        void Building()
        {
            Console.WriteLine("-- a new ship is built block by block");
            ProjectionSourceComponent hologram = Place(blueprint);
            Announced.Clear(); Settle();
            Is("placed: nothing shows yet, and the player is told why", $"{TestDecal.ToSave().Count()} shown, {WorldStore.PlannedCount()} wait, {TestDecal.Count} in all, {play.Told()}", "0 shown, 2 wait, 2 in all, 2 decals show once their blocks are built.");
            CubeGridComponent ship = NewShip(400);
            Build(hologram, ship, 0, 1); Settle();
            Is("half of the blocks of a decal", Shows(400), " | ");
            Build(hologram, ship, 2); Settle();
            Is("  all of them: there it is, on the server and on the screen", Shows(400), "1 | 1");
            TakeOut(hologram, 7); Settle();
            Is("a block under the other one is taken out of the hologram: it still waits for the rest", $"{Shows(400)}, {WorldStore.PlannedCount(ship.Entity)} wait", "1 | 1, 1 wait");
            Build(hologram, ship, 6); Settle();
            Is("  which is built: it is cut", $"{Shows(400)}, {WorldStore.PlannedCount()} wait", "1 6-1 | 1 6-1, 0 wait");
            Build(hologram, ship, 3, 4, 5); Gone(hologram); Settle();
            Is("the rest is built, the hologram is gone", $"{Shows(400)}, {TestDecal.Count} in all", "1 6-1 | 1 6-1, 2 in all");
            TestDecal.Take(On(play.Server, 400)[0].Mark); WorldStore.Changed(); Settle();
            Is("removed by the player: it stays away", Shows(400), "6-1 | 6-1");
            Is("the blueprint keeps its decals, and the next one gets its own", $"{Blueprints.KnownOf(blueprint.Builders[0]).Decals?.Decals.Count}", "2");
            Is("in the log", Wrong(), "nothing");

            Console.WriteLine("-- two at once, and the game cannot build a block");
            ProjectionSourceComponent a = Place(blueprint), b = Place(blueprint);
            Settle(); Announced.Clear();
            CubeGridComponent shipA = NewShip(401), shipB = NewShip(402);
            Build(a, shipA, 1, 2); Build(b, shipB, 6, 7); Settle();
            Is("each has its own", $"{Shows(401)}; {Shows(402)}, {WorldStore.PlannedCount()} wait", "1 | 1; 6 | 6, 2 wait");
            game.TryMaterializeBlock(b, At(b, 1)!.Value, default, false); Settle();
            Is("the game refuses to build: nothing changes", $"{Shows(402)}, {WorldStore.PlannedCount(shipB.Entity)} wait", "6 | 6, 1 wait");
            AddLiving(shipB, made[1]); TakeOut(b, 1, 2); Settle();
            Is("the same block placed by hand, the one of the hologram taken out: nothing comes", $"{Shows(402)}, {WorldStore.PlannedCount()} wait", "6 | 6, 1 wait");

            Console.WriteLine("-- onto a ship that is there, and onto a hologram");
            CubeGridComponent dock = NewShip(403);
            CubeGridComponent dockDrawn = There[play.Client][^1];
            foreach (int x in new[] { 9, 10 }) { AddLiving(dock, made[x]); AddLiving(dockDrawn, made[x]); }
            WorldStore.Wait(BlueprintTests.Decal(9, 3, grid: 403), BlueprintTests.Assets[3]); Settle();
            var (onto, parents) = PlaceOnTarget(blueprint, dock.Entity, (new Vector3I(0, 20, 0), Quaternion.Identity))!.Value;
            game.PrepareGridProjection(onto, default);
            ProjectionSourceComponent added = Hologram(next++, onto, dock);
            Settle();
            Is("onto a ship: they wait there", $"{Shows(403)}, {WorldStore.PlannedCount(dock.Entity)} wait, {TestDecal.CountOn(dockDrawn.Entity)} by its count", "9 | 9, 2 wait, 3 by its count");
            EntityObjectBuilder[] now = BlocksOf(added);
            (onto, _) = PlaceOnTarget(blueprint, added.Entity, (new Vector3I(0, 40, 0), Quaternion.Identity))!.Value;
            foreach (EntityObjectBuilder block in onto.RootBuilders)
                AddTo(added, new([0, BlocksOf(added).Length]), Guid.NewGuid(), block);
            Announced.Clear(); Settle();
            Is("onto its hologram: more wait, and the player is told how many came", $"{BlocksOf(added).Length - now.Length} blocks, {WorldStore.PlannedCount(dock.Entity)} wait, {play.Told()}", "12 blocks, 4 wait, 2 decals show once their blocks are built.");
            foreach (int y in new[] { 40, 20 })
                foreach (int x in new[] { 1, 2 })
                {
                    ProjectionSourceComponent.ChildRef at = added.Entity.Components.OfType<GridProjectionAABBComponent>().Single().TryGetBlockAt(0, new Vector3I(x, y, 0))!.Value;
                    var moved = (made[x].Item1, new Vector3I(x, y, 0), made[x].Item3);
                    _built = AddLiving(dock, moved); AddLiving(dockDrawn, moved);
                    game.TryMaterializeBlock(added, at, default, false); added.RemoveChild(at);
                    if (x == 2) Settle();
                }
            _built = null;
            Is("  the later ones are built first: each comes with its own blocks", $"{string.Join(" ", On(play.Server, 403).Select(d => $"{d.Blocks[0][0]},{d.Blocks[0][1]}"))} | {string.Join(" ", TestDecal.ToSave().Where(d => d.Decal.Grid == 403).Select(d => $"{d.Decal.Blocks[0][0]},{d.Decal.Blocks[0][1]}"))}", "9,0 1,40 1,20 | 9,0 1,40 1,20");
            ProjectionSourceComponent layers = Place(Drawn(BlueprintTests.Decal(1), BlueprintTests.Decal(2, 1), BlueprintTests.Decal(3, 2)));
            CubeGridComponent layered = NewShip(407);
            Settle();
            Build(layers, layered, 3, 4); Settle(); Build(layers, layered, 2); Settle(); Build(layers, layered, 1); Settle();
            Is("three that overlap, the upper ones are built first: they lie as in the blueprint", Shows(407), "1 2 3 | 1 2 3");
            Is("in the log", Wrong(), "nothing");
        }

        void Later()
        {
            Console.WriteLine("-- a copy of a hologram, and the game's undo");
            ProjectionSourceComponent c = Place(blueprint); Settle();
            CubeGridComponent shipC = NewShip(404);
            Build(c, shipC, 1, 2); Settle();
            ProjectionSourceComponent copied = Place(c.ProjectionData!.CloneBundle()); Announced.Clear(); Settle();
            Is("a copy gets what still waits, as its own", $"{play.Told()}, {WorldStore.PlannedCount(shipC.Entity)} still wait there", "The decal shows once its blocks are built., 1 still wait there");
            Gone(copied); Settle();
            int waiting = WorldStore.PlannedCount();
            object mark = Planned(c).Single();
            EntityBundle kept = c.ProjectionData!.CloneBundle();        // as RemoveProjectionGridAction
            Gone(c); Settle();
            Is("the hologram is removed", WorldStore.PlannedCount() - waiting + "", "-1");
            Announced.Clear();
            c = Hologram(next++, kept.CloneBundle(), shipC); Settle();
            Is("  undo: it is back under a new number, with the same decal, and nothing is announced", $"{WorldStore.PlannedCount() - waiting} {ReferenceEquals(Planned(c).Single(), mark)} {play.Told()}", "0 True nothing");
            var step = Empty<AddProjectionBlocksAction>();
            Set(step, "_references", References); Set(step, "_projection", Token(c.Entity)); Set(step, "_builders", new List<EntityObjectBuilder> { c.TryGetOB(At(c, 6)!.Value)!.DeepClone() }); Set(step, "_isProjected", false);
            TakeOut(c, 6); Build(c, shipC, 7); Settle();
            Is("a block is taken out, the other built: cut", Shows(404), "1 6-0 | 1 6-0");
            Is("  undo of taking it out", ((UndoRedoResult)AccessTools.Method(typeof(AddRemoveProjectionBlockBase), "AddProjections").Invoke(step, [new UndoContext { Session = play.Server }])!).State + "", "Success"); Settle();
            Build(c, shipC, 6); Settle();
            Is("  and it is built: whole", Shows(404), "1 6 | 1 6");
            Is("in the log", Wrong(), "nothing");

            Console.WriteLine("-- remove all, and undo of that");
            ProjectionSourceComponent d = Place(blueprint); Settle();
            CubeGridComponent shipD = NewShip(405), drawnD = There[play.Client][^1];
            Build(d, shipD, 1, 2, 3, 6); Settle();
            Is("as it is", $"{Shows(405)}, {TestDecal.CountOn(drawnD.Entity)}", "1 | 1, 2");
            TestDecal.RemoveOn(drawnD.Entity); Settle();
            Is("all of the ship, with the one that waits", $"{Shows(405)}, {TestDecal.CountOn(drawnD.Entity)}", " | , 0");
            Build(d, shipD, 7); Settle();
            Is("  its blocks are built: it stays away", Shows(405), " | ");
            TestDecal.Undo(play.Client); Settle();
            Is("  undo: both", Shows(405), "1 6 | 1 6");
            TestDecal.Redo(play.Client); Settle();
            Is("  redo: none", Shows(405), " | ");
            TestDecal.Undo(play.Client); Settle();
            Is("  undo again", Shows(405).Split(" | ")[0].Split(' ').Order().Aggregate((x, y) => x + " " + y), "1 6");
            Is("in the log", Wrong(), "nothing");

            Console.WriteLine("-- the game's undo and redo right after placing");
            int others = WorldStore.PlannedCount();
            ProjectionSourceComponent q = Place(blueprint);
            EntityBundle written = q.ProjectionData!.CloneBundle();     // as AddProjectionGridAction, at once
            Settle();
            int quick = WorldStore.PlannedCount() - others;
            object[] marks = [.. Planned(q)];
            TestDecal.RemoveAll(); WorldStore.Changed(); Gone(q); Settle();
            q = Hologram(next++, written.CloneBundle(), null); Settle();
            Is("removed by the player, undone and redone by the game: they stay away", $"{quick}, then {WorldStore.PlannedCount()}", "2, then 0");
            TestDecal.Undo(play.Client); Settle();
            Is("  the player's undo brings the very same ones", marks.All(m => Planned(q).Any(p => ReferenceEquals(p, m))) && Planned(q).Count() == 2 ? "yes" : "NO", "yes");
            var (more, _) = PlaceOnTarget(blueprint, q.Entity, (new Vector3I(0, 30, 0), Quaternion.Identity))!.Value;
            EntityObjectBuilder[] put = [.. more.RootBuilders];
            foreach (EntityObjectBuilder block in put)
                AddTo(q, new([0, BlocksOf(q).Length]), Guid.NewGuid(), block);
            for (int i = 0; i < put.Length; i++)
                q.RemoveChild(new([0, BlocksOf(q).Length - 1]));
            Settle();
            Is("added to a hologram and undone before anyone looked", Planned(q).Count() + "", "2");
            step = Empty<AddProjectionBlocksAction>();
            Set(step, "_references", References); Set(step, "_projection", Token(q.Entity)); Set(step, "_builders", put.ToList()); Set(step, "_isProjected", false);
            AccessTools.Method(typeof(AddRemoveProjectionBlockBase), "AddProjections").Invoke(step, [new UndoContext { Session = play.Server }]); Settle();
            Is("  redone: they wait again", Planned(q).Count() + "", "4");
            Gone(q); Settle();
            Is("in the log", Wrong(), "nothing");

            Console.WriteLine("-- saved, and loaded");
            ProjectionSourceComponent e = Place(blueprint), f = Place(blueprint), g = Place(blueprint);
            CubeGridComponent shipE = NewShip(406);
            Build(e, shipE, 1); 
            SavedWorld file = play.Save("Survival");
            int numberE = Numbers[e.Entity.Data.Entity], numberF = Numbers[f.Entity.Data.Entity];
            Is("one placed a moment ago is in the save already", string.Join(" ", file.Holograms.Where(h => h.Number >= numberE).Select(h => $"{h.Number - numberE}:{h.Ship}:{h.Decals.Count}")), "0:406:2 1::2 2::2");
            int before = On(play.Server, 406).Length, all = WorldStore.Now(play.Server)!.Decals.Count;
            play.Leave();
            // The next time, after somebody went on building without the plugin.
            _built = AddLiving(shipE, made[2]); _built = null; TakeOut(e, 2, 7);
            Gone(g);
            CubeGridComponent[] ships = [.. There[play.Server]], drawnShips = [.. There[play.Client]];
            AddLiving(drawnShips[^1], made[2]);
            play = new Playing("Survival", ships);
            There[play.Client] = [.. drawnShips];
            typeof(TestDecal).GetMethod("Use", Any)!.Invoke(null, [play.Client]);
            play.Until(() => Of(play.World, "Decided") is true); Settle();
            Is("one was built meanwhile: its decal comes", Shows(406), "1 | 1");
            Is("  the others are there as before", WorldStore.Now(play.Server)!.Decals.Count - all + "", "1");
            Is("  the other one still waits for its last block", WorldStore.PlannedCount(shipE.Entity) + "", "1");
            Set(game, "Session", play.Server);
            SavedWorld early = play.Save("Survival early");
            Is("saved again before the missing hologram is given up", early.Holograms.Count(h => h.Number == numberF + 1) + "", "1");
            Set(Of(play.World, "Holograms")!, "Since", 1L); Settle();
            Is("  then its decals are given up", $"{play.Save("Survival late").Holograms.Count(h => h.Number == numberF + 1)}, {play.Save("Survival late").Holograms.Count(h => h.Number == numberF)}", "0, 1");
            Build(e, shipE, 6); Settle();
            Is("built on after loading", Shows(406), "1 6-1 | 1 6-1");
            CubeGridComponent shipF = NewShip(408);
            Build(f, shipF, 1, 2);
            play.Leave();
            file = play.Save("Survival left");
            Is("the last block is built, the world is left at once and saved: the decal is in it, once", $"{file.Decals.Count(d => d.Grid == 408)}, {file.Holograms.Where(h => h.Number == numberF).Sum(h => h.Decals.Count)} still wait", "1, 1 still wait");

            // Opened from an autosave that was made without the plugin.
            string Opened(DateTime? opened, WorldRelation relation, DecalFileState main)
            {
                SavedWorld with = early with { Decals = main == DecalFileState.Empty ? [] : early.Decals };
                object loaded = Activator.CreateInstance(WorldType)!;
                Set(loaded, "OpenedSaved", opened);
                var decision = new LoadDecision(main == DecalFileState.Empty ? LoadAction.StartEmpty : LoadAction.UseMain, null, false);
                object findings = Activator.CreateInstance(typeof(WorldStore).GetNestedType("Findings", Any)!, Any, null, [early.Origin, new DecalFile(main, with), null, DateTime.UtcNow, relation, 0], null)!;
                FitResult[] fits = [.. with.Decals.Select(d => new FitResult(DecalFit.Fits, []))];
                typeof(WorldStore).GetMethods(Any).Single(m => m.Name == "Carry" && m.GetParameters().Length == 4).Invoke(null, [loaded, findings, decision, fits]);
                var waits = ((IEnumerable)Of(Of(loaded, "Holograms")!, "Saved")!).Cast<HologramDecals>().ToList();
                var known = ((SavedWorld?)Of(loaded, "Loaded"))?.Decals.Select(d => d.Mark).Concat(waits.SelectMany(h => h.Decals).Select(d => d.Decal.Mark)).ToHashSet(ReferenceEqualityComparer.Instance!);
                return $"{waits.Count}{(known != null ? $", {waits.Sum(h => h.Order.Count(m => !known.Contains(m)))} unknown in their order" : "")}";
            }
            int all_ = early.Holograms.Count;
            Is("an autosave from without the plugin, nothing showed yet: what waits comes from the main save", Opened(DateTime.UtcNow, WorldRelation.Same, DecalFileState.Empty), all_ + "");
            Is("  not if the main save is newer, or of another world", $"{Opened(DateTime.UtcNow.AddHours(-1), WorldRelation.Same, DecalFileState.Empty)} {Opened(DateTime.UtcNow, WorldRelation.Unrelated, DecalFileState.Empty)}", "0 0");
            Is("  others showed: both come, and what lies on what", Opened(DateTime.UtcNow, WorldRelation.Same, DecalFileState.HasDecals), $"{all_}, 0 unknown in their order");
            Is("in the log", Wrong(), "nothing");
        }

        IEnumerable<object> Planned(ProjectionSourceComponent of) =>
            ((IEnumerable)Of(Of(play.World, "Holograms")!, "Saved")!).Cast<HologramDecals>().Where(h => h.Number == Numbers[of.Entity.Data.Entity]).SelectMany(h => h.Decals).Select(p => p.Decal.Mark);
    }
}
