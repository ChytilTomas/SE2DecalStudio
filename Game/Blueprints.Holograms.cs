using System.Reflection;
using System.Runtime.CompilerServices;
using Keen.Game2.Simulation.GameSystems.BlockPlacement;
using Keen.Game2.Simulation.GameSystems.BlockPlacement.Projections;
using Keen.Game2.Simulation.GameSystems.GridId;
using Keen.Game2.Simulation.GameSystems.UndoRedo;
using Keen.Game2.Simulation.GameSystems.UndoRedo.EntityReferences;
using Keen.Game2.Simulation.GameSystems.UndoRedo.UndoableActions;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Components;
using Keen.VRage.DCS.ObjectBuilders;
using Keen.VRage.Multiplayer.Utils;
using SE2Core;
using SE2DecalStudio.Content;

namespace SE2DecalStudio.Game;

/// <summary>
/// Blueprints in survival. The game makes one hologram of what is placed, or adds the blocks to the hologram that a ship has already, and a tool turns one block after the other into a real one.
/// The hologram keeps the builders of its blocks, and the decals are tied to the builder of its ship as everywhere else, so they are also there for copies of a hologram. The rest is in
/// WorldStore.Holograms.cs. Everything here runs on the server's thread, and never keeps the game from placing or building.
/// </summary>
internal static partial class Blueprints
{
    /// <summary>
    /// Which hologram this is, by the builder of its ship. The game's undo writes a hologram down before it goes, and the note follows as decals do: so it is the same one when it is back.
    /// </summary>
    private static readonly ConditionalWeakTable<EntityObjectBuilder, HologramPlan> Same = [];
    /// <summary>Decals on their way onto something that is there already, by the block that they were moved with.</summary>
    private static readonly ConditionalWeakTable<EntityObjectBuilder, Loose> Anchored = [];

    private static FieldInfo? _undoneProjection, _undoneReferences, _undoneBlocks;

    public static void DeclareHolograms(Feature f)
    {
        f.Postfix(typeof(GridProjectionsSessionComponent), nameof(GridProjectionsSessionComponent.PrepareGridProjection), typeof(Blueprints), nameof(AfterPreparingHologram));
        f.Postfix(typeof(GridProjectionsSessionComponent), nameof(GridProjectionsSessionComponent.TryMaterializeBlock), typeof(Blueprints), nameof(AfterBuilding));
        // Not AddChild, which only passes it on: in the game's compiled code that has become part of whoever calls it, and nothing can be hooked there. The game calls this one by its address.
        f.Postfix(typeof(ProjectionSourceComponent), "OnChildAdded", typeof(Blueprints), nameof(AfterAddingToHologram));
        Type undo = typeof(AddRemoveProjectionBlockBase);
        (_undoneProjection, _undoneReferences, _undoneBlocks) = (f.NeedField(undo, "_projection"), f.NeedField(undo, "_references"), f.NeedField(undo, "_builders"));
        f.Postfix(undo, "AddProjections", typeof(Blueprints), nameof(AfterBlocksBackInHologram));
    }

    /// <summary>A new hologram, also if it was copied from another one. Single blocks have become a ship of their own by now.</summary>
    private static void AfterPreparingHologram(EntityBundle projectionData)
    {
        try
        {
            if (projectionData.Roots == 0 || projectionData.Builders is not [{ } ship, ..])
                return;
            Same.Remove(ship);
            if (LooseIn.TryGetValue(projectionData, out List<Loose>? loose))
            {
                LooseIn.Remove(projectionData);
                Tied.AddOrUpdate(ship, Together([Tied.TryGetValue(ship, out ShipDecals? own) ? own : ShipDecals.None, .. loose.Select(l => l.Moved).OfType<ShipDecals>()]));
            }
            // At once: the game writes the hologram down for its undo as soon as it is placed.
            if (Tied.TryGetValue(ship, out ShipDecals? decals) && decals.Decals.Count > 0)
                Same.AddOrUpdate(ship, new HologramPlan());
        }
        catch (Exception ex) { Log.Write($"Survival: a hologram did not get its decals: {ex}"); }
    }

    /// <summary>The blocks of one copy come one after the other. What was moved with them is told once. The client's side gets builders of its own, which nothing is known about.</summary>
    private static void AfterAddingToHologram(ProjectionSourceComponent __instance, Detached<EntityObjectBuilder> child)
    {
        if (child.Value == null || !Anchored.TryGetValue(child.Value, out Loose? loose))
            return;
        Anchored.Remove(child.Value);
        if (loose.Moved is { Decals.Count: > 0 } decals && Sessions.Server is { } server)
            WorldStore.OntoHologram(server, GridHelper.GetGridId(__instance.Entity.Data), decals, loose.Kinds());
    }

    private static void AfterBuilding(GridProjectionsSessionComponent __instance, ProjectionSourceComponent projection, (BuildResultEnum Result, Entity? MaterializedBlock) __result)
    {
        if (__result is (BuildResultEnum.Success, { } block) && Sessions.Server is { } server && ReferenceEquals(_session!.GetValue(__instance), server))
            WorldStore.BuiltOf(server, GridHelper.GetGridId(projection.Entity.Data), block);
    }

    private static void AfterBlocksBackInHologram(AddRemoveProjectionBlockBase __instance, UndoRedoResult __result)
    {
        if (__result.State != UndoRedoResultStates.Success || Sessions.Server is not { } server
            || ((EntityReferenceCollection)_undoneReferences!.GetValue(__instance)!).TryGetEntity((EntityToken)_undoneProjection!.GetValue(__instance)!) is not { } hologram)
            return;
        WorldStore.BackInHologram(server, GridHelper.GetGridId(hologram.Data), ((List<EntityObjectBuilder>)_undoneBlocks!.GetValue(__instance)!).Select(CellOf).OfType<Cell>().ToHashSet());
    }

    // ---- For WorldStore

    /// <summary>What is known about a hologram by the builder of its ship.</summary>
    internal static (HologramPlan? Same, ShipDecals? Decals) KnownOf(EntityObjectBuilder ship) =>
        (Same.TryGetValue(ship, out HologramPlan? plan) ? plan : null, Tied.TryGetValue(ship, out ShipDecals? decals) && decals.Decals.Count > 0 ? decals : null);

    /// <summary>From now on copies of the hologram know it, and get what lies on the blocks that are still in it.</summary>
    internal static void Note(EntityObjectBuilder ship, HologramPlan plan, Func<object, bool> unwanted)
    {
        Same.AddOrUpdate(ship, plan);
        Tied.AddOrUpdate(ship, plan.OnPlanned(unwanted));
    }

    internal static string? KindOf(EntityObjectBuilder block, Cell cell) =>
        CellOf(block) == cell && block.TryGetOB<ChildTransformComponent, ChildTransformComponentObjectBuilder>() is { } place
        && block.Definition.TryGetDefinition<CubeBlockComponent, CubeBlockDefinition>() is { } kind
            ? KindOf(kind.Guid, new(place.Transform.Orientation)) : null;
}
