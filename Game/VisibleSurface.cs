using Keen.Game2.Client.WorldObjects.CubeGrids;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Doors;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Models;
using Keen.Game2.Simulation.WorldObjects.CubeGrids.Physicss;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.GameSystems.Queries;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.Core.Model;
using Keen.VRage.DCS.Accessors;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Memory;
using Keen.VRage.Library.Utils;
using Keen.VRage.Physics;
using Keen.VRage.Physics.Colliders;
using Keen.VRage.Physics.Queries;

namespace SE2DecalStudio.Game;

/// <summary>
/// Rays against what the player sees rather than what they collide with. A block's collision shape can
/// be a plain box around an open model, and a decal on that box paints nothing. The game also keeps a
/// precise collider baked from the visible mesh (it lets projectiles through holes); rays use that.
/// Armor has no separate precise shape, so its collision hit is kept. A block with moving parts, such as a door, is taken apart: its body
/// and each part where it is at the moment, see MovingParts.
/// </summary>
internal static class VisibleSurface
{
    /// <summary>Distance is metres from the ray start. Precise: the hit is on the visible mesh. Part: the moving part of the block that was hit, null for its body.</summary>
    public readonly record struct Hit(Vector3D Position, Vector3 Normal, float Distance,
        Entity Grid, GridRenderComponent Render, Entity? Block, bool Precise, Entity? Part = null)
    {
        /// <summary>What a decal there sticks to.</summary>
        public Entity? Surface => Part ?? Block;
    }

    // The physics ray only finds candidate blocks. It starts further back, because a ray that starts
    // inside a block's collision box (above a recessed surface) would miss that block.
    private const float Backoff = 10f;
    private const double Largest = 15;      // metres from the middle of a block to any of its moving parts

    // Reused by every call: the preview casts some 80 rays per frame. Client scene tick only.
    private static readonly List<Hit> Result = new();
    private static readonly List<Entity> Tested = new();

    /// <summary>The world is left: nothing must hold on to it until the next ray.</summary>
    public static void Forget()
    {
        Result.Clear();
        Tested.Clear();
    }

