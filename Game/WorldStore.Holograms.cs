using System.Collections.Concurrent;
using System.Diagnostics;
using Keen.Game2.Simulation.GameSystems.BlockPlacement.Projections;
using Keen.Game2.Simulation.GameSystems.GridId;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Components;
using Keen.VRage.DCS.ObjectBuilders;
using Keen.VRage.Library.Mathematics;
using SE2Core;
using SE2DecalStudio.Content;

namespace SE2DecalStudio.Game;

/// <summary>
/// Decals that wait at holograms, see <see cref="HologramPlan"/>. Twice a second the server compares them with what is in the holograms and on the ships, and those whose blocks are all built
/// come onto the ship the same way as with a blueprint in creative mode. They are saved with the world. Whatever the plugin did not see, because it was off, is found out after loading.
/// </summary>
internal static partial class WorldStore
{
    /// <summary>What happened to a hologram since the last look.</summary>
    private readonly record struct HologramNews(int Number, ShipDecals? Come = null, IReadOnlyDictionary<Cell, string>? Kinds = null, Entity? Built = null, IReadOnlySet<Cell>? Back = null);

    private sealed class HologramsOfWorld
    {
        public readonly ConcurrentQueue<HologramNews> News = new();
        /// <summary>What a save gets. From the file until the server has looked for the first time.</summary>
        public volatile IReadOnlyList<HologramDecals> Saved = [];
        public volatile IReadOnlyDictionary<string, byte[]> Pictures = new Dictionary<string, byte[]>();
        /// <summary>Marks of those that the player removed before they could show.</summary>
        public readonly ConcurrentDictionary<object, bool> Unwanted = new(ReferenceEqualityComparer.Instance);
        public volatile bool LookAgain;

        // Only on the server's thread.
        public readonly List<HologramPlan> Plans = [];
        /// <summary>Loaded and not found yet.</summary>
        public readonly List<HologramPlan> Missing = [];
        public readonly Dictionary<HologramPlan, int> Blocks = [];      // how many blocks the hologram had at the last look
        public long Since;
        public bool Entered, Failed;
    }

    // ---- What Blueprints tells

    /// <param name="kinds">The blocks they came with, by their cells.</param>
    public static void OntoHologram(Session server, int number, ShipDecals decals, IReadOnlyDictionary<Cell, string> kinds) => Tell(server, new(number, Come: decals, Kinds: kinds));
    public static void BuiltOf(Session server, int number, Entity block) => Tell(server, new(number, Built: block));
    public static void BackInHologram(Session server, int number, IReadOnlySet<Cell> cells) => Tell(server, new(number, Back: cells));

    private static void Tell(Session server, HologramNews news)
    {
        if (news.Number >= 0 && Of(server) is { Holograms.Failed: false } world)
            world.Holograms.News.Enqueue(news);
    }

    /// <summary>What was in the save of this world. Until it is decided what belongs here, a save writes it back.</summary>
    private static void LoadHolograms(World world, SavedWorld? from)
    {
        (world.Holograms.Pictures, world.Holograms.Saved) = (from?.Pictures ?? new Dictionary<string, byte[]>(), from?.Holograms ?? []);
        world.Holograms.Entered = false;
    }

    // ---- For a save, and for the player

    private static SavedWorld WithHolograms(World world, SavedWorld decals)
    {
        // Those that came onto their ship a moment ago are among the others already.
        List<HologramDecals> waiting = Waits(world, decals.Decals.Select(d => d.Mark).ToHashSet<object>(ReferenceEqualityComparer.Instance));
        if (waiting.Count == 0)
            return decals with { Holograms = [] };
        var pictures = new Dictionary<string, byte[]>(decals.Pictures);
        foreach (string id in waiting.SelectMany(h => h.Decals).Select(d => d.Decal.Asset))
            if (world.Holograms.Pictures.TryGetValue(id, out byte[]? png))
                pictures[id] = png;
        return decals with { Holograms = waiting, Pictures = pictures };
    }

    private static List<HologramDecals> Waits(World world, HashSet<object>? without = null) =>
        world.Holograms.Saved.Select(h => h with { Decals = h.Decals.Where(d => without?.Contains(d.Decal.Mark) != true && !world.Holograms.Unwanted.ContainsKey(d.Decal.Mark)).ToList() })
            .Where(h => h.Decals.Count > 0).ToList();

    /// <summary>How many decals wait until their blocks are built. On one ship, or in the whole world.</summary>
    public static int PlannedCount(Entity? ship = null) => PlannedOn(ship).Count;

