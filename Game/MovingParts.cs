using Keen.Game2.Client.GameSystems.Render;
using Keen.Game2.Client.WorldObjects.CubeBlocks.Effects;
using Keen.Game2.Client.WorldObjects.CubeBlocks.Render;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Models;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.GameSystems.RigidAnimations;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.Core.Model;
using Keen.VRage.Core.Render.Materials;
using Keen.VRage.DCS.Components;
using Keen.VRage.Game.Components.Models;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Utils;
using Keen.VRage.Physics.Colliders;
using Keen.VRage.Physics.Components;
using SE2Core;

namespace SE2DecalStudio.Game;

/// <summary>
/// The parts of blocks that move when something happens: door leaves, turrets, gun barrels, pistons. In the game each is an entity below its block, with a
/// model and a visible shape of its own, there only while the block works. Parts that the game animates by itself, such as fans, gears and drill heads, turn or shake all the time and do not count:
/// a picture that is whirled around in pieces is worse than one that leaves them out. Client scene thread only.
/// </summary>
internal static class MovingParts
{
    /// <param name="Id">The same after loading and after a repair: the kind of part, and which of that kind in the block.</param>
    /// <param name="Shape">What the player sees of it, in its own space.</param>
    /// <param name="Surface">What kind of surface the renderer takes it for.</param>
    public sealed record Part(Entity Entity, string Id, IPhysicsCollider Shape, DecalFlags Surface, ResourceHandle<ModelAsset> Model);

    /// <param name="Body">The block without its parts, in the block's space.</param>
    /// <param name="Hides">The block's model has its parts as well, hidden while they are there. The shape does not know that.</param>
    public sealed record Found(IReadOnlyList<Part> Parts, IPhysicsCollider Body, bool Hides);

    // Asked for with every ray, so kept for one look at the world: a frame or a tick.
    private static readonly Dictionary<Entity, Found?> Looked = [];
    private static readonly HashSet<string> Logged = [];

    /// <summary>A new frame or tick: anything may have changed.</summary>
    public static void LookAgain()
    {
        Looked.Clear();
        _withDecals = null;
    }

    private static (Entity Block, Vector3D Centre)[]? _withDecals;
    /// <summary>The blocks whose moving parts have a decal, and where they are.</summary>
    public static (Entity Block, Vector3D Centre)[] WithDecals() =>
        _withDecals ??= TestDecal.BlocksWithParts.Select(b => (b, b.Data.GetWorldTransform().Position)).ToArray();

    /// <summary>The moving parts of a block, or null if it has none now.</summary>
    public static Found? Of(Session client, Entity block)
    {
        if (!Looked.TryGetValue(block, out Found? found))
            Looked.Add(block, found = Look(client, block));
        return found;
    }

    /// <summary>The block that a moving part belongs to; null if this is a block itself.</summary>
    public static Entity? BlockOf(Entity surface) =>
        surface.TryGet<CubeBlockComponent>() != null ? null : surface.GetClosestParentWith<CubeBlockComponent>()?.Item1;

    private static Found? Look(Session client, Entity block)
    {
        if (block.TryGetDirectChilds().Length == 0 || block.TryGet<BlockModelComponent>() is not { } model)
            return null;
        var parts = new List<Part>();
        Collect(block, parts, new Dictionary<string, int>());
        if (parts.Count == 0)
            return null;
        string name = VisibleSurface.NameOf(block);
        IPhysicsCollider? body = model.Definition.PreciseCollider;
        if (Logged.Add(name))
            Log.Write($"Parts: block {name} has {parts.Count} moving part(s): {string.Join(", ", parts.Select(p => p.Entity.GetComposition()?.DebugNameShort))}{(body == null ? " | NOT USED: the block has no visible shape" : "")}");
        return body == null ? null : new Found(parts, body, block.TryGet<ConditionalSubPartsComponent>() is { } conditional && HidesParts(conditional));

        void Collect(Entity parent, List<Part> into, Dictionary<string, int> kinds)
        {
            foreach (Entity child in parent.TryGetDirectChilds())
            {
                // Exactly this kind: people in seats and what they hold have others.
                (ResourceHandle<ModelAsset> Model, DecalFlags Surface)? shown =
                    child.TryGet<RigidAnimationComponent>() != null ? null
                    : child.TryGet<BlockSubpartRenderComponent>() is { } sub ? (sub.FullModel, DecalFlags.Blocks)
                    : child.TryGet<ModelRenderComponent>() is { } render && render.GetType() == typeof(ModelRenderComponent) && child.TryGet<ModelComponent>() is { } own ? (own.Model, DecalFlags.FloatingObjects)
                    : null;
                if (shown is not var (handle, surface))
                    continue;
                string kind = child.GetComposition()?.Guid.ToString("N") ?? "";
                int number = kinds[kind] = kinds.GetValueOrDefault(kind, -1) + 1;
                var shapes = client.Get<IColliderProvider>();
                if ((shapes.TryGetPreciseCollider(handle) ?? shapes.TryGetCollider(handle)) is { } shape)
                    into.Add(new Part(child, $"{kind}#{number}", shape, surface, handle));
                Collect(child, into, kinds);
            }
        }
    }

    private static bool HidesParts(ConditionalSubPartsComponent parts) =>
        Bind.ReadAs<ConditionalSubPartsDefinition>(parts, "_definition") is { MeshPartsToHideWhenActive.Length: > 0 };
}
