using System.Runtime.CompilerServices;
using Keen.Game2.Simulation.GameSystems.GridId;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Components;
using Keen.VRage.DCS.ObjectBuilders;
using Keen.VRage.Library.Mathematics;
using SE2Core;
using SE2DecalStudio.Content;

namespace SE2DecalStudio.Game;

/// <summary>
/// Decals of ships that become a part of another one, and of parts of ships. To add a ship to another one, the game takes the ship's own builder out of the bundle and turns and
/// shifts those of its blocks, in place. For a dragged row or its symmetry it does so for each copy, with a new clone of the bundle, and puts all of them into one
/// bundle. So the decals are noted when the ship's builder goes, together with the builders of the blocks under them, and follow these: what became
/// of one block says how the whole copy was moved, and a decal only comes along with a block that was moved the same way.
/// </summary>
internal static partial class Blueprints
{
    /// <summary>Decals whose ship is not in the bundle any more, while its blocks still are, or are on their way into another one.</summary>
    /// <param name="blocks">Those under them.</param>
    /// <param name="beside">See <see cref="SavedDecal.Beside"/>.</param>
    private sealed class Loose(ShipDecals decals, Dictionary<Cell, EntityObjectBuilder> blocks, Dictionary<Cell, EntityObjectBuilder> beside)
    {
        private readonly List<(Cell Cell, EntityObjectBuilder Block, RelativeTransform Was)> _blocks = blocks.Select(b => (b.Key, b.Value, PlaceOf(b.Value))).ToList();
        private readonly List<(Cell Cell, EntityObjectBuilder Block, RelativeTransform Was)> _beside = beside.Select(b => (b.Key, b.Value, PlaceOf(b.Value))).ToList();

        public EntityObjectBuilder Anchor => _blocks[0].Block;
        /// <summary>Null until the game has moved the blocks.</summary>
        public ShipDecals? Moved { get; private set; }

        public void Move()
        {
            if (Moved != null)
                return;
            RelativeTransform was = _blocks[0].Was, now = PlaceOf(Anchor);
            if (Shift.Of(Plain(was.Position), Plain(was.Orientation), Plain(now.Position), Plain(now.Orientation)) is not { } shift)
            {
                Log.Write($"Blueprint: {decals.Decals.Count} decal(s) stay behind, their blocks were moved in an unknown way: {was} to {now}");
                Moved = ShipDecals.Of([], decals.Pictures);
                return;
            }
            var cells = new Dictionary<Cell, Cell>();
            foreach (var (cell, block, before) in _blocks.Concat(_beside))
                if (shift.Moves(Plain(before.Position), Plain(PlaceOf(block).Position)) && CellOf(block) is { } at)
                    cells.Add(cell, at);
            List<SavedDecal> moved = decals.Decals.Select(d => d.Moved(shift, cells)).OfType<SavedDecal>().ToList();
            if (moved.Count < decals.Decals.Count)
                Log.Write($"Blueprint: {decals.Decals.Count - moved.Count} of {decals.Decals.Count} decal(s) stay behind, none of their blocks is known");
            Moved = new ShipDecals(moved, decals.Pictures);
        }

        /// <summary>Which blocks came with them, by where they are now.</summary>
        public Dictionary<Cell, string> Kinds()
        {
            var kinds = new Dictionary<Cell, string>();
            foreach (var (_, block, _) in _blocks)
                if (CellOf(block) is { } cell && KindOf(block, cell) is { } kind)
                    kinds[cell] = kind;
            return kinds;
        }

        private static System.Numerics.Vector3 Plain(Vector3 v) => new(v.X, v.Y, v.Z);
        private static System.Numerics.Quaternion Plain(Quaternion q) => new(q.X, q.Y, q.Z, q.W);

        private static RelativeTransform PlaceOf(EntityObjectBuilder block) => block.OB<ChildTransformComponent, ChildTransformComponentObjectBuilder>().Transform;
    }

