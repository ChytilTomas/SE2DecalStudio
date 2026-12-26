using Keen.VRage.Core;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Render.Materials;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Mathematics;
using SE2Core;
using SE2DecalStudio.Content;
using System.Diagnostics;

namespace SE2DecalStudio.Game;

/// <summary>
/// Pieces of decals on moving parts, such as door leaves. Like all others they hang on the render root of the grid, and are told where their part is once per frame,
/// after everything has moved and before the renderer takes the frame. So nothing has to be taken off a part before it goes: the piece only hides until
/// the part is back, for example when a door is repaired.
/// </summary>
internal static partial class TestDecal
{
    /// <summary>A moving part under a decal. All pieces of the decal on it share this.</summary>
    /// <param name="placed">Where the part was in its grid when the decal was placed.</param>
    internal sealed class Follower(Entity block, string id, RelativeTransform placed)
    {
        public readonly Entity Block = block;
        public readonly string Id = id;
        public readonly RelativeTransform Placed = placed;
        /// <summary>Null while the part is not there.</summary>
        public Entity? Entity;
        public DecalFlags Surface = DecalFlags.FloatingObjects;
        public RelativeTransform Pose = placed;
        // For the log.
        public RelativeTransform Rested = placed;
        public long MovedAt;
    }

    private static readonly List<PlacedDecal> Following = [];
    private static readonly Dictionary<Entity, int> PartsWatched = [];      // and how many followers each has
    private static readonly Action<Entity> PartLeaving = OnPartLeaving;
    private const int MostMovesLogged = 100;
    private static int _movesLogged;
    private static bool _followFailed;

    /// <summary>Goes up whenever a piece has moved, come or gone.</summary>
    public static int PartMoves { get; private set; }

    /// <summary>Blocks whose moving parts have a decal, as long as these are there.</summary>
    public static IEnumerable<Entity> BlocksWithParts => Following.Count == 0 ? [] : Following.SelectMany(d => d.Parts).Where(f => f.Entity != null).Select(f => f.Block).Distinct();

    private static void Meet(Follower follower, MovingParts.Part part)
    {
        (follower.Entity, follower.Surface, follower.Pose) = (part.Entity, part.Surface, part.Entity.Data.GetRelativeTransform());
        follower.Rested = follower.Pose;
        if (!PartsWatched.TryAdd(part.Entity, 1))
            PartsWatched[part.Entity]++;
        else
            _session!.OnBeforeEntityRemovedFromScene.Add(part.Entity, PartLeaving);
    }

    private static void Leave(Follower follower)
    {
        if (follower.Entity is not { } part)
            return;
        follower.Entity = null;
        if (!PartsWatched.TryGetValue(part, out int uses))
            return;
        if (uses > 1)
        {
            PartsWatched[part] = uses - 1;
            return;
        }
        PartsWatched.Remove(part);
        _session!.OnBeforeEntityRemovedFromScene.Remove(part, PartLeaving);
    }

    /// <summary>Once per frame, when all blocks are where they will be drawn.</summary>
    public static void FollowParts()
    {
        try
        {
            foreach (PlacedDecal decal in Following)
                foreach (Follower follower in decal.Parts)
                {
                    if (follower.Entity is not { } part)
                        continue;
                    RelativeTransform pose = part.Data.GetRelativeTransform();
                    if (pose.Position.Equals(follower.Pose.Position) && pose.Orientation.Equals(follower.Pose.Orientation))
                        continue;
                    follower.Pose = pose;
                    follower.MovedAt = Stopwatch.GetTimestamp();
                    PartMoves++;
                    foreach (Patch patch in decal.Patches)
                        if (ReferenceEquals(patch.Part, follower) && !patch.Destroyed && !patch.Lent)
                            patch.Render.UpdateTransform(patch.ShownAt);
                }
        }
        catch (Exception ex)
        {
            if (!_followFailed)
                Log.Write($"Parts: unexpected error, decals may stay behind on moving parts: {ex}");
            _followFailed = true;
        }
    }

