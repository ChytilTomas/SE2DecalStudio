using System.Diagnostics;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Models;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.Core.Model;
using Keen.VRage.Core.Render.Materials;
using Keen.VRage.Core.Render.Materials.Templates;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Memory;
using Keen.VRage.Library.Utils;
using Keen.VRage.Physics;
using Keen.VRage.Physics.Colliders;
using Keen.VRage.Physics.Components;
using Keen.VRage.Physics.Queries;
using SE2Core;

namespace SE2DecalStudio.Game;

/// <summary>
/// Finds the screens and lamps under a decal. The renderer paints a decal over everything in its box, also over what glows, so that part has to be cut out of the picture.
/// The visible shape of a block knows the material of each of its triangles; the game uses that for its own bullet holes. Client scene thread only.
/// </summary>
internal sealed class GlowingParts
{
    /// <summary>What is known of a model's materials, by the number that its triangles carry.</summary>
    private sealed record Kinds(bool[] Glows, bool[] Glass, bool Any)
    {
        /// <summary>All its triangles that glow, once they were needed.</summary>
        public TriangleOrQuad[]? Triangles;
    }

    private static readonly Dictionary<ResourceHandle<ModelAsset>, Kinds> Known = [];
    private const int MostRays = 1500;          // for one decal
    private const int QuickRays = 120;          // for one that moves, each time
    private const int QuickFinest = 512;        // made anew each time: four times the memory for 1 cm on 10 m is not worth it
    private const double Trusted = 2;           // seconds
    private const int MostKept = 20000;
    private const float Margin = 0.005f;        // a surface this close above it is the lamp itself

    /// <summary>For each: the box, and the shape in fractions of the picture.</summary>
    public List<(int Box, System.Numerics.Vector2[] Shape)> Shapes { get; } = [];
    private readonly IEnumerator<bool> _work;
    private readonly bool _quick;
    private readonly IReadOnlyList<DecalBox> _boxes;
    private int _rays;

    // Whether a triangle can be seen, from the front of a box that is turned like this and this far out and this deep: while a preview moves over it, that stays the same.
    private static readonly Dictionary<(Entity Surface, int Triangle, int X, int Y, int Z, int Front, int Depth), (bool Seen, long At)> Looked = [];

    public GlowingParts(Session client, Entity grid, IReadOnlyList<DecalBox> boxes, IEnumerable<Entity?> surfaces) : this(client, grid, boxes, surfaces, false) { }

    private GlowingParts(Session client, Entity grid, IReadOnlyList<DecalBox> boxes, IEnumerable<Entity?> surfaces, bool quick) =>
        (_quick, _boxes, _work) = (quick, boxes, Search(client, grid, boxes, surfaces.OfType<Entity>().Distinct().ToArray()).GetEnumerator());

    /// <summary>For a preview that moves: what it does not know yet it takes for something that can be seen.</summary>
    public static GlowingParts Quick(Session client, Entity grid, IReadOnlyList<DecalBox> boxes, IEnumerable<Entity?> surfaces)
    {
        if (Looked.Count > MostKept)
            Looked.Clear();
        return new GlowingParts(client, grid, boxes, surfaces, true);
    }

    /// <summary>For each box what to keep clear, across the box and not the picture, or null. Null: there is nothing at all.</summary>
    public ClearArea?[]? Clear()
    {
        if (Shapes.Count == 0)
            return null;
        var clear = new ClearArea?[_boxes.Count];
        foreach (var (box, shape) in Shapes)
            (clear[box] ??= ClearArea.For(LongerSide(_boxes[box]), QuickFinest)).Add(shape);
        return clear;
    }

    /// <summary>The preview has ended: nothing must hold on to the world.</summary>
    public static void Forget() => Looked.Clear();

    /// <summary>Goes on until it is done, then true, or until it is told to pause.</summary>
    public bool Work(Func<bool> pause)
    {
        while (_work.MoveNext())
            if (pause())
                return false;
        return true;
    }

    /// <summary>Takes these places out of what the decal shows.</summary>
    public void Apply(CoverageMap<Entity> coverage)
    {
        foreach (var (box, shape) in Shapes)
            coverage.KeepClear(box, shape, LongerSide(_boxes[box]));
    }

    private static float LongerSide(DecalBox box) => MathF.Max(box.Size.X, box.Size.Y);