    private static List<PlannedDecal> PlannedOn(Entity? ship)
    {
        if (_current is not { } world || world.Holograms.Saved.Count == 0)
            return [];
        int? number = ship == null ? null : GridHelper.GetGridId(ship.Data);
        return Waits(world).Where(h => number == null || h.Ship == number).SelectMany(h => h.Decals).ToList();
    }

    /// <summary>For "remove all": they do not show later either. Returns them for undo.</summary>
    public static List<IUndoable> ForgetPlanned(Entity? ship = null)
    {
        if (_current is not { } world)
            return [];
        List<IUndoable> away = PlannedOn(ship).Select(d => (IUndoable)new Unplanned(world, d.Decal.Mark)).ToList();
        foreach (Unplanned decal in away.Cast<Unplanned>())
            decal.TakeAway();
        if (away.Count > 0)
            Log.Write($"Survival: removed {away.Count} decal(s) that waited for their blocks");
        return away;
    }

    private sealed class Unplanned(World world, object mark) : IUndoable
    {
        /// <summary>It showed when it was taken away again.</summary>
        private (SavedDecal Record, DecalAsset Asset)? _shown;

        public bool TakeAway()
        {
            if (!ReferenceEquals(world, _current))
                return false;
            DecalAsset? asset = TestDecal.Placed(mark)?.Asset;
            if ((TestDecal.Take(mark) ?? Forget(mark)) is not { } record)
                return world.Holograms.Unwanted.TryAdd(mark, true) && (world.Holograms.LookAgain = true);
            _shown = (asset ?? world.Assets.GetValueOrDefault(record.Asset)) is { } known ? (record, known) : null;
            return true;
        }

        public bool PutBack()
        {
            if (!ReferenceEquals(world, _current))
                return false;
            if (_shown is var (record, asset))
            {
                _shown = null;
                return Wait(record, asset);
            }
            return world.Holograms.Unwanted.TryRemove(mark, out _) && (world.Holograms.LookAgain = true);
        }
    }

    // ---- On the server's thread

    /// <summary>Never throws.</summary>
    private static void LookAtHolograms(World world, Session server)
    {
        HologramsOfWorld all = world.Holograms;
        if (all.Failed || Hooks.HologramFeature is not { On: true })
            return;
        try
        {
            lock (all)      // a save may ask while the server ticks
                Look(world, all, server);
        }
        catch (Exception ex)
        {
            all.Failed = true;      // what waits stays in the save as it was
            all.News.Clear();
            Log.Write($"Survival: DECALS OF HOLOGRAMS CANNOT BE FOLLOWED ANY MORE in this session: {ex}");
        }
    }

