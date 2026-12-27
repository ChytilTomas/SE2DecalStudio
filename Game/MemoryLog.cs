using System.Reflection;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Utils;
using SE2Core;
using SE2DecalStudio.Content;

namespace SE2DecalStudio.Game;

/// <summary>
/// For the log: what the plugin itself keeps in memory, apart from the game's, when a world is entered and left; and whether a world that was left goes from memory.
/// Engine thread only.
/// </summary>
internal static class MemoryLog
{
    private sealed record Past(int Number, WeakReference<Session> World, string Side, long Left, int Collections)
    {
        public bool Told;
    }

    private const long Patience = 60000;        // milliseconds
    private const int Enough = 2;               // full collections after which what nothing holds is gone

    private static readonly List<Past> Worlds = [];
    private static int _number;
    private static long _check, _loaded;

    /// <summary>The world has started: a moment later its decals are there.</summary>
    public static void Entered()
    {
        Write("entering a world");
        _loaded = Environment.TickCount64 + 30000;
    }

    public static void Left(Session? client)
    {
        Write("after leaving it");
        (_loaded, _number) = (0, _number + 1);
        foreach (var (world, side) in new[] { (client, "client"), (Sessions.Server, "server") })
            if (world != null)
                Worlds.Add(new Past(_number, new(world), side, Environment.TickCount64, GC.CollectionCount(2)));
    }

    /// <summary>Once a second, also in the menu.</summary>
    public static void Tick()
    {
        long now = Environment.TickCount64;
        if (_loaded != 0 && now > _loaded)
        {
            _loaded = 0;
            Write("30 s in the world");
        }
        if (Worlds.Count == 0 || now < _check)
            return;
        _check = now + 5000;
        foreach (Past past in Worlds.ToList())
        {
            int collections = GC.CollectionCount(2) - past.Collections;
            string name = $"{past.Side} of world {past.Number}, left {(now - past.Left) / 1000} s ago";
            if (!past.World.TryGetTarget(out _))
            {
                Worlds.Remove(past);
                Log.Write($"Memory: {name}, is gone from memory after {collections} full collection(s).");
            }
            else if (!past.Told && collections >= Enough && now - past.Left > Patience)
            {
                past.Told = true;
                var (found, all) = Holds.Find(typeof(MemoryLog).Assembly.GetTypes(), o => IsGone(o, false), t => !Ours(t));
                string removed = found.Count == 0 && Holds.Find(typeof(MemoryLog).Assembly.GetTypes(), o => IsGone(o, true), t => !Ours(t)).Found is { Count: > 0 } without ? $" Removed blocks or ships, perhaps of the open world, are held by {string.Join(", ", without)}." : "";
                Log.Write($"Memory: {name}, is STILL in memory after {collections} full collections. {(found.Count > 0 ? $"HELD BY THIS PLUGIN: {string.Join(", ", found)}" : $"Nothing of this plugin holds it{(all ? "" : ", as far as could be looked at")}.")}{removed}");
            }
        }
    }

    private static bool Ours(Type type) => type.Assembly == typeof(MemoryLog).Assembly || type.Namespace is { } name && (name == "System" || name.StartsWith("System.Collections", StringComparison.Ordinal) || name.StartsWith("System.Threading.Tasks", StringComparison.Ordinal));

    /// <summary>Belongs to a world that is not open.</summary>
    /// <param name="removed">Also what is in no world: undo keeps such blocks of the open world too.</param>
    private static bool IsGone(object thing, bool removed)
    {
        if (thing is Session session)
            return !ReferenceEquals(session, Sessions.Client) && !ReferenceEquals(session, Sessions.Server);
        Entity? entity = thing as Entity ?? (thing as Component)?.Entity;
        if (entity == null)
            return false;
        try
        {
            return entity.Scene is not { } scene ? removed : (!ReferenceEquals(scene, Sessions.Client?.Scene) && !ReferenceEquals(scene, Sessions.Server?.Scene) && !ReferenceEquals(scene, Singleton<VRageCore>.Instance.Engine?.Scene));
        }
        catch (Exception) { return removed; }      // it has been taken apart
    }

    /// <summary>One line with everything that is ours.</summary>
    public static void Write(string when)
    {
        try
        {
            var (textures, bytes) = DecalTexture.All;
            var needed = TestDecal.Textures().Concat(TexturePin.Textures()).ToHashSet();
            string card = DecalTexture.OnCard() is { } loaded
                ? $"{loaded.Count} on the graphics card with {Mega(loaded.Values.Sum())} MB, of these {loaded.Count(t => needed.Contains(t.Key))} needed with {Mega(loaded.Where(t => needed.Contains(t.Key)).Sum(t => t.Value))} MB, the others stay until the game needs the room"
                : "how many are on the graphics card is not known";
            var (pictures, packed) = DecalAsset.InUse;
            var (unpacked, pixels) = PictureStore.InUse;
            Log.Write($"Memory, {when}: decals {TestDecal.Memory()} | textures {textures} registered and {DecalTexture.Taken - textures} for the window, {Mega(bytes)} MB of files, {needed.Count} needed, {TexturePin.Count} pin(s), {LiveMasks.Targets} live mask(s); {card} | "
                      + $"pictures {pictures} packed {Mega(packed)} MB, {unpacked} unpacked {Mega(pixels * 4)} MB | cut pictures {WrapMasks.Asked} asked for, {WrapMasks.Different} made | "
                      + $"with the game's: {TextureSlots.Used} texture places, managed {Mega(GC.GetTotalMemory(false))} MB, process {Mega(Environment.WorkingSet)} MB, {GC.CollectionCount(2)} full collection(s)");
        }
        catch (Exception ex) { Log.Write($"Memory: could not be looked at: {ex.Message}"); }
    }

    private static long Mega(long bytes) => (bytes + (1 << 19)) >> 20;
}
