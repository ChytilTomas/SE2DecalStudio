using System.Collections.Concurrent;
using System.Diagnostics;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Mathematics;
using SE2Core;
using SE2DecalStudio.Content;

namespace SE2DecalStudio.Game;

/// <summary>
/// Blocks that came later. The renderer paints a decal on everything in its box: when a ship with decals is placed onto another one, or a block is built beside a decal, that would also be
/// on the new blocks. So these are looked for, and where they can be seen through the box they are cut out of the picture, as screens and lamps are, or the box is made shallow there if the same
/// part of the picture is on the decal's own surface as well, see <see cref="DepthSearch"/>. What was there when the decal was placed
/// stays as it was shown then. Nothing of this is saved but the list of those: when a new block goes again, the decal is whole again.
/// </summary>
internal static partial class TestDecal
{
    /// <summary>A decal that has to be looked at.</summary>
    private sealed class Look(PlacedDecal decal)
    {
        public readonly PlacedDecal Decal = decal;
        /// <summary>Those that are not shown before that is done.</summary>
        public readonly HashSet<Patch> Held = [];
        public long First = Stopwatch.GetTimestamp();
        public long From;           // not before: the game needs a moment until rays find a new block
        public bool Again;          // the second time, to be sure
        public bool Later;          // something changed while it was looked at
        public bool Known;          // it is as good as cut already
        public int Next, Looks, Cut, Slices, Left;
        public double Took;
        public DepthSearch? Search;
    }

    /// <summary>What happened to the blocks of a ship. Told by the game while its own work runs, on any thread.</summary>
    private sealed record Rebuilt(Entity Grid, (Entity Block, Vector3I Cell, BoundingBoxI Cells)[] Added, (Entity Block, Vector3I Cell)[] Removed);

    private static readonly List<Look> Looking = [];
    private static readonly ConcurrentQueue<Rebuilt> Changes = new();
    private static readonly CubeGridComponent.BlocksChangedSignal.ExternalApi BlocksChanged = OnBlocksChanged;
    private const double LookTime = 2.5, HeldTime = 5, LoadingTime = 100;       // milliseconds of each tick; the second while something is not shown because of it
    private const double MostDelay = 1;             // seconds that one change after the other can put it off
    private const double MostHeld = 6;              // seconds: rather too much of a decal than none
    private const float Faint = 0.1f;                // the cosine from which on a decal can be seen on a surface; the renderer fades it to nothing at 0
    private static bool _lookFailed;
    private static readonly List<Crossing> Line = [];

    /// <summary>What was cut out of a decal for new blocks, for when it is made anew: after welding, undo, or when its order changes. Without it, it would be gone for a moment each time.</summary>
    private sealed record Cutouts(int Grid, float[] At, SavedPatch[]? Boxes, Dictionary<int, (ClearArea Area, ClearArea? Gone, Slice[] Slices)> Areas)
    {
        public bool Fit(SavedDecal decal) => decal.Grid == Grid && ReferenceEquals(decal.Position, At) && ReferenceEquals(decal.Patches, Boxes);
    }
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<object, Cutouts> KnownCutouts = [];

    private static void Remember(PlacedDecal decal)
    {
        SavedDecal record = decal.Record;
        var areas = new Dictionary<int, (ClearArea, ClearArea?, Slice[])>();
        foreach (Patch patch in decal.OnHull)
            if (decal.Coverage.OthersIn(patch.Index) is var (area, gone))
                areas[patch.Index] = (area, gone, [.. patch.Slices.Select(s => s.Slice!)]);
        KnownCutouts.AddOrUpdate(record.Mark, new(record.Grid, record.Position, record.Patches, areas));
    }

    /// <summary>The first decal on a ship was added, or the last one went.</summary>
    private static void Listen(Entity owner, bool on)
    {
        if (owner.TryGet<CubeGridComponent>() == null)
            return;
        if (on)
            CubeGridComponent.BlocksChangedSignal.Subscribe(owner, BlocksChanged);
        else
            CubeGridComponent.BlocksChangedSignal.Unsubscribe(owner, BlocksChanged);
    }

