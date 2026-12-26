using System.Reflection;
using System.Runtime.CompilerServices;
using Keen.Game2.Client.GameSystems.Blueprints;
using Keen.Game2.Simulation.GameSystems.GridId;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.Core.Worlds;
using Keen.VRage.DCS.Components;
using Keen.VRage.DCS.ObjectBuilders;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Utils.Cloning;
using SE2Core;
using SE2DecalStudio.Content;
using GameTask = Keen.VRage.Library.Threading.Task;
using BlueprintTask = Keen.VRage.Library.Threading.Task<Keen.Game2.Client.GameSystems.Blueprints.BlueprintEntityBundle?>;
using SpawnTask = Keen.VRage.Library.Threading.Task<Keen.VRage.DCS.Components.Entity[]>;

namespace SE2DecalStudio.Game;

/// <summary>
/// Decals go along when a ship is copied. The game copies a ship and all that hang on it into a bundle with one builder for each of them, and hands copies of
/// that around until new ships are made of it. The decals of a ship are tied to its builder and follow it through all these copies; from there they
/// get into a blueprint, out of a blueprint, and onto each new ship as decals of its own. Nothing is added to the builders themselves: the game saves the
/// same as without the plugin.
/// Ships that are added to others, and parts of ships: Blueprints.Merging.cs. Survival, where a ship is a hologram first: Blueprints.Holograms.cs.
/// </summary>
internal static partial class Blueprints
{
    /// <summary>Weak: gone with the builder. None of a ship that is known to have no decals, nothing where that is not known.</summary>
    private static readonly ConditionalWeakTable<EntityObjectBuilder, ShipDecals> Tied = [];

    /// <summary>The ship that the game is copying on this thread. Weak: if the game breaks off, it stays here, and would hold its whole world in memory.</summary>
    [ThreadStatic] private static WeakReference<Entity>? _copying;
    /// <summary>The numbers of this ship and of all that are copied with it, in the order of the bundle.</summary>
    [ThreadStatic] private static int[]? _living;

    private static PropertyInfo? _lifetime, _session;

    public static void Declare(Feature f)
    {
        f.Prefix(typeof(GridSerializationExtensions), nameof(GridSerializationExtensions.SerializeGridToBundle), typeof(Blueprints), nameof(BeforeCopying));
        f.Postfix(typeof(GridSerializationExtensions), nameof(GridSerializationExtensions.SerializeGridToBundle), typeof(Blueprints), nameof(AfterCopying));
        f.Postfix(typeof(EntityBundle), ".ctor", typeof(Blueprints), nameof(AfterCopy), args: [typeof(EntityBundle).MakeByRefType(), typeof(CloningContext).MakeByRefType()]);
        f.Postfix(typeof(BlueprintWriter), nameof(BlueprintWriter.UpdateGridData), typeof(Blueprints), nameof(AfterSaving));
        f.Postfix(typeof(Blueprint), nameof(Blueprint.TryLoadGridAsync), typeof(Blueprints), nameof(AfterLoading));
        f.Postfix(typeof(SimpleEntitySpawnerSessionComponent), nameof(SimpleEntitySpawnerSessionComponent.SpawnBundle), typeof(Blueprints), nameof(AfterSpawning));
        _lifetime = f.NeedProperty(typeof(Blueprint), "BlueprintSystemLifetime");       // as the game's own part of saving
        _session = f.NeedProperty(typeof(SessionComponent), "Session");
    }

    // ---- From a ship into a bundle, and from bundle to bundle

    /// <summary>The server's thread. Of a single block the game makes a new ship, which takes no decals along.</summary>
    private static void BeforeCopying(CubeGridComponent grid, Vector3I? targetBlock) => (_copying, _living) = (targetBlock == null ? new(grid.Entity) : null, null);

    /// <summary>Not called if the game's part fails. So nothing is tied before: what is noted then is not used, and gone the next time.</summary>
    private static void AfterCopying(Session serverSession, (EntityBundle, BoundingBoxI)? __result)
    {
        int[]? living = _living;
        (_copying, _living) = (null, null);
        if (__result is not var (copy, _))
            return;
        if (living != null)
            TieFrom(serverSession, living, copy);
        else if (copy.Builders is [{ } single, ..])
            Tied.Remove(single);        // of a single block, or not known: see AfterCopyingPart
    }

