using Keen.Game2.Client.UI.HUD.Reticle;
using Keen.Game2.Client.UI.InGame;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.Core.Render;
using Keen.VRage.Library.Utils;
using SE2DecalStudio.Content;

namespace SE2DecalStudio.Game;

/// <summary>
/// While Shift marks the decal aimed at, to delete, copy or edit it, the game's crosshair is a pencil. It is the game's own
/// crosshair with another picture, so it is hidden whenever the game hides that. Main thread only, except Prepare.
/// </summary>
internal static class Crosshair
{
    private const float Side = 28f;     // the game's own are 4 and 32

    private static volatile string? _pencil;      // the picture, when it is ready
    private static ReticleScreenViewModel? _changed;

    /// <summary>Makes the picture. Slow: background threads only.</summary>
    public static void Prepare()
    {
        Raster picture = IconRaster.Square(IconPack.Find("pencil")!.Path, 128, 0xFFFFFFFF);
        DecalTexture.WriteForWindow(picture);
        _pencil = picture.Id;
    }

    /// <summary>Every client scene tick.</summary>
    /// <param name="marks">The keys are for the decal aimed at.</param>
    public static void Tick(Session client, bool marks)
    {
        if (!marks || _pencil is not { } picture)
        {
            Restore();
            return;
        }
        if (client.SessionComponents.TryGet<SessionInGameUISessionComponent>()?.CurrentReticleScreen is not { } screen)
            return;
        var texture = (ResourceHandle<GUIAsset>)DecalTexture.FileForWindow(picture);
        if (screen.ReticleTexture.Equals(texture))
            return;
        // Also when the game has just put another one there, as it does when the player is hurt.
        (screen.ReticleTexture, screen.ReticleWidth, screen.ReticleHeight) = (texture, Side, Side);
        _changed = screen;
    }

    private static void Restore()
    {
        if (_changed is not { } screen)
            return;
        _changed = null;
        screen.DisplayReticle(screen.CurrentReticle);
    }

    /// <summary>The world is being closed, and the crosshair with it.</summary>
    public static void Forget() => _changed = null;
}
