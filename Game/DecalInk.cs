using Keen.VRage.DCS.Components;
using SE2DecalStudio.Content;

namespace SE2DecalStudio.Game;

/// <summary>Where pictures have something to see, worked out in the background when first asked for. Client scene tick only.</summary>
internal static class DecalInk
{
    private const int Most = 64;
    private static readonly Dictionary<string, Task<bool[]>> Known = [];

    /// <summary>A square of cells, see Raster.Ink.</summary>
    public static Task<bool[]> Of(DecalAsset asset)
    {
        if (Known.TryGetValue(asset.Id, out Task<bool[]>? ink))
            return ink;
        if (Known.Count >= Most)
            Known.Clear();
        return Known[asset.Id] = Task.Run(() => PictureStore.Get(asset).Ink(CoverageMap<Entity>.Side));
    }

    /// <summary>False only if it is known that the picture is empty there.</summary>
    public static bool MayShow(DecalAsset asset, float x, float y) =>
        Of(asset) is not { IsCompletedSuccessfully: true } ink || ink.Result[CoverageMap<Entity>.CellAt(x, y)];

    public static void Clear() => Known.Clear();
}