    /// <summary>Any thread. At the end of copying a ship the game makes a copy that does not know the living ships any more; the first one still does.</summary>
    private static void AfterCopy(EntityBundle __instance, EntityBundle instance)
    {
        if (_copying != null && _copying.TryGetTarget(out Entity? ship) && instance.Entities is [{ } first, ..] && ReferenceEquals(first, ship))
            _living = [.. instance.Entities.Take(instance.Roots).Select(e => e?.TryGet<CubeGridComponent>() != null ? GridHelper.GetGridId(e.Data) : -1)];
        int ships = Math.Min(instance.Roots, Math.Min(instance.Builders.Count, __instance.Builders.Count));
        for (int i = 0; i < ships; i++)
        {
            if (Tied.TryGetValue(instance.Builders[i], out ShipDecals? decals))
                Tied.AddOrUpdate(__instance.Builders[i], decals);
            if (Same.TryGetValue(instance.Builders[i], out HologramPlan? plan))
                Same.AddOrUpdate(__instance.Builders[i], plan);
        }
    }

    private static void TieFrom(Session server, int[] living, EntityBundle copy)
    {
        if (Known(server) is not { } world)
            return;
        int all = 0;
        for (int i = 0; i < Math.Min(living.Length, Math.Min(copy.Roots, copy.Builders.Count)); i++)
            if (living[i] >= 0)
                all += Tie(copy.Builders[i], world, living[i], false).Decals.Count;
        if (all > 0)
            Log.Write($"Blueprint: copied {all} decal(s) with {copy.Roots} ship(s)");
    }

    private static SavedWorld? Known(Session server)
    {
        SavedWorld? world = WorldStore.Now(server);
        if (world == null)
            Log.Write("Blueprint: a ship was copied without its decals, because it is not decided yet where this world's decals are.");
        return world;
    }

    /// <summary>The decals of a living ship go along with what was written down for it, as far as they are on blocks that are in there.</summary>
    /// <param name="part">Only a part of the ship was written down.</param>
    /// <param name="same">This is for the ship itself, not for a copy.</param>
    internal static ShipDecals Tie(EntityObjectBuilder ship, SavedWorld world, int number, bool part, bool same = false)
    {
        List<SavedDecal> on = world.Decals.Where(d => d.Grid == number).ToList();
        if (on.Count > 0)
        {
            HashSet<Cell> there = BlocksAt(ship, MovedDecals.CellsUnder(on)).Keys.ToHashSet();
            on = on.Select(d => d.On(there, part)).OfType<SavedDecal>().ToList();
        }
        ShipDecals tied = ShipDecals.Of(on, world.Pictures) with { Was = same ? number : null };
        Tied.AddOrUpdate(ship, tied);
        return tied;
    }

    // ---- Into a blueprint and out of it

    private static void AfterSaving(BlueprintWriter __instance, BlueprintEntityBundle bundle, ref GameTask __result)
    {
        // Now, because the player may go on with the same bundle while it is being saved.
        EntityObjectBuilder[] ships = [.. bundle.Bundle.RootBuilders];
        ShipDecals?[] decals = [.. ships.Select(s => Tied.TryGetValue(s, out ShipDecals? tied) ? tied : null)];
        if (decals.All(d => d == null))
        {
            Log.Write($"Blueprint: it is not known whether the ship saved as {BlueprintFile.NameOf(__instance.Blueprint.Container)} had decals. If there are any in the blueprint, they stay.");
            return;
        }
        if (_lifetime!.GetValue(__instance.Blueprint) is { } lifetime)
            __result = Save(__instance.Blueprint, ships, decals, __result, lifetime);
    }

    // Each of these must name what it lives as long as, see WorldStore. It is what the game's own part lives as long as.

