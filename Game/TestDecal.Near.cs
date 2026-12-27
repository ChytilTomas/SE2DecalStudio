using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Render.EngineComponents;
using SE2Core;

namespace SE2DecalStudio.Game;

/// <summary>Loads the textures of decals near the player that the game leaves out, see <see cref="NearTextures{T}"/>.</summary>
internal static partial class TestDecal
{
    private const long MostNearBytes = 256L << 20;
    private const int MostNearLogged = 60;

    private static readonly NearTextures<DecalTexture> Near = new(MostNearBytes);
    private static readonly Dictionary<DecalTexture, TexturePin> NearPins = new(ReferenceEqualityComparer.Instance);
    private static long _nearAt;
    private static int _nearLoaded, _nearLogged;
    private static bool _nearFailed;

    /// <summary>Once a second.</summary>
    private static void LoadNear()
    {
        long now = Environment.TickCount64;
        if (_nearFailed || now < _nearAt)
            return;
        if (Ledger.Count == 0 && NearPins.Count == 0)
        {
            Near.Clear();
            return;
        }
        _nearAt = now + 1000;
        try
        {
            WorldTransform camera = RenderEngineComponent.Instance.RenderContracts.GetSettings().CameraTransform;
            var nearest = new Dictionary<DecalTexture, (float Distance, float Reach, Vector3 Size)>(ReferenceEqualityComparer.Instance);
            foreach (PlacedDecal decal in Ledger.Decals)
            {
                var eye = (Vector3)WorldTransform.TransformInv(camera.Position, decal.Grid.Data.GetWorldTransform());
                foreach (Patch patch in decal.Patches)
                {
                    Look(patch, eye);
                    patch.Slices.ForEach(slice => Look(slice, eye));
                }
            }

            if (DecalTexture.AreLoaded(nearest.Where(n => n.Value.Reach <= 1).Select(n => n.Key)) is not { } loaded)
            {
                _nearFailed = true;
                Log.Write("Near: which textures are loaded is not known in this version of the game: decals that the game leaves out are not looked for.");
                return;
            }
            var (load, release, failed) = Near.Decide(nearest.Select(n => new NearTextures<DecalTexture>.Seen(n.Key, n.Value.Distance, n.Value.Reach, n.Key.FileBytes, loaded(n.Key))).ToList(), now);
            foreach (DecalTexture texture in release)
                if (NearPins.Remove(texture, out TexturePin? pin))
                    pin.Dispose();
            foreach (var (seen, farthest) in load)
            {
                NearPins.Add(seen.Texture, TexturePin.WithQuality(seen.Texture));
                _nearLoaded++;
                if (_nearLogged++ < MostNearLogged)
                    Log.Write($"Near: {seen.Texture}, {nearest[seen.Texture].Size.X:0.00} x {nearest[seen.Texture].Size.Y:0.00} m, {seen.Distance:0.0} m away, was not loaded by the game, so it is loaded now. Since it was last loaded the player was up to {farthest:0} m away. "
                              + $"{nearest.Count(n => n.Value.Reach <= 1 && loaded(n.Key))} of {nearest.Count(n => n.Value.Reach <= 1)} near ones were loaded, {NearPins.Count} held.");
            }
            foreach (var seen in failed)
                Log.Write($"Near: {seen.Texture}, {seen.Distance:0.0} m away, is STILL not loaded after {NearTextures<DecalTexture>.Stuck / 1000} s.");

            void Look(Patch patch, Vector3 eye)
            {
                if (patch.Destroyed || patch.Hidden || !patch.Texture.Streams)
                    return;
                Vector3 size = patch.ShownSize;
                float side = MathF.Max(size.X, size.Y), distance = MathF.Max(0, Vector3.Distance(patch.ShownAt.Position, eye) - side / 2), reach = NearTextures<DecalTexture>.ReachOf(distance, side);
                if (!nearest.TryGetValue(patch.Texture, out var other) || reach < other.Reach)
                    nearest[patch.Texture] = (distance, reach, size);
            }
        }
        catch (Exception ex)
        {
            _nearFailed = true;         // what is held stays so until the world is left
            Log.Write($"Near: switched off until the next world: {ex}");
        }
    }

    private static void ForgetNear()
    {
        if (_nearLoaded > 0)
            Log.Write($"Near: {_nearLoaded} time(s) in this world a texture near the player was not loaded by the game.");
        foreach (TexturePin pin in NearPins.Values)
            pin.Dispose();
        NearPins.Clear();
        Near.Clear();
        (_nearAt, _nearLoaded, _nearLogged, _nearFailed) = (0, 0, 0, false);
    }
}