    /// <summary>Every half a second: parts that have come (back), and for the log how far others went.</summary>
    private static void FindParts()
    {
        foreach (PlacedDecal decal in Following)
            foreach (Follower follower in decal.Parts)
                try { Find(decal, follower); }
                catch (Exception ex)
                {
                    if (!_followFailed)
                        Log.Write($"Parts: unexpected error, decals may be missing on moving parts: {ex}");
                    _followFailed = true;
                }
    }

    private static void Find(PlacedDecal decal, Follower follower)
    {
        if (follower.MovedAt != 0 && Stopwatch.GetElapsedTime(follower.MovedAt).TotalSeconds > 0.5)
        {
            if (_movesLogged++ < MostMovesLogged)
                Log.Write($"Parts: decal id={decal.Id} went with its part of {VisibleSurface.NameOf(follower.Block)}, {Vector3.Distance(follower.Rested.Position, follower.Pose.Position):0.00} m and {Turned(follower.Rested, follower.Pose):0} deg"
                          + (_movesLogged == MostMovesLogged ? " | not logged any more" : ""));
            (follower.Rested, follower.MovedAt) = (follower.Pose, 0);
        }
        if (follower.Entity != null || !decal.Patches.Any(p => ReferenceEquals(p.Part, follower) && !p.Destroyed))
            return;
        if (MovingParts.Of(_session!, follower.Block)?.Parts.FirstOrDefault(p => p.Id == follower.Id) is not { } part)
            return;
        Meet(follower, part);
        PartMoves++;
        foreach (Patch patch in decal.Patches)
            if (ReferenceEquals(patch.Part, follower) && !patch.Destroyed && !patch.Lent)
                Dress(patch);
        Log.Write($"Parts: the part {part.Entity.GetComposition()?.DebugNameShort} under decal id={decal.Id} is there, its piece shows.");
    }

    private static float Turned(in RelativeTransform a, in RelativeTransform b) =>
        2f * MathF.Acos(MathF.Min(MathF.Abs(Quaternion.Dot(a.Orientation, b.Orientation)), 1f)) * 180f / MathF.PI;

    /// <summary>The game is about to take a part out of the scene, alone or with its block. Must not throw into the game.</summary>
    private static void OnPartLeaving(Entity part)
    {
        try
        {
            PartsWatched.Remove(part);      // the game has already dropped the subscription
            PartMoves++;
            foreach (PlacedDecal decal in Following)
                foreach (Follower follower in decal.Parts)
                {
                    if (!ReferenceEquals(follower.Entity, part))
                        continue;
                    follower.Entity = null;
                    List<Patch> pieces = decal.Patches.Where(p => ReferenceEquals(p.Part, follower) && !p.Destroyed).ToList();
                    foreach (Patch patch in pieces.Where(p => !p.Lent))
                        patch.Render.SetSize(Unseen);
                    if (pieces.Count > 0)       // else its block is gone
                        Log.Write($"Parts: a moving part of {VisibleSurface.NameOf(follower.Block)} is gone, the piece of decal id={decal.Id} on it is hidden.");
                }
        }
        catch (Exception ex) { Log.Write($"Parts: unexpected error: {ex}"); }
    }

    /// <summary>Where the decal was aimed at, moved along if its middle is on a part that has moved since.</summary>
    public static (System.Numerics.Vector3 Position, System.Numerics.Vector3 Normal, System.Numerics.Vector3 Top) AimedAt(PlacedDecal decal)
    {
        var (position, normal, top) = decal.Record.AimedAt();
        int middle = decal.Coverage.PatchAt(0f, 0f);
        if (decal.Patches.FirstOrDefault(p => p.Index == middle)?.Part is not { } follower || follower.Pose.Equals(follower.Placed, 0.0001f))
            return (position, normal, top);
        RelativeTransform way = follower.Pose * RelativeTransform.Inverse(follower.Placed);
        return (ToNumerics(RelativeTransform.Transform(From(position), way)), Direction(normal), Direction(top));

        System.Numerics.Vector3 Direction(System.Numerics.Vector3 v) => System.Numerics.Vector3.Normalize(ToNumerics(RelativeTransform.TransformDirection(From(v), way)));
        static Vector3 From(System.Numerics.Vector3 v) => new(v.X, v.Y, v.Z);
        static System.Numerics.Vector3 ToNumerics(Vector3 v) => new(v.X, v.Y, v.Z);
    }
}