    /// <summary>Whether a triangle of this shape is glass, so that what is behind it can be seen.</summary>
    public static bool IsGlass(Session client, ResourceHandle<ModelAsset> model, IPhysicsCollider shape, SubColliderKey key) =>
        shape is ICompositeCollider triangles && triangles.GetSubColliderOrTriangle(key, out _, out _, out ushort tag)
        && Of(client, model) is { } kinds && tag < kinds.Glass.Length && kinds.Glass[tag];

    private static Kinds Of(Session client, ResourceHandle<ModelAsset> model)
    {
        if (Known.TryGetValue(model, out Kinds? known))
            return known;
        ReadOnlySpan<MaterialDefinition?> materials = client.Get<IColliderProvider>().TryGetPreciseColliderMaterials(model);
        var (glows, glass) = (new bool[materials.Length], new bool[materials.Length]);
        for (int i = 0; i < materials.Length; i++)
        {
            if (materials[i] is not { } material)
                continue;
            glass[i] = material is PBRTransparentMaterialDefinition;
            glows[i] = GlowingMaterial.Is(material.GetType().Name, material.DebugNameShort, (material as PBRMaterialDefinition)?.EmissivityMultiplier);
        }
        known = new Kinds(glows, glass, glows.Contains(true));
        if (known.Any)
        {
            var names = new List<string>();
            for (int i = 0; i < materials.Length; i++)
                if (glows[i])
                    names.Add(materials[i]!.DebugNameShort);
            Log.Write($"Screens and lamps: a block model with {string.Join(", ", names.Distinct())}: decals keep clear of these.");
        }
        Known.Add(model, known);
        return known;
    }

    /// <summary>The model and the visible shape of a block or a moving part.</summary>
    private static (ResourceHandle<ModelAsset> Model, IPhysicsCollider Shape)? ShapeOf(Session client, Entity surface)
    {
        if (MovingParts.BlockOf(surface) is { } block)
            return MovingParts.Of(client, block)?.Parts.FirstOrDefault(p => ReferenceEquals(p.Entity, surface)) is { } part ? (part.Model, part.Shape) : null;
        return surface.TryGet<BlockModelComponent>()?.Definition is { PreciseCollider: { } shape } model ? (model.Model, shape) : null;
    }

