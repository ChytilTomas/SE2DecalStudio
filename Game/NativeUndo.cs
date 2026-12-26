using System.Reflection;
using System.Runtime.CompilerServices;
using Keen.Game2.Simulation.GameSystems.GridId;
using Keen.Game2.Simulation.GameSystems.UndoRedo;
using Keen.Game2.Simulation.GameSystems.UndoRedo.EntityReferences;
using Keen.Game2.Simulation.GameSystems.UndoRedo.UndoableActions;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Components;
using Keen.VRage.DCS.ObjectBuilders;
using Keen.VRage.Library.Mathematics;
using SE2Core;
using SE2DecalStudio.Content;

namespace SE2DecalStudio.Game;

/// <summary>
/// Decals go and come back with the game's own undo and redo. It takes away what was built, or brings back what was removed: blocks on the same ship at the same place, or a whole
/// ship, which gets a new number. The decals are the same ones as before, so the player's own steps with them stay valid. Everything here runs on the server's thread.
/// </summary>
internal static class NativeUndo
{
    /// <summary>Weak: gone when the game forgets that step.</summary>
    private static readonly ConditionalWeakTable<AddRemoveBlocksBase, TakenDecals> Taken = [];

    /// <summary>What both kinds of steps know.</summary>
    private sealed class Fields(Feature f, Type step)
    {
        private readonly FieldInfo? _references = f.NeedField(step, "_references"), _grid = f.NeedField(step, "_grid"), _builder = f.NeedField(step, "_builder"), _tokens = f.NeedField(step, "_collectedTokens");

        public EntityReferenceCollection References(object step) => (EntityReferenceCollection)_references!.GetValue(step)!;
        /// <summary>The ship, or null if it is not there.</summary>
        public Entity? Ship(object step) => References(step).TryGetEntity((EntityToken)_grid!.GetValue(step)!);

        /// <summary>The ships that this step brings back get the decals that they have now.</summary>
        public void Tie(object step, SavedWorld world)
        {
            EntityReferenceCollection references = References(step);
            var (builder, tokens) = ((EntityBundle)_builder!.GetValue(step)!, (Dictionary<EntityObjectBuilder, EntityToken>)_tokens!.GetValue(step)!);
            for (int i = 0; i < Math.Min(builder.Roots, builder.Builders.Count); i++)
                if (tokens.TryGetValue(builder.Builders[i], out EntityToken token) && references.TryGetEntity(token) is { } ship && ship.TryGet<CubeGridComponent>() != null
                    && GridHelper.GetGridId(ship.Data) is >= 0 and var number)
                    Blueprints.Tie(builder.Builders[i], world, number, false, same: true);
        }
    }

    private static Fields _ofBlocks = null!, _ofShip = null!;
    private static FieldInfo? _blocks;

    public static void Declare(Feature f)
    {
        Type blocks = typeof(AddRemoveBlocksBase), ship = typeof(AddRemoveGridBase);
        (_ofBlocks, _ofShip, _blocks) = (new(f, blocks), new(f, ship), f.NeedField(blocks, "_blocks"));
        f.Postfix(blocks, ".ctor", typeof(NativeUndo), nameof(AfterNotingBlocks), args: [typeof(Entity), typeof(IEnumerable<Entity>)]);
        f.Prefix(blocks, "RemoveBlocks", typeof(NativeUndo), nameof(BeforeBlocksGo));
        f.Postfix(blocks, "RemoveBlocks", typeof(NativeUndo), nameof(AfterBlocksWent));
        f.Postfix(blocks, "SpawnBlocks", typeof(NativeUndo), nameof(AfterBlocksCame));
        f.Postfix(ship, ".ctor", typeof(NativeUndo), nameof(AfterNotingShip));
        f.Prefix(ship, "RemoveGrid", typeof(NativeUndo), nameof(BeforeShipGoes));
    }

    // ---- Blocks