    private static void OnBlocksChanged(Entity grid, CubeGridComponent.BlocksChangedArgs blocks)
    {
        try
        {
            Changes.Enqueue(new(grid, [.. blocks.AddedBlocks.Select(b => (b.Entity, b.GetFirstOccupiedCell(), b.AABB))], [.. blocks.RemovedBlocks.Select(b => (b.Entity, b.GetFirstOccupiedCell()))]));
        }
        catch (Exception ex) { LookFailed(ex); }        // must not throw into the game
    }

    private static void LookFailed(Exception ex)
    {
        if (!_lookFailed)
            Log.Write($"Beside: unexpected error, decals may show on blocks that were built beside them: {ex}");
        _lookFailed = true;
    }

    private static BoxReach ReachOf(in RelativeTransform box, Vector3 size) => new(Plain(box.Position), Plain(Placement.Right(box)), Plain(Placement.Up(box)), Plain(size));
    private static System.Numerics.Vector3 Plain(Vector3 v) => new(v.X, v.Y, v.Z);

    /// <summary>Where a block is in a box, see <see cref="BoxReach.Reach"/>.</summary>
    private static (float X1, float Y1, float X2, float Y2)? ReachIn(in BoxReach box, BoundingBoxI cells)
    {
        BoundingBox at = CubeGridCoords.GridToLocal(cells);
        return box.Reach(Plain(at.Min), Plain(at.Max));
    }

    /// <summary>Every block that reaches into one of these boxes.</summary>
    private static List<CubeBlockComponent> BlocksIn(CubeGridComponent grid, IReadOnlyList<BoxReach> boxes)
    {
        var found = new List<CubeBlockComponent>();
        if (boxes.Count == 0)
            return found;
        using var near = grid.CubeBlockStorage.EnumerateBlocks(Around(boxes));
        for (int i = 0; i < near.Blocks.Count; i++)
            if (near.Blocks[i] is { } block && boxes.Any(b => ReachIn(b, block.AABB) != null))
                found.Add(block);
        return found;
    }

    /// <summary>The cells around at least one box.</summary>
    private static BoundingBoxI Around(IReadOnlyList<BoxReach> boxes)
    {
        var (min, max) = boxes[0].Bounds;
        foreach (BoxReach box in boxes)
        {
            var (from, to) = box.Bounds;
            (min, max) = (System.Numerics.Vector3.Min(min, from), System.Numerics.Vector3.Max(max, to));
        }
        return CubeGridCoords.LocalToGrid(new BoundingBox(new Vector3(min.X, min.Y, min.Z), new Vector3(max.X, max.Y, max.Z)));
    }

    private static bool Meet(in BoundingBoxI a, in BoundingBoxI b) =>
        a.Min.X <= b.Max.X && a.Max.X >= b.Min.X && a.Min.Y <= b.Max.Y && a.Max.Y >= b.Min.Y && a.Min.Z <= b.Max.Z && a.Max.Z >= b.Min.Z;

    /// <summary>The cells of the blocks that are in the boxes of a decal and carry no part of it.</summary>
    /// <param name="later">Not these: they came later than the decal that is changed.</param>
    private static int[][] BesideOf(Entity grid, IReadOnlyList<BoxReach> boxes, CoverageMap<Entity> coverage, HashSet<Entity>? later = null)
    {
        try
        {
            HashSet<Entity> own = OwnOf(coverage);
            return [.. BlocksIn(grid.Get<CubeGridComponent>(), boxes).Where(b => !own.Contains(b.Entity) && later?.Contains(b.Entity) != true).Take(SavedDecal.MaxBeside).Select(b => b.GetFirstOccupiedCell()).Select(c => new[] { c.X, c.Y, c.Z })];
        }
        catch (Exception ex)
        {
            LookFailed(ex);
            return [];
        }
    }

    private static HashSet<Entity> OwnOf(CoverageMap<Entity> coverage) =>
        new(coverage.AllBlocks.OfType<Entity>().Select(b => MovingParts.BlockOf(b) ?? b), ReferenceEqualityComparer.Instance);

