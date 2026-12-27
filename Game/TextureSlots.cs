using System.Reflection;
using SE2Core;

namespace SE2DecalStudio.Game;

/// <summary>
/// How many textures the renderer has registered: it has a fixed number of places for those of the game and of all plugins together, none is given back while the game runs,
/// and it cannot go on when they are used up. Client scene tick only.
/// </summary>
internal static class TextureSlots
{
    private const int Places = 8192;
    /// <summary>From here on only what a decal cannot do without; and nothing new at all.</summary>
    private const int Many = Places - 700, Last = Places - 100;

    private static long _asked;
    private static int _used;
    private static Func<int>? _read;
    private static bool _tried;

    /// <summary>Whether there is a place for something that only makes a preview or a damaged block look better.</summary>
    public static bool ForExtras => Used < Many;
    /// <summary>There is no place for anything new.</summary>
    public static bool Full => Used >= Last;

    /// <summary>As of the last second, and what was registered here since. Rather too many: a gap in between counts as used.</summary>
    public static int Used
    {
        get
        {
            long now = Environment.TickCount64;
            if (_asked != 0 && now - _asked < 1000)
                return _used + DecalTexture.Taken - _own;
            (_asked, _own) = (now, DecalTexture.Taken);
            // Not known: in some sessions it was about this many.
            return _used = Read() ?? Places / 2 + DecalTexture.Taken;
        }
    }
    private static int _own;

    private static int? Read()
    {
        try
        {
            if (!_tried)
            {
                _tried = true;
                object? heap = Bind.Field(Bind.Type("Keen.VRage.Render12.Core.CoreSystems", out _), "DescriptorHeap", out _)?.GetValue(null);
                object? places = heap == null ? null : Bind.Field(heap.GetType(), "_managedTextureAllocator", out _)?.GetValue(heap);
                _read = (places?.GetType().GetMethod("GetMaxUsedIndex", BindingFlags.Public | BindingFlags.Instance, []))?.CreateDelegate<Func<int>>(places);
                Log.Write(_read == null ? "Texture: how many places for textures are left is not known, a guess is used." : $"Texture: {_read() + 1} of {Places} places for textures are used.");
            }
            return _read?.Invoke() + 1;
        }
        catch (Exception ex)
        {
            Log.Write($"Texture: how many places for textures are left is not known, a guess is used: {ex.Message}");
            _read = null;
            return null;
        }
    }
}