    private IEnumerable<bool> Search(Session client, Entity grid, IReadOnlyList<DecalBox> boxes, Entity[] surfaces)
    {
        foreach (Entity surface in surfaces)
        {
            // It can be gone since it was measured.
            if (TestDecal.CellOf(grid, MovingParts.BlockOf(surface) ?? surface).Length == 0 || ShapeOf(client, surface) is not var (model, shape) || shape is not ICompositeCollider triangles || !Of(client, model).Any)
                continue;
            Kinds kinds = Of(client, model);
            if (kinds.Triangles == null)
            {
                // All of a model that glow. Its shape is always the same, so once is enough.
                SubColliderKey[] keys = All(shape);
                yield return true;
                var found = new List<TriangleOrQuad>();
                for (int i = 0; i < keys.Length; i++)
                {
                    if (triangles.GetSubColliderOrTriangle(keys[i], out _, out TriangleOrQuad t, out ushort tag) && tag < kinds.Glows.Length && kinds.Glows[tag])
                        found.Add(t);
                    if (i % 512 == 511)
                        yield return true;
                }
                kinds.Triangles = [.. found];
            }
            TriangleOrQuad[] glowing = kinds.Triangles;
            yield return true;
            for (int i = 0, rays = _rays; i < glowing.Length; i++)
            {
                Look(surface, i, glowing[i]);
                if (i % 64 != 63 && _rays - rays < 8)
                    continue;
                rays = _rays;
                yield return true;
            }
            yield return true;
        }

        static SubColliderKey[] All(IPhysicsCollider shape)
        {
            using var hits = new Buffer<SubColliderKey>(256, Allocator.Heap, "SE2DecalStudio.Glow");
            shape.QueryAabb(hits, shape.GetBoundingBox(Quaternion.Identity), CollisionPreset.Default);
            var keys = new SubColliderKey[hits.Count];
            for (int i = 0; i < keys.Length; i++)
                keys[i] = hits[i];
            return keys;
        }

        void Look(Entity surface, int number, TriangleOrQuad t)
        {
            (WorldTransform from, WorldTransform to) = (surface.Data.GetWorldTransform(), grid.Data.GetWorldTransform());
            Vector3 a = InGrid(t.V0), b = InGrid(t.V1), c = InGrid(t.V2), d = t.IsQuad ? InGrid(t.V3) : c;
            for (int i = 0; i < boxes.Count; i++)
            {
                DecalBox box = boxes[i];
                Vector3 x = Placement.Right(box.Local), y = Placement.Up(box.Local), inward = box.Local.Orientation.GetForward();
                System.Numerics.Vector3 p0 = InBox(a), p1 = InBox(b), p2 = InBox(c), p3 = InBox(d);
                // Most are far from it: that must cost next to nothing.
                System.Numerics.Vector3 min = System.Numerics.Vector3.Min(System.Numerics.Vector3.Min(p0, p1), System.Numerics.Vector3.Min(p2, p3)), max = System.Numerics.Vector3.Max(System.Numerics.Vector3.Max(p0, p1), System.Numerics.Vector3.Max(p2, p3));
                if (min.X > box.Size.X / 2 || max.X < -box.Size.X / 2 || min.Y > box.Size.Y / 2 || max.Y < -box.Size.Y / 2 || min.Z > box.Size.Z || max.Z < 0f)
                    continue;
                List<System.Numerics.Vector3> inside = ClearShape.Within(t.IsQuad ? [p0, p1, p2, p3] : [p0, p1, p2], box.Size.Z);
                if (inside.Count == 0 || inside.All(p => p.X > box.Size.X / 2) || inside.All(p => p.X < -box.Size.X / 2) || inside.All(p => p.Y > box.Size.Y / 2) || inside.All(p => p.Y < -box.Size.Y / 2)
                    || !(_quick ? Remembered(surface, number, inside, box, x, y, inward, to) : Seen(inside, box, x, y, inward, to)))
                    continue;
                Shapes.Add((i, inside.Select(p =>
                {
                    var at = new System.Numerics.Vector2(p.X / box.Size.X, p.Y / box.Size.Y);
                    return _quick ? at : box.Skew?.ToPicture(at) ?? at;
                }).ToArray()));

                System.Numerics.Vector3 InBox(Vector3 p)
                {
                    Vector3 off = p - box.Local.Position;
                    return new(Vector3.Dot(off, x), Vector3.Dot(off, y), Vector3.Dot(off, inward));
                }
            }

            Vector3 InGrid(Vector3 p) => (Vector3)WorldTransform.TransformInv(WorldTransform.Transform(p, from), to);
        }

        // Each is looked at now and then, as many as there is time for.
        bool Remembered(Entity surface, int number, List<System.Numerics.Vector3> shape, DecalBox box, Vector3 x, Vector3 y, Vector3 inward, WorldTransform world)
        {
            var key = (surface, number, (int)MathF.Round(inward.X * 20f), (int)MathF.Round(inward.Y * 20f), (int)MathF.Round(inward.Z * 20f), (int)MathF.Round(Vector3.Dot(box.Local.Position, inward) * 50f), (int)MathF.Round(box.Size.Z * 100f));
            bool known = Looked.TryGetValue(key, out var before);
            if (known && Stopwatch.GetElapsedTime(before.At).TotalSeconds < Trusted || _rays >= QuickRays)
                return !known || before.Seen;
            bool seen = Seen(shape, box, x, y, inward, world);
            Looked[key] = (seen, Stopwatch.GetTimestamp());
            return seen;
        }

        // Not one inside the block, behind a cover. Glass does not hide it. One look in its middle, and one towards each corner.
        bool Seen(List<System.Numerics.Vector3> shape, DecalBox box, Vector3 x, Vector3 y, Vector3 inward, WorldTransform world)
        {
            System.Numerics.Vector3 middle = shape.Aggregate((p, q) => p + q) / shape.Count;
            Vector3 direction = WorldTransform.TransformDirection(inward, world);
            for (int i = -1; i < shape.Count; i++)
            {
                if (++_rays > MostRays)
                    return true;
                System.Numerics.Vector3 at = i < 0 ? middle : (middle + shape[i]) / 2f;
                Vector3D start = WorldTransform.Transform(box.Local.Position + x * at.X + y * at.Y, world);
                if (at.Z <= Margin || !VisibleSurface.CastAll(client, start, direction, at.Z - Margin, true).Any(h => ReferenceEquals(h.Grid, grid)))
                    return true;
            }
            return false;
        }
    }
}