    /// <summary>A saved decal is back or has come with a ship: finds what is new to it.</summary>
    private static void FindOthers(PlacedDecal decal)
    {
        try
        {
            if (decal.Record.Beside is not { } beside)
            {
                decal.Beside = BesideOf(decal.Grid, [.. decal.OnHull.Select(p => ReachOf(p.Local, p.Size))], decal.Coverage);
                return;
            }
            HashSet<Entity> own = OwnOf(decal.Coverage);
            HashSet<Vector3I> known = beside.Select(c => new Vector3I(c[0], c[1], c[2])).ToHashSet();
            BoxReach[] boxes = [.. decal.OnHull.Select(p => ReachOf(p.Local, p.Size))];
            if (boxes.Length == 0)
                return;
            decal.Others.UnionWith(BlocksIn(decal.Grid.Get<CubeGridComponent>(), boxes).Where(b => !own.Contains(b.Entity) && !known.Contains(b.GetFirstOccupiedCell())).Select(b => b.Entity));
            if (decal.Others.Count == 0)
                return;
            Look look = LookAt(decal, 0.3);
            if (KnownCutouts.TryGetValue(decal.Record.Mark, out Cutouts? cut) && cut.Fit(decal.Record))
            {
                look.Known = true;
                foreach (Patch patch in decal.OnHull)
                    if (cut.Areas.TryGetValue(patch.Index, out var known1) && known1.Slices.Length <= patch.Spares.Count)
                    {
                        SetSlices(patch, known1.Slices);
                        decal.Coverage.SetOthers(patch.Index, known1.Area, known1.Gone);
                    }
            }
        }
        catch (Exception ex) { LookFailed(ex); }
    }

    private static Look LookAt(PlacedDecal decal, double after, bool again = false)
    {
        Look? look = Looking.Find(l => ReferenceEquals(l.Decal, decal));
        if (look == null)
            Looking.Add(look = new Look(decal));
        // Whoever builds there all the time would never let it come to an end.
        if (look.Search != null || look.Next > 0)
        {
            look.Later = true;
            return look;
        }
        long now = Stopwatch.GetTimestamp();
        if (look.Again)
            look.First = now;
        long from = now + (long)(after * Stopwatch.Frequency);
        // Whoever builds there all the time must not put it off for ever.
        look.From = again ? from : Math.Min(from, look.First + (long)(MostDelay * Stopwatch.Frequency));
        (look.Again, look.Next, look.Search, look.Looks, look.Cut, look.Slices, look.Left, look.Took) = (again, 0, null, 0, 0, 0, 0, 0);
        return look;
    }

    /// <summary>Whether a patch waits to be looked at first. Then nothing else has to show it.</summary>
    private static bool Hold(PlacedDecal decal, Patch patch)
    {
        if (decal.Others.Count == 0 || patch.Part != null || patch.Bare || Looking.Find(l => ReferenceEquals(l.Decal, decal)) is not { Known: false } look || PlacesIn(decal, patch).Count == 0)
            return false;
        look.Held.Add(patch);
        return patch.Held = true;
    }

    private static void OthersNext()
    {
        while (Changes.TryDequeue(out Rebuilt? change))
            try { Take(change); }
            catch (Exception ex) { LookFailed(ex); }
        long now = Stopwatch.GetTimestamp();
        foreach (Look late in Looking)
            if (late.Held.Count > 0 && Stopwatch.GetElapsedTime(late.First, now).TotalSeconds > MostHeld)
                Release(late);
        double most = LoadingScreen.On ? LoadingTime : Looking.Exists(l => l.Held.Count > 0) ? HeldTime : LookTime;
        while (Looking.Find(l => l.From <= now || l.Decal.Destroyed) is { } look)
        {
            bool done = true;
            try { done = look.Decal.Destroyed || Work(look, () => Stopwatch.GetElapsedTime(now).TotalMilliseconds > most); }
            catch (Exception ex)
            {
                LookFailed(ex);
                Release(look);
            }
            if (!done)
                break;
            Looking.Remove(look);
            if (!look.Decal.Destroyed)
                Remember(look.Decal);
            if (!look.Decal.Destroyed && look.Later)
                LookAt(look.Decal, 0.3);
            else if (!look.Decal.Destroyed && !look.Again && look.Looks > 0 && !_lookFailed)
                LookAt(look.Decal, 2, true);
            if (Stopwatch.GetElapsedTime(now).TotalMilliseconds > most)
                break;
        }
    }