    private static void Look(World world, HologramsOfWorld all, Session server)
    {
        if (!all.Entered)
        {
            (all.Entered, all.Since) = (true, Stopwatch.GetTimestamp());
            all.Missing.AddRange(all.Saved.Select(h => HologramPlan.From(h, all.Pictures)));
        }
        Dictionary<int, ProjectionSourceComponent> there = [];
        foreach (Entity entity in HologramsOf(server))
            if (GridHelper.GetGridId(entity.Data) is >= 0 and var number && entity.TryGet<ProjectionSourceComponent>() is { ProjectionData: { Roots: > 0, Builders.Count: > 0 } } hologram)
                there[number] = hologram;
        if (there.Count + all.Plans.Count + all.Missing.Count == 0 && all.News.IsEmpty)
            return;

        var changed = new HashSet<HologramPlan>(ReferenceEqualityComparer.Instance);
        if (all.LookAgain)
        {
            all.LookAgain = false;
            changed.UnionWith(all.Plans);
        }
        Loaded(all, server, there, changed);
        var news = new List<HologramNews>();
        while (all.News.TryDequeue(out HologramNews one))
            news.Add(one);
        List<(int Number, Cell Cell, string Kind, int Ship)> built = [];
        foreach (HologramNews one in news)
            if (one.Built?.TryGet<CubeBlockComponent>() is { Grid: { } grid } block && GridHelper.GetGridId(grid.Entity.Data) is >= 0 and var on)
                built.Add((one.Number, CellOf(block), Blueprints.KindOf(block.Definition.Guid, block.BlockOrientation), on));

        // Those that are new, or back.
        int came = 0, leftOut = 0;
        foreach (var (number, hologram) in there)
        {
            EntityObjectBuilder ship = hologram.ProjectionData!.Builders[0];
            HologramPlan? plan = all.Plans.Find(p => p.Number == number);
            var (same, decals) = Blueprints.KnownOf(ship);
            if (plan == null && same is { Number: >= 0 })
            {
                Log.Write($"Undo: hologram {same.Number} is back as {number}");
                (same.Number, plan) = (number, same);
                if (!all.Plans.Contains(plan))
                    all.Plans.Add(plan);
                plan.Back(null, KindIn(hologram));
                changed.Add(plan);
            }
            else if (plan == null && decals != null)
            {
                Come(number, hologram, decals, [], same);
            }
        }
        // All that was added to one hologram, as many as can come at once.
        foreach (var onto in news.Where(n => n.Come != null).GroupBy(n => n.Number))
            if (there.TryGetValue(onto.Key, out ProjectionSourceComponent? hologram))
                Come(onto.Key, hologram, Blueprints.Together(onto.Select(n => n.Come!)), onto.SelectMany(n => n.Kinds!), null);
        if (came > 0)
            Tell(came == 1 ? "The decal shows once its blocks are built." : $"{came} decals show once their blocks are built.");
        if (leftOut > 0)
            Tell($"{leftOut} decals were left out: at most {MovedDecals.MostAtOnce} can be placed at once.");

        // What came back can be built already.
        foreach (HologramNews one in news)
            if (all.Plans.Find(p => p.Number == one.Number) is { } plan)
            {
                if (one.Back != null && there.TryGetValue(one.Number, out ProjectionSourceComponent? hologram))
                    plan.Back(one.Back, With(KindIn(hologram), BuiltFrom(one.Number)));
                changed.Add(plan);
            }
        foreach (var (number, cell, kind, ship) in built)
            all.Plans.Find(p => p.Number == number)?.Built(cell, kind, ship);

        foreach (HologramPlan plan in all.Plans.ToList())
        {
            int blocks = there.TryGetValue(plan.Number, out ProjectionSourceComponent? hologram) ? BlocksIn(hologram) : 0;
            if (!changed.Contains(plan) && all.Blocks.TryGetValue(plan, out int before) && before == blocks)
                continue;
            changed.Add(plan);
            all.Blocks[plan] = blocks;
            plan.Look(hologram == null ? null : KindIn(hologram));
            if (plan.Ship is { } number)
            {
                CubeGridComponent? ship = ShipOf(server, number);
                if (ship == null && plan.Holds && plan.Missed++ < 20)
                    all.Blocks.Remove(plan);        // perhaps it is only just coming: look again
                else if (plan.Ready(KindOn(ship), all.Unwanted.ContainsKey) is { } step)
                {
                    Happened(world, step);          // also while the world is being left, for its last save
                    Log.Write($"Survival: {step.Come.Count} decal(s){(step.Back.Count > 0 ? $" and parts of {step.Back.Count}" : "")} show on ship {number}, their blocks are built");
                }
            }
            if (hologram != null)
                Blueprints.Note(hologram.ProjectionData!.Builders[0], plan, all.Unwanted.ContainsKey);
            else if (!plan.Holds)
            {
                all.Plans.Remove(plan);         // the game's undo can still know it
                all.Blocks.Remove(plan);
            }
        }
        if (changed.Count == 0)
            return;
        var pictures = new Dictionary<string, byte[]>();
        foreach (var (id, png) in all.Plans.Concat(all.Missing).SelectMany(p => p.Pictures))
            pictures[id] = png;
        foreach (var (id, png) in all.Pictures)
            pictures.TryAdd(id, png);           // a save that is just being written may still need them
        all.Pictures = pictures;
        all.Saved = all.Plans.Concat(all.Missing).Select(p => p.ToSave()).OfType<HologramDecals>().ToList();
        HashSet<string> used = all.Saved.SelectMany(h => h.Decals).Select(d => d.Decal.Asset).ToHashSet();
        all.Pictures = pictures.Where(p => used.Contains(p.Key)).ToDictionary();

        Dictionary<Cell, string> BuiltFrom(int number)
        {
            var kinds = new Dictionary<Cell, string>();
            foreach (var one in built.Where(b => b.Number == number))
                kinds[one.Cell] = one.Kind;
            return kinds;
        }

        void Come(int number, ProjectionSourceComponent hologram, ShipDecals decals, IEnumerable<KeyValuePair<Cell, string>> cameWith, HologramPlan? fresh)
        {
            HologramPlan? plan = all.Plans.Find(p => p.Number == number);
            if (plan == null)
                all.Plans.Add(plan = fresh ?? new HologramPlan());
            plan.Number = number;
            plan.Ship ??= ShipUnder(server, hologram);
            List<object> below = plan.Ship is { } on && Now(server) is { } now ? now.Decals.Where(d => d.Grid == on).Select(d => d.Mark).ToList() : [];
            // The first blocks can be built already, or taken away again by the game's undo, which can bring them back.
            Dictionary<Cell, string> known = BuiltFrom(number);
            foreach (var (cell, kind) in cameWith)
                known.TryAdd(cell, kind);
            int waits = plan.Add(decals, With(KindIn(hologram), known), below);
            Log.Write($"Survival: {waits} of {decals.Decals.Count} decal(s) wait at hologram {number}{(plan.Ship is { } ship ? $" of ship {ship}" : "")}");
            (came, leftOut) = (came + waits, leftOut + decals.LeftOut);
            changed.Add(plan);
        }
    }

