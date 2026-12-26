using Keen.Game2.Client.GameSystems.Decals;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.Core.Render;
using Keen.VRage.Core.Render.Materials;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Render.Contracts;
using Keen.VRage.Render.EngineComponents;
using SE2Core;

namespace SE2DecalStudio.Game;

/// <summary>
/// Shallow boxes for parts of a deep one, see <see cref="DepthSearch"/>. Such a part shows the same place of the picture through a render entity of its own. The renderer paints in the order in
/// which these were made, so a deep box gets a few unseen ones together with it: made later, they would lie on top of newer decals.
/// </summary>
internal static partial class TestDecal
{
    private const float Deep = 0.1f;        // metres; a box of a wrapped decal has 0.06 on a flat surface
    private const int SlicesEach = 3;
    private static bool _reserveFailed;

    private static bool IsDeep(Patch patch) => patch is { Part: null, Bare: false, Destroyed: false } && patch.Size.Z > Deep;

    /// <summary>Right after a decal was made, before any newer one is.</summary>
    /// <param name="old">The decal that it takes the place of, or null. Its ones are used again: they lie between the same other decals.</param>
    private static void Reserve(PlacedDecal decal, PlacedDecal? old)
    {
        var free = new Queue<DecalEntity>();
        if (old != null && old.Root.Equals(decal.Root))
            foreach (Patch patch in old.Patches)
            {
                DropSlices(patch);
                foreach (DecalEntity render in patch.Spares)
                    free.Enqueue(render);
                patch.Spares.Clear();
            }
        try
        {
            foreach (Patch patch in decal.Patches.Where(IsDeep))
                while (patch.Spares.Count < SlicesEach)
                {
                    if (!free.TryDequeue(out DecalEntity render))
                        render = RenderEngineComponent.Instance.RenderContracts.CreateDecalEntity("SE2DecalStudio.Decal", patch.InGrid, patch.Texture.Material,
                            new DecalEntityParentMethod { Root = decal.Root }, new DecalCreationParameters(Unseen, patch.Surface, patch.Falloff));
                    if (!render.IsValid)
                        throw new InvalidOperationException("the renderer returned an invalid decal");
                    patch.Spares.Add(render);
                }
        }
        catch (Exception ex)        // the decal itself is there
        {
            if (!_reserveFailed)
                Log.Write($"Beside: no room for slices, decals may show on blocks that were built before them: {ex}");
            _reserveFailed = true;
        }
        foreach (DecalEntity left in free)
            Dispose(left);
    }

    /// <summary>What a patch shows through shallow boxes from now on. Those before stay until its own picture has changed. False if nothing changes.</summary>
    private static bool SetSlices(Patch patch, IReadOnlyList<Slice> wanted)
    {
        if (patch.Slices.Count == wanted.Count && patch.Slices.Zip(wanted).All(s => s.First.Slice!.SameAs(s.Second)))
            return false;
        DropLeaving(patch);
        patch.Leaving.AddRange(patch.Slices);
        patch.Slices.Clear();
        foreach (Slice slice in wanted)
        {
            if (patch.Spares.Count == 0 && patch.Leaving.Count > 0)
            {
                Drop(patch, patch.Leaving[0]);
                patch.Leaving.RemoveAt(0);
            }
            if (patch.Spares.Count == 0)
                break;          // there are never more than were reserved
            DecalEntity render = patch.Spares[^1];
            patch.Spares.RemoveAt(patch.Spares.Count - 1);
            DecalFalloff falloff = patch.Falloff;
            float depth = slice.To - slice.From;
            falloff.FalloffZ = Slice.Fade / depth;
            var box = new DecalBox(new RelativeTransform(patch.Local.Position + patch.Local.Orientation.GetForward() * slice.From, patch.Local.Orientation), new Vector3(patch.Size.X, patch.Size.Y, depth), falloff, 0f, patch.Skew);
            var made = new Patch(render, new Plan(box, patch.Index, true, patch.Shot, patch.Box)) { Waiting = true, Slice = slice, Main = patch, Lent = patch.Lent };
            Dress(made);
            patch.Slices.Add(made);
        }
        return true;
    }

    /// <summary>Its render entity is free again.</summary>
    private static void Drop(Patch patch, Patch slice)
    {
        slice.Destroyed = true;
        slice.Render.SetSize(Unseen);
        patch.Spares.Add(slice.Render);
    }

    private static void DropLeaving(Patch patch)
    {
        foreach (Patch slice in patch.Leaving)
            Drop(patch, slice);
        patch.Leaving.Clear();
    }

    private static void DropSlices(Patch patch)
    {
        foreach (Patch slice in patch.Slices.Concat(patch.Leaving))
            Drop(patch, slice);
        patch.Slices.Clear();
        patch.Leaving.Clear();
    }

    private static void DestroySlices(Patch patch)
    {
        foreach (Patch slice in patch.Slices.Concat(patch.Leaving))
        {
            slice.Destroyed = true;
            Dispose(slice.Render);
        }
        foreach (DecalEntity render in patch.Spares)
            Dispose(render);
        patch.Slices.Clear();
        patch.Leaving.Clear();
        patch.Spares.Clear();
    }

    /// <summary>The preview shows the decal now, or no longer does.</summary>
    private static void LendSlices(Patch patch, bool lent)
    {
        foreach (Patch slice in patch.Slices.Concat(patch.Leaving))
        {
            slice.Lent = lent;
            if (lent)
                slice.Render.SetSize(Unseen);
            else
                Dress(slice);
        }
    }

    private static CutMap CutsOf(PlacedDecal decal, Patch patch) => decal.Coverage.Cuts(patch.Index, (patch.Main ?? patch).Masked, patch.Slice?.Keep);
}