    /// <summary>Weak: gone with the bundle.</summary>
    private static readonly ConditionalWeakTable<EntityBundle, List<Loose>> LooseIn = [];

    public static void DeclareMerging(Feature f)
    {
        f.Prefix(typeof(EntityBundle), nameof(EntityBundle.Remove), typeof(Blueprints), nameof(BeforeRemoving), args: [typeof(EntityObjectBuilder)]);
        f.Postfix(typeof(EntityBundle), nameof(EntityBundle.Add), typeof(Blueprints), nameof(AfterAdding), args: [typeof(EntityBundle)]);
        f.Postfix(typeof(GridSerializationExtensions), nameof(GridSerializationExtensions.AddGridPastingData), typeof(Blueprints), nameof(AfterCopyingPart));
    }

    /// <summary>Any thread. The game also takes blocks out this way: nothing is tied to them.</summary>
    private static void BeforeRemoving(EntityBundle __instance, EntityObjectBuilder eob)
    {
        if (eob == null || !Tied.TryGetValue(eob, out ShipDecals? decals) || decals.Decals.Count == 0)
            return;
        try
        {
            HashSet<Cell> under = MovedDecals.CellsUnder(decals.Decals);
            Dictionary<Cell, EntityObjectBuilder> blocks = BlocksAt(eob, under);
            if (blocks.Count == 0)
                return;
            if (decals.Decals.Any(d => d.Beside == null))
            {
                List<(Cell, System.Numerics.Vector3, System.Numerics.Vector3)> ship = PlacesOf(eob);
                decals = decals with { Decals = [.. decals.Decals.Select(d => d.KnowBeside(ship))] };
            }
            LooseIn.GetOrCreateValue(__instance).Add(new Loose(decals, blocks, BlocksAt(eob, MovedDecals.CellsBeside(decals.Decals).Where(c => !under.Contains(c)).ToHashSet())));
        }
        catch (Exception ex) { Log.Write($"Blueprint: {decals.Decals.Count} decal(s) stay behind: {ex}"); }     // the ship is placed all the same
    }

    /// <summary>For each block of a ship by which cell it is known and between which corners it lies, in metres.</summary>
    private static List<(Cell, System.Numerics.Vector3, System.Numerics.Vector3)> PlacesOf(EntityObjectBuilder ship)
    {
        var places = new List<(Cell, System.Numerics.Vector3, System.Numerics.Vector3)>();
        foreach (EntityObjectBuilder part in ship.TryGetDirectChilds())
        {
            if (part.Definition.TryGetDefinition<CubeBlockComponent, CubeBlockDefinition>() is not { } block || part.TryGetOB<ChildTransformComponent, ChildTransformComponentObjectBuilder>() is not { } place)
                continue;
            var groups = block.GetTransformedOccupiedCellGroups(place.Transform);
            (Vector3I first, Vector3I min, Vector3I max) = (groups[0].Min, groups[0].Min, groups[0].Max);
            foreach (BoundingBoxI group in groups)
                (min, max) = (Vector3I.Min(min, group.Min), Vector3I.Max(max, group.Max));
            BoundingBox at = CubeGridCoords.GridToLocal(new BoundingBoxI(min, max));
            places.Add((new(first.X, first.Y, first.Z), new(at.Min.X, at.Min.Y, at.Min.Z), new(at.Max.X, at.Max.Y, at.Max.Z)));
        }
        return places;
    }