    /// <summary>
    /// Those from the save. If the hologram is still there it goes on; what is not in it any more was built or taken out while the plugin was off. If it is gone, the ship that it was built on
    /// says which. Without a ship that is known nothing is done: such a ship can still be found under "Recover".
    /// </summary>
    private static void Loaded(HologramsOfWorld all, Session server, Dictionary<int, ProjectionSourceComponent> there, HashSet<HologramPlan> changed)
    {
        bool settled = Stopwatch.GetElapsedTime(all.Since).TotalSeconds > SettleSeconds;
        foreach (HologramPlan plan in all.Missing.ToList())
        {
            ProjectionSourceComponent? hologram = there.GetValueOrDefault(plan.Number);
            plan.Ship ??= hologram == null ? null : ShipUnder(server, hologram);
            CubeGridComponent? ship = plan.Ship is { } number ? ShipOf(server, number) : null;
            if (!settled && (hologram == null || (plan.Ship != null && ship == null)))
                continue;
            all.Missing.Remove(plan);
            plan.Look(hologram == null ? null : KindIn(hologram), KindOn(ship));
            Log.Write($"Survival: {plan.ToSave()?.Decals.Count ?? 0} decal(s) wait at {(hologram == null ? "a hologram that is gone, number" : "hologram")} {plan.Number}{(plan.Ship != null ? $" of ship {plan.Ship}{(ship == null ? ", which is gone" : "")}" : "")}");
            all.Plans.Add(plan);
            changed.Add(plan);
        }
    }

    private static IEnumerable<Entity> HologramsOf(Session server) => server.GetEntitiesOfType<ProjectionSourceComponent>();

    private static Cell CellOf(CubeBlockComponent block) => block.GetFirstOccupiedCell() is var c ? new(c.X, c.Y, c.Z) : default;

    private static CubeGridComponent? ShipOf(Session server, int number) => GridsOf(server).FirstOrDefault(g => g.Number == number).Grid?.TryGet<CubeGridComponent>();

    private static int? ShipUnder(Session server, ProjectionSourceComponent hologram) =>
        hologram.Entity.TryGet<AttachedToGridComponent>()?.AttachedGrid is { } ship && GridHelper.GetGridId(ship.Data) is >= 0 and var number ? number : null;

    private static Func<Cell, string?> KindOn(CubeGridComponent? ship) => Once(cell => ship == null ? null : Kinds(ship, [cell]).GetValueOrDefault(cell));

    private static Func<Cell, string?> With(Func<Cell, string?> kindAt, Dictionary<Cell, string> or) => cell => kindAt(cell) ?? or.GetValueOrDefault(cell);

    /// <summary>Many decals can lie on the same block.</summary>
    private static Func<Cell, string?> Once(Func<Cell, string?> ask)
    {
        var known = new Dictionary<Cell, string?>();
        return cell => known.TryGetValue(cell, out string? kind) ? kind : known[cell] = ask(cell);
    }

    private static int BlocksIn(ProjectionSourceComponent hologram) => hologram.ProjectionData!.Builders[0].TryGetDirectChilds().Length;

    /// <summary>The hologram is asked for its block at a cell, as the game's own tools do.</summary>
    private static Func<Cell, string?> KindIn(ProjectionSourceComponent hologram)
    {
        GridProjectionAABBComponent? blocks = hologram.Entity.TryGet<GridProjectionAABBComponent>();
        return Once(cell => blocks?.TryGetBlockAt(0, new Vector3I(cell.X, cell.Y, cell.Z)) is { } at && hologram.TryGetOB(at) is { } block ? Blueprints.KindOf(block, cell) : null);
    }
}
