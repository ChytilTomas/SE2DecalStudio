using System.Diagnostics;
using Keen.Game2.Client.WorldObjects.CubeGrids;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Utils;
using SE2Core;

namespace SE2DecalStudio.Game;

/// <summary>
/// Phase 2 test evidence: says how far, how fast and around which axes a decorated grid moved, and
/// whether that grid still has the render parent its decals were attached to. It cannot see the decals
/// themselves: whether they sit right on the hull is judged by eye. Only reads; moves nothing.
/// </summary>
internal static class MotionLog
{
    private const int SampleTicks = 10, StillSamples = 6;
    private const double ReportSeconds = 10;

    private sealed class Track
    {
        public WorldTransform Last;
        public long LastTime, Started;
        public double Moved, Peak;
        public Vector3 Turned;      // degrees around the grid's own axes, summed regardless of direction
        public int Still;
        public bool Moving;
    }

    private static readonly Dictionary<Entity, Track> Tracks = new(ReferenceEqualityComparer.Instance);
    private static int _tick;

    public static void Reset() => Tracks.Clear();

    /// <summary>True on every tenth call: sampling each frame is not needed.</summary>
    public static bool Due() => ++_tick % SampleTicks == 0;

    /// <param name="decals">Grid and render parent of every live decal.</param>
    public static void Sample(IEnumerable<(Entity Grid, RenderId Root)> decals)
    {
        var grids = decals.GroupBy(d => d.Grid, d => d.Root, ReferenceEqualityComparer.Instance as IEqualityComparer<Entity>).ToList();
        foreach (Entity gone in Tracks.Keys.Where(g => !grids.Any(x => ReferenceEquals(x.Key, g))).ToList())
            Tracks.Remove(gone);

        long now = Stopwatch.GetTimestamp();
        foreach (var grid in grids)
        {
            WorldTransform world = grid.Key.Data.GetWorldTransform();
            if (!Tracks.TryGetValue(grid.Key, out Track? track))
            {
                Tracks.Add(grid.Key, new Track { Last = world, LastTime = now });
                continue;
            }

            double seconds = Stopwatch.GetElapsedTime(track.LastTime, now).TotalSeconds;
            double step = (world.Position - track.Last.Position).Length();
            Vector3 turn = Turn(track.Last, world);
            track.Last = world;
            track.LastTime = now;

            bool moves = step > 0.02 || turn.Length() > 0.2f;
            if (moves && !track.Moving)
            {
                (track.Moving, track.Started, track.Moved, track.Peak, track.Turned) = (true, now, 0, 0, Vector3.Zero);
                Log.Write($"Motion: grid {grid.Key.DEntity} with {grid.Count()} decal(s) started moving.");
            }
            if (!track.Moving)
                continue;
            track.Moved += step;
            track.Peak = Math.Max(track.Peak, seconds > 0 ? step / seconds : 0);
            track.Turned += new Vector3(MathF.Abs(turn.X), MathF.Abs(turn.Y), MathF.Abs(turn.Z));
            track.Still = moves ? 0 : track.Still + 1;

            bool stopped = track.Still >= StillSamples;
            if (!stopped && Stopwatch.GetElapsedTime(track.Started, now).TotalSeconds < ReportSeconds)
                continue;
            RenderId? parent = grid.Key.TryGet<GridRenderComponent>()?.RenderRootEntity.Id;
            int detached = grid.Count(root => !root.Equals(parent));
            Log.Write($"Motion: grid {grid.Key.DEntity} {(stopped ? "stopped" : "still moving")} | moved {track.Moved:0.0} m, "
                      + $"peak {track.Peak:0.0} m/s, turned X {track.Turned.X:0} Y {track.Turned.Y:0} Z {track.Turned.Z:0} deg | "
                      + $"{grid.Count()} decal(s), {(detached == 0 ? "all still on the grid's render parent" : $"{detached} DETACHED")}");
            (track.Moving, track.Still) = (!stopped, 0);
            (track.Started, track.Moved, track.Peak, track.Turned) = (now, 0, 0, Vector3.Zero);
        }
    }

    /// <summary>Rotation between two samples as degrees around the grid's own axes (good below 90 degrees per sample).</summary>
    private static Vector3 Turn(in WorldTransform from, in WorldTransform to)
    {
        Vector3 sum = Vector3.Zero;
        foreach (Vector3 axis in new[] { Vector3.Right, Vector3.Up, Vector3.Backward })
            sum += Vector3.Cross(axis, WorldTransform.TransformDirectionInv(WorldTransform.TransformDirection(axis, to), from));
        sum *= 0.5f;                // axis * sin(angle)
        float sin = sum.Length();
        return sin < 1e-6f ? Vector3.Zero : sum * (MathF.Asin(MathF.Min(sin, 1f)) / sin * 180f / MathF.PI);
    }
}