    /// <summary>
    /// Every grid surface facing the ray, unsorted. <paramref name="direction"/> is a unit vector.
    /// The list is only valid until the next call.
    /// </summary>
    /// <param name="throughGlass">Without glass, and without what the game adds to the shape of a block: that has no materials.</param>
    public static List<Hit> CastAll(Session client, Vector3D start, Vector3 direction, float length, bool throughGlass = false)
    {
        Result.Clear();
        Tested.Clear();
        Vector3D from = start - (Vector3D)direction * Backoff;
        float total = length + Backoff;

        using var hits = new Buffer<SweepQueryHit>(32, Allocator.Heap, "SE2DecalStudio.Ray");
        var args = RayCastArgs.CreateFromDirection(from, direction, total);
        client.Get<IPhysics>().CastRay(hits, in args, CollisionPreset.Default);

        for (int i = 0; i < hits.Count; i++)
        {
            SweepQueryHit h = hits[i];
            Entity? body = Entity.TryGetFromDataEntity(new DEntityContext(client.Scene, h.Body));
            if (body?.GetClosestParentOrSelfWith<GridRenderComponent>() is not { } owner)
                continue;
            var (grid, render) = owner;

            var physics = body.TryGet<GridPhysicsComponent>();
            Entity? block = physics?.TryGetBlockFromHit(h.SubCollider, h.Position, h.Normal);
            if (block != null && MovingParts.Of(client, block) is { } parts)
            {
                CastParts(block, parts, grid, render);
                continue;
            }
            IPhysicsCollider? precise = block == null ? null : PreciseColliderOf(client, physics!, block, h);
            if (precise == null)
            {
                Add(h.Position, h.Normal, grid, render, block, false);
                continue;
            }
            if (Tested.Contains(block!))
                continue;
            Tested.Add(block!);
            BlockModelComponentDefinition? model = throughGlass ? block!.TryGet<BlockModelComponent>()?.Definition : null;
            CastShape(model?.PreciseCollider ?? precise, block!, grid, render, block!, null, model?.Model);
        }
        // An open door's collision shape does not have the leaves: those with a decal are looked at whether the ray touches it or not.
        foreach (var (block, centre) in MovingParts.WithDecals())
            if (Near(centre) && MovingParts.Of(client, block) is { } parts && block.GetClosestParentOrSelfWith<GridRenderComponent>() is var (grid, render))
                CastParts(block, parts, grid, render);
        Tested.Clear();
        return Result;

        bool Near(Vector3D point)
        {
            Vector3D way = point - from;
            double along = Math.Clamp(Vector3D.Dot(way, (Vector3D)direction), 0.0, total);
            return (way - (Vector3D)direction * along).Length() < Largest;
        }

        void CastParts(Entity block, MovingParts.Found parts, Entity grid, GridRenderComponent render)
        {
            if (Tested.Contains(block))
                return;
            Tested.Add(block);
            int first = Result.Count;
            foreach (MovingParts.Part part in parts.Parts)
                CastShape(part.Shape, part.Entity, grid, render, block, part.Entity, part.Model);
            int body = Result.Count;
            CastShape(parts.Body, block, grid, render, block, null, block.TryGet<BlockModelComponent>()?.Definition.Model);
            // Where the block's shape has a hidden copy of the part, the part is what can be seen.
            for (int i = Result.Count - 1; parts.Hides && i >= body; i--)
                for (int j = first; j < body; j++)
                    if (MathF.Abs(Result[i].Distance - Result[j].Distance) < 0.005f)
                    {
                        Result.RemoveAt(i);
                        break;
                    }
        }

        // In the space of the entity that has this shape.
        void CastShape(IPhysicsCollider shape, Entity owner, Entity grid, GridRenderComponent render, Entity block, Entity? part, ResourceHandle<ModelAsset>? model)
        {
            WorldTransform world = owner.Data.GetWorldTransform();
            var local = new RayCastArgs
            {
                Position = WorldTransform.TransformInv(from, world),
                Direction = WorldTransform.TransformDirectionInv(direction, world) * total,
            };
            using var meshHits = new Buffer<ColliderSweepQueryHit>(32, Allocator.Heap, "SE2DecalStudio.MeshRay");
            shape.CastRay(meshHits, in local, Quaternion.Identity, CollisionPreset.Default);
            for (int j = 0; j < meshHits.Count; j++)
            {
                ColliderSweepQueryHit m = meshHits[j];
                if (throughGlass && model is { } known && GlowingParts.IsGlass(client, known, shape, m.SubCollider))
                    continue;
                Add(WorldTransform.Transform(m.Position, world),
                    WorldTransform.TransformDirection(m.Normal, world), grid, render, block, true, part);
            }
        }

        void Add(Vector3D position, Vector3 normal, Entity grid, GridRenderComponent render, Entity? block, bool isPrecise, Entity? part = null)
        {
            float distance = (float)Vector3D.Dot(position - start, (Vector3D)direction);
            if (distance >= 0f && distance <= length && Vector3.Dot(normal, direction) < 0f)
                Result.Add(new Hit(position, normal, distance, grid, render, block, isPrecise, part));
        }
    }