    private static void Take(Rebuilt change)
    {
        foreach (PlacedDecal decal in Ledger.Decals)
        {
            if (!ReferenceEquals(decal.Grid, change.Grid))
                continue;
            bool other = false;
            BoxReach[] boxes = [.. decal.OnHull.Select(p => ReachOf(p.Local, p.Size))];
            if (boxes.Length == 0)
                continue;
            BoundingBoxI around = Around(boxes);
            foreach (var (block, cell) in change.Removed)
            {
                other |= decal.Others.Remove(block);
                // What is built there next is another one.
                if (decal.Record.Beside is { } beside && Array.FindIndex(beside, c => c[0] == cell.X && c[1] == cell.Y && c[2] == cell.Z) is >= 0 and var at)
                {
                    decal.Beside = [.. beside.Where((_, i) => i != at)];
                    other |= decal.Others.Count > 0;        // it may have been in front of one
                    WorldStore.Changed();
                }
            }
            HashSet<Entity>? own = null;
            foreach (var (block, cell, cells) in change.Added)
            {
                if (!Meet(around, cells) || !boxes.Any(b => ReachIn(b, cells) != null) || (own ??= OwnOf(decal.Coverage)).Contains(block))
                    continue;
                // One of its own ship that is built only now, in survival: the decal was made with it.
                if (decal.Record.Beside?.Any(c => c[0] == cell.X && c[1] == cell.Y && c[2] == cell.Z) != true)
                    other |= decal.Others.Add(block);
            }
            if (other)
                LookAt(decal, 0.3);
        }
    }

    /// <summary>In fractions of the picture, where the new blocks can be.</summary>
    private static List<(float, float, float, float)> PlacesIn(PlacedDecal decal, Patch patch)
    {
        var places = new List<(float, float, float, float)>();
        BoxReach box = ReachOf(patch.Local, patch.Size);
        foreach (Entity other in decal.Others)
        {
            if (other.TryGet<CubeBlockComponent>() is not { } block || ReachIn(box, block.AABB) is not var (x1, y1, x2, y2))
                continue;
            if (patch.Skew is not { } skew)
            {
                places.Add((x1, y1, x2, y2));
                continue;
            }
            System.Numerics.Vector2 a = skew.ToPicture(new(x1, y1)), b = skew.ToPicture(new(x2, y1)), c = skew.ToPicture(new(x1, y2)), d = skew.ToPicture(new(x2, y2));
            places.Add((MathF.Min(MathF.Min(a.X, b.X), MathF.Min(c.X, d.X)), MathF.Min(MathF.Min(a.Y, b.Y), MathF.Min(c.Y, d.Y)), MathF.Max(MathF.Max(a.X, b.X), MathF.Max(c.X, d.X)), MathF.Max(MathF.Max(a.Y, b.Y), MathF.Max(c.Y, d.Y))));
        }
        return places;
    }