    /// <summary>The player is about to remove these blocks, or has just added them.</summary>
    private static void AfterNotingBlocks(AddRemoveBlocksBase __instance)
    {
        if (__instance is AddBlocksAction || Look(__instance) is not { } taken || Sessions.Server is not { } server || _ofBlocks.Ship(__instance) is not { } ship)
            return;
        Taken.AddOrUpdate(__instance, taken);
        // The game takes the blocks away right after this. The client notices later: until then the next step must not count these decals.
        WorldStore.Went(server, GridHelper.GetGridId(ship.Data), taken);
        Log.Write($"Undo: noted {Say(taken)} on blocks that are removed");
    }

    private static void BeforeBlocksGo(AddRemoveBlocksBase __instance, out TakenDecals? __state)
    {
        __state = null;
        try { __state = Look(__instance); }
        catch (Exception ex) { Log.Write($"Undo: decals on these blocks could not be noted: {ex}"); }       // the game goes on
    }

    private static void AfterBlocksWent(AddRemoveBlocksBase __instance, UndoRedoResult __result, TakenDecals? __state)
    {
        if (__result.State != UndoRedoResultStates.Success)
            return;
        Taken.Remove(__instance);
        if (__state == null || Sessions.Server is not { } server || _ofBlocks.Ship(__instance) is not { } ship)
            return;
        Taken.Add(__instance, __state);
        int number = GridHelper.GetGridId(ship.Data);
        WorldStore.Went(server, number, __state);
        Log.Write($"Undo: {Say(__state)} went with blocks of ship {number}");
    }

    private static void AfterBlocksCame(AddRemoveBlocksBase __instance, UndoRedoResult __result)
    {
        if (__result.State != UndoRedoResultStates.Success || !Taken.TryGetValue(__instance, out TakenDecals? taken) || Sessions.Server is not { } server || _ofBlocks.Ship(__instance) is not { } ship)
            return;
        Taken.Remove(__instance);
        int number = GridHelper.GetGridId(ship.Data);
        WorldStore.Return(server, number, taken);
        Log.Write($"Undo: {Say(taken)} came back with blocks of ship {number}");
    }

    /// <summary>The decals on the blocks of this step, if they are there.</summary>
    private static TakenDecals? Look(AddRemoveBlocksBase step)
    {
        if (Sessions.Server is not { } server || WorldStore.Now(server) is not { } world || _ofBlocks.Ship(step) is not { } ship)
            return null;
        _ofBlocks.Tie(step, world);     // also if there are no decals any more: it must forget the old ones
        int number = GridHelper.GetGridId(ship.Data);
        List<SavedDecal> on = world.Decals.Where(d => d.Grid == number).ToList();
        if (number < 0 || on.Count == 0)
            return null;
        EntityReferenceCollection references = _ofBlocks.References(step);
        var cells = new HashSet<Cell>();
        foreach (EntityToken token in (List<EntityToken>)_blocks!.GetValue(step)!)
            if (references.TryGetEntity(token)?.TryGet<CubeBlockComponent>() is { } block)
            {
                Vector3I first = block.GetFirstOccupiedCell();
                cells.Add(new(first.X, first.Y, first.Z));
            }
        return TakenDecals.Of(on, cells, world.Pictures);
    }

    private static string Say(TakenDecals taken) => $"{taken.Whole.Count} decal(s){(taken.Parts.Count > 0 ? $" and parts of {taken.Parts.Count}" : "")}";

    // ---- Whole ships

    private static void AfterNotingShip(AddRemoveGridBase __instance)
    {
        if (__instance is not AddGridAction)
            BeforeShipGoes(__instance);
    }

    private static void BeforeShipGoes(AddRemoveGridBase __instance)
    {
        try
        {
            if (Sessions.Server is { } server && WorldStore.Now(server) is { } world && _ofShip.Ship(__instance) != null)
                _ofShip.Tie(__instance, world);
        }
        catch (Exception ex) { Log.Write($"Undo: decals of this ship could not be noted: {ex}"); }      // the game goes on
    }
}