    private static async GameTask Save(Blueprint blueprint, EntityObjectBuilder[] ships, ShipDecals?[] decals, GameTask game, object lifetime)
    {
        await GameTask.SetLifetime(lifetime);
        await game;         // if that fails, whoever saves is told as always
        await BlueprintFile.Save(blueprint.Container, () => Describe(ships, decals), lifetime, WorldStore.Tell);
    }

    /// <summary>The game only loads the ship of a blueprint to place it, never for its list.</summary>
    private static void AfterLoading(Blueprint __instance, object lifetime, ref BlueprintTask __result) => __result = Load(__instance, __result, lifetime);

    private static async BlueprintTask Load(Blueprint blueprint, BlueprintTask game, object lifetime)
    {
        await GameTask.SetLifetime(lifetime);
        BlueprintEntityBundle? bundle = await game;
        if (bundle != null)
            await BlueprintFile.Load(blueprint.Container, () => Describe([.. bundle.Bundle.RootBuilders]), decals =>
            {
                for (int i = 0; i < decals.Count; i++)
                    if (decals[i] is { } on)
                        Tied.AddOrUpdate(bundle.Bundle.Builders[i], on);
            }, lifetime, WorldStore.Tell);
        return bundle;
    }

    private static List<BlueprintShip> Describe(EntityObjectBuilder[] ships, ShipDecals?[]? decals = null) =>
        ships.Select((ship, i) => new BlueprintShip(new(() => PlanOf(ship)), Between(ships[0], ship), decals?[i])).ToList();

    /// <summary>From the main ship to another one, in metres.</summary>
    private static double[] Between(EntityObjectBuilder main, EntityObjectBuilder ship)
    {
        if (ship.TryGetOB<WorldTransformComponent, WorldTransformComponentObjectBuilder>() is not { } there || main.TryGetOB<WorldTransformComponent, WorldTransformComponentObjectBuilder>() is not { } from)
            return [0, 0, 0];
        Vector3D at = WorldTransform.GetRelativeTransform(there.Transform, from.Transform).Position;
        return [at.X, at.Y, at.Z];
    }

    /// <summary>Any thread. Each block by the same cell as the block on the living ship, see <see cref="CubeBlockComponent.GetFirstOccupiedCell"/>: decals know their blocks by it.</summary>
    internal static ShipPlan PlanOf(EntityObjectBuilder ship)
    {
        Span<EntityObjectBuilder> parts = ship.TryGetDirectChilds();
        var blocks = new List<(Vector3I, Guid, IntegerOrientation)>(parts.Length);
        foreach (EntityObjectBuilder part in parts)
            if (part.Definition.TryGetDefinition<CubeBlockComponent, CubeBlockDefinition>() is { } block && part.TryGetOB<ChildTransformComponent, ChildTransformComponentObjectBuilder>() is { } place)
                blocks.Add((block.GetTransformedOccupiedCellGroups(place.Transform)[0].Min, block.Guid, new(place.Transform.Orientation)));
        return PlanOf(blocks);
    }

    /// <summary>Any thread. The living ship and what the game writes down for it give the same.</summary>
    internal static ShipPlan PlanOf(IEnumerable<(Vector3I First, Guid Block, IntegerOrientation Turn)> blocks)
    {
        var kinds = new Dictionary<(Guid, IntegerOrientation), string>();
        return new(blocks.Select(b =>
        {
            if (!kinds.TryGetValue((b.Block, b.Turn), out string? kind))
                kinds.Add((b.Block, b.Turn), kind = KindOf(b.Block, b.Turn));
            return (new Cell(b.First.X, b.First.Y, b.First.Z), kind);
        }));
    }

    /// <summary>Saved with the decals: must stay as it is.</summary>
    internal static string KindOf(Guid block, IntegerOrientation turn) => $"{block:N}/{(int)turn.Forward}{(int)turn.Up}";

    /// <summary>The blocks that are known by these cells.</summary>
    private static Dictionary<Cell, EntityObjectBuilder> BlocksAt(EntityObjectBuilder ship, IReadOnlySet<Cell> cells)
    {
        var blocks = new Dictionary<Cell, EntityObjectBuilder>();
        foreach (EntityObjectBuilder part in ship.TryGetDirectChilds())
            if (blocks.Count == cells.Count)
                break;
            else if (CellOf(part) is { } cell && cells.Contains(cell))
                blocks.TryAdd(cell, part);
        return blocks;
    }