    /// <summary>Any thread. By now the game has moved the blocks. They are in the bundle themselves, or have become blocks of its first ship, or will do so in the next bundle.</summary>
    private static void AfterAdding(EntityBundle __instance, EntityBundle bundle)
    {
        if (!LooseIn.TryGetValue(bundle, out List<Loose>? loose))
            return;
        LooseIn.Remove(bundle);
        foreach (Loose copy in loose)
            copy.Move();
        EntityObjectBuilder? ship = __instance.Builders.FirstOrDefault();       // of copies for a new ship nothing is in there but what hangs on them
        HashSet<EntityObjectBuilder> parts = new(ship == null ? [] : [.. ship.TryGetDirectChilds()], ReferenceEqualityComparer.Instance);
        List<ShipDecals> of = loose.Where(l => parts.Contains(l.Anchor)).Select(l => l.Moved!).ToList();
        if (of.Count > 0)
            Tied.AddOrUpdate(ship!, Together([Tied.TryGetValue(ship!, out ShipDecals? first) ? first : new([], new Dictionary<string, byte[]>()), .. of]));
        if (of.Count == loose.Count)
            return;
        List<Loose> others = loose.Where(l => !parts.Contains(l.Anchor)).ToList();
        LooseIn.GetOrCreateValue(__instance).AddRange(others);
        foreach (Loose copy in others)
            Anchored.AddOrUpdate(copy.Anchor, copy);        // onto a hologram the game adds the blocks one by one
    }

    /// <summary>The decals of several copies, in this order. Whole copies only, as many as can be placed at once.</summary>
    internal static ShipDecals Together(IEnumerable<ShipDecals> copies)
    {
        var all = new List<SavedDecal>();
        var pictures = new Dictionary<string, byte[]>();
        int leftOut = 0;
        foreach (ShipDecals copy in copies)
        {
            leftOut += copy.LeftOut;
            if (all.Count > 0 && all.Count + copy.Decals.Count > MovedDecals.MostAtOnce)
            {
                leftOut += copy.Decals.Count;
                continue;
            }
            all.AddRange(copy.Decals);
            foreach (var (id, png) in copy.Pictures)
                pictures[id] = png;
        }
        return new(all, pictures) { LeftOut = leftOut };
    }

    /// <summary>What comes onto ships that are there already, together with these blocks.</summary>
    private static List<(Entity Ship, ShipDecals On)> OntoOthers(GameEntitySerializer.BundleInitArgs bundle)
    {
        if (bundle.EntityParents is not { Count: > 0 } parents || bundle.Bundle is not { } blocks || !LooseIn.TryGetValue(blocks, out List<Loose>? loose))
            return [];
        Dictionary<EntityObjectBuilder, Loose> wanted = new(ReferenceEqualityComparer.Instance);
        foreach (Loose copy in loose.Where(l => l.Moved is { Decals.Count: > 0 }))
            wanted.TryAdd(copy.Anchor, copy);
        var found = new List<(Entity Ship, Loose Copy)>();
        for (int i = 0; i < Math.Min(blocks.Builders.Count, blocks.Entities.Count) && found.Count < wanted.Count; i++)
            if (wanted.TryGetValue(blocks.Builders[i], out Loose? copy) && blocks.Entities[i] is { } block && parents.TryGetValue(block, out Entity? ship))
                found.Add((ship, copy));
        return found.GroupBy(f => f.Ship).Select(g => (g.Key, Together(loose.Where(l => g.Any(f => ReferenceEquals(f.Copy, l))).Select(l => l.Moved!)))).ToList();
    }

    /// <summary>
    /// The server's thread. The last step when a part of a ship is copied. The block belongs to the ship it was copied from. Also called for a whole ship, whose decals come along in
    /// <see cref="AfterCopying"/>.
    /// </summary>
    private static void AfterCopyingPart(EntityBundle bundle, CubeBlockComponent? pivotBlock)
    {
        if (_living != null || pivotBlock?.Grid is not { } from || bundle.Builders is not [{ } part, ..] || Sessions.Server is not { } server)
            return;
        int number = GridHelper.GetGridId(from.Entity.Data);
        if (number < 0 || Known(server) is not { } world)
            return;
        int on = Tie(part, world, number, true).Decals.Count;
        if (on > 0)
            Log.Write($"Blueprint: copied {on} decal(s) with a part of ship {number}");
    }
}