    /// <returns>Whether all patches were looked at.</returns>
    private static bool Work(Look look, Func<bool> pause)
    {
        PlacedDecal decal = look.Decal;
        long started = Stopwatch.GetTimestamp();
        for (; look.Next < decal.Patches.Count; look.Next++, look.Search = null)
        {
            Patch patch = decal.Patches[look.Next];
            if (patch.Destroyed || patch.Part != null || patch.Bare)
                continue;
            if (look.Search == null && PlacesIn(decal, patch) is { Count: > 0 } places)
            {
                int slices = patch.Spares.Count + patch.Slices.Count + patch.Leaving.Count;
                look.Search = new DepthSearch(decal.Coverage.FineIn(patch.Index, MathF.Max(patch.Size.X, patch.Size.Y)), places, decal.Coverage.Shown(patch.Index, patch.Masked), patch.Size.Z, slices,
                    DepthSearch.Overlap(decal.Coverage.FineIn(patch.Index, MathF.Max(patch.Size.X, patch.Size.Y)), Math.Max(decal.Asset.Width, decal.Asset.Height)), (x, y) => Judge(decal, patch, slices > 0, x, y));
            }
            if (look.Search?.Work(pause) == false)
            {
                look.Took += Stopwatch.GetElapsedTime(started).TotalMilliseconds;
                return false;
            }
            look.Looks += look.Search?.Looks ?? 0;
            look.Slices += look.Search?.Slices.Count ?? 0;
            look.Left += look.Search?.Left ?? 0;
            if (SetSlices(patch, look.Search?.Slices ?? []) | decal.Coverage.SetOthers(patch.Index, look.Search?.Area, look.Search?.Gone))
            {
                look.Cut++;
                patch.Held = false;
                QueueCut(decal, patch);
            }
            else if (patch.Held)
                Show(decal, patch);
        }
        look.Took += Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        if (look.Looks > 0 && !look.Again || look.Cut > 0)
            Log.Write($"Beside: decal id={decal.Id} \"{decal.Record.Name}\" has {decal.Others.Count} block(s) in its {decal.OnHull.Count()} box(es) that came later | {look.Cut} surface(s) changed so that it does not show on them, {look.Slices} shallow box(es){(look.Left > 0 ? $", {look.Left} point(s) that none of these was right for" : "")} | {look.Looks} lines in {look.Took:0.0} ms{(look.Again ? " | the second look" : "")}");
        return true;
    }

    private static void Release(Look look)
    {
        foreach (Patch patch in look.Held)
            if (patch is { Held: true, Destroyed: false })
                Show(look.Decal, patch);
        look.Held.Clear();
    }

    /// <summary>One that was held back.</summary>
    private static void Show(PlacedDecal decal, Patch patch)
    {
        patch.Held = false;
        if (NeedsCut(decal, patch))
            QueueCut(decal, patch);
        else if (patch.Waiting)
            Reveal(patch, new Shot(DecalTexture.Get(decal.Asset.Id)));
    }

    private static bool NeedsCut(PlacedDecal decal, Patch patch) =>
        patch.Masked || patch.Skew != null || decal.Coverage.HasClear || decal.Coverage.HasCutsIn(patch.Index) || decal.Coverage.HasOthersIn(patch.Index) || decal.Coverage.IsFadedIn(patch.Index);

    /// <summary>What is in the box at one point of the picture. Looked at from both sides: a ray only finds surfaces that face it, and the renderer paints the others too.</summary>
    private static DepthSearch.Verdict Judge(PlacedDecal decal, Patch patch, bool slices, float x, float y)
    {
        var at = new System.Numerics.Vector2(x, y);
        at = patch.Skew?.ToBox(at) ?? at;
        if (MathF.Abs(at.X) > 0.5f || MathF.Abs(at.Y) > 0.5f)
            return default;
        WorldTransform world = decal.Grid.Data.GetWorldTransform();
        Vector3 start = patch.Local.Position + Placement.Right(patch.Local) * (at.X * patch.Size.X) + Placement.Up(patch.Local) * (at.Y * patch.Size.Y);
        Vector3 inward = patch.Local.Orientation.GetForward();
        Line.Clear();
        Cross(true);
        Cross(false);
        return DepthSearch.Judge(Line, patch.Size.Z, slices);

        void Cross(bool front)
        {
            const float lead = DepthSearch.Lead;
            Vector3 way = WorldTransform.TransformDirection(front ? inward : -inward, world);
            foreach (VisibleSurface.Hit hit in VisibleSurface.CastAll(_session!, WorldTransform.Transform(start + inward * (front ? -lead : patch.Size.Z), world), way, patch.Size.Z + lead))
                if (ReferenceEquals(hit.Grid, decal.Grid))
                    Line.Add(new(front ? hit.Distance - lead : patch.Size.Z - hit.Distance, hit.Block == null || !decal.Others.Contains(hit.Block), front, -Vector3.Dot(hit.Normal, way) < Faint));
        }
    }
}