    private static Cell? CellOf(EntityObjectBuilder part)
    {
        if (part.Definition.TryGetDefinition<CubeBlockComponent, CubeBlockDefinition>() is not { } block || part.TryGetOB<ChildTransformComponent, ChildTransformComponentObjectBuilder>() is not { } place)
            return null;
        Vector3I first = block.GetTransformedOccupiedCellGroups(place.Transform)[0].Min;
        return new(first.X, first.Y, first.Z);
    }

    // ---- Onto new ships, and onto those that are there

    /// <summary>The server's thread. The game shows its preview of a ship the same way, on the client's side: that one gets none.</summary>
    private static void AfterSpawning(SimpleEntitySpawnerSessionComponent __instance, GameEntitySerializer.BundleInitArgs bundle, ref SpawnTask __result)
    {
        if (bundle.Bundle is not { } ships)
            return;
        ShipDecals?[]? decals = null;
        for (int i = 0; i < Math.Min(ships.Roots, ships.Builders.Count); i++)
            if (Tied.TryGetValue(ships.Builders[i], out ShipDecals? tied) && (tied.Decals.Count > 0 || tied.Was != null))
                (decals ??= new ShipDecals?[ships.Roots])[i] = tied;
        List<(Entity Ship, ShipDecals On)> onto = OntoOthers(bundle);
        if ((decals == null && onto.Count == 0) || Sessions.Server is not { } server || !ReferenceEquals(_session!.GetValue(__instance), server))
            return;         // almost always: the game's task stays what it was
        decals ??= [];
        if (!__result.IsCompleted)
        {
            __result = Spawn(server, __result, decals, onto);
            return;
        }
        // Whoever cannot wait must get the ships at once.
        try
        {
            if (!__result.TryGetResult(out Entity[]? there))
                return;
            __result = new SpawnTask(there);
            PutOn(server, there, decals, onto);
        }
        catch (Exception ex) { __result = GameTask.FromException<Entity[]>(ex); }       // the game's own, not to be taken for one of ours
    }

    private static async SpawnTask Spawn(Session server, SpawnTask game, ShipDecals?[] decals, List<(Entity Ship, ShipDecals On)> onto)
    {
        await GameTask.SetLifetime(server.Lifetime);
        Entity[] ships = await game;
        PutOn(server, ships, decals, onto);
        return ships;
    }

    /// <summary>Never throws: the ships are there. They come in the order of the bundle.</summary>
    private static void PutOn(Session server, Entity[] ships, ShipDecals?[] decals, List<(Entity Ship, ShipDecals On)> onto)
    {
        for (int i = 0; i < Math.Min(ships.Length, decals.Length); i++)
            if (decals[i] is { } on)
                Give(ships[i], on, false);
        foreach (var (ship, on) in onto)
            Give(ship, on, true);

        void Give(Entity ship, ShipDecals on, bool there)
        {
            try
            {
                if (ship.TryGet<CubeGridComponent>() == null)
                    return;
                int number = GridHelper.GetGridId(ship.Data);
                if (number >= 0 && WorldStore.Arrive(server, number, on, there))
                    Log.Write(there ? $"Blueprint: {on.Decals.Count} decal(s) came onto ship {number} with new blocks" : on.Was is { } was ? $"Undo: ship {was} is back as {number} with {on.Decals.Count} decal(s)"
                        : $"Blueprint: ship {number} was placed with {on.Decals.Count} decal(s)");
                else
                    Log.Write($"Blueprint: {on.Decals.Count} decal(s) ARE LOST, the ship has {(number < 0 ? "no number" : $"the number {number} in a world that is not known")}");
                if (on.LeftOut > 0)
                    WorldStore.Tell($"{on.LeftOut} decals were left out: at most {MovedDecals.MostAtOnce} can be placed at once.");
            }
            catch (Exception ex) { Log.Write($"Blueprint: A SHIP DID NOT GET ITS DECALS: {ex}"); }
        }
    }
}