    /// <summary>The same for the crosshair, but it does not fall into gaps or tip over on narrow edges, see <see cref="AimSlit"/>.</summary>
    /// <param name="usual">Looks further only if nothing is as near as this: a ray costs as much as there is on all of its length, and there are up to 25 of them.</param>
    /// <param name="radius">See <see cref="AimSlit.Radius"/>.</param>
    /// <param name="last">The grid aimed at before, and a point and the direction of the surface there, in its space. On that plane nothing has to be looked for.</param>
    public static Hit? CastAim(Session client, Vector3D start, Vector3 direction, float usual, float length, float radius, (Entity Grid, Vector3 Position, Vector3 Normal)? last)
    {
        if (CastNearest(client, start, direction, usual, length) is not { } hit)
            return null;
        if (hit.Distance <= usual)
            length = usual;
        // From here on all in metres from the start of the ray.
        (System.Numerics.Vector3, System.Numerics.Vector3)? before = null;
        if (last is var (grid, position, normal) && ReferenceEquals(grid, hit.Grid))
        {
            WorldTransform world = grid.Data.GetWorldTransform();
            if (MathF.Abs(Vector3.Dot((Vector3)WorldTransform.TransformInv(hit.Position, world) - position, normal)) < 0.005f && Vector3.Dot(WorldTransform.TransformDirectionInv(hit.Normal, world), normal) > 0.998f)
                return hit;
            (var at, Vector3 facing) = ((Vector3)(WorldTransform.Transform(position, world) - start), WorldTransform.TransformDirection(normal, world));
            before = (new(at.X, at.Y, at.Z), new(facing.X, facing.Y, facing.Z));
        }
        Hit? beside = null;
        var hits = new List<SurfaceHit<Entity>>();
        System.Numerics.Vector3 way = new(direction.X, direction.Y, direction.Z);
        var over = AimSlit.Over(default, way, Seen(hit), (from, _, range) =>
        {
            hits.Clear();
            if (CastNearest(client, start + new Vector3D(from.X, from.Y, from.Z), direction, range) is { } h && ReferenceEquals(h.Grid, hit.Grid))
                hits.Add(Seen(h));
            return hits;
        }, length, radius, before);
        if (over is { } edge)
        {
            Entity? surface = ReferenceEquals(edge.Block, hit.Grid) ? null : edge.Block, block = surface == null ? null : MovingParts.BlockOf(surface);
            beside = hit with
            {
                Position = start + new Vector3D(edge.Position.X, edge.Position.Y, edge.Position.Z), Normal = new Vector3(edge.Normal.X, edge.Normal.Y, edge.Normal.Z), Distance = edge.Distance,
                Block = block ?? surface, Part = block != null ? surface : null,
            };
        }
        return beside ?? hit;

        SurfaceHit<Entity> Seen(Hit h)
        {
            var at = (Vector3)(h.Position - start);
            return new(new(at.X, at.Y, at.Z), new(h.Normal.X, h.Normal.Y, h.Normal.Z), h.Distance, h.Surface ?? h.Grid);
        }
    }

    /// <param name="usual">See <see cref="CastAim"/>.</param>
    public static Hit? CastNearest(Session client, Vector3D start, Vector3 direction, float usual, float length) =>
        CastNearest(client, start, direction, MathF.Min(usual, length)) ?? (length > usual ? CastNearest(client, start, direction, length) : null);

    /// <summary>The nearest visible grid surface along the ray.</summary>
    public static Hit? CastNearest(Session client, Vector3D start, Vector3 direction, float length)
    {
        Hit? best = null;
        foreach (Hit hit in CastAll(client, start, direction, length))
        {
            if (best == null || hit.Distance < best.Value.Distance)
                best = hit;
        }
        return best;
    }

    public static string NameOf(Entity? block) =>
        block?.GetComposition() is { } type ? $"{type.DebugNameShort} [{type.Guid}]" : "unknown block";

    private static IPhysicsCollider? PreciseColliderOf(Session client, GridPhysicsComponent physics, Entity block, in SweepQueryHit hit)
    {
        // Same order as the game's own projectile code: armor and moving parts are solid as they are.
        if (physics.TryGetArmorBlockFromSubCollider(hit.SubCollider, hit.Position) != null)
            return null;
        if (block.TryGet<BlockModelComponent>() is not { } model)
            return null;
        if (physics.TryGetBlockSubColliderKey(hit.SubCollider) is { } key
            && BlockPhysicsUtils.TryGetBlockPhysicsColliderProvider(block)?.IsSubpart(key) == true)
            return null;
        // A door that does not work: its leaves are not there, and IsSubpart is always false for them.
        if (block.TryGet<DoorBlockColliderComponent>() != null)
            return null;
        // The session's version also contains the block's fixed subparts, when the client has it.
        return client.SessionComponents.TryGet<RuntimeBakedBlockPreciseCollidersComponent>()?.TryGetPreciseCollider(block.GetComposition())
            ?? model.Definition.PreciseCollider;
    }
}
