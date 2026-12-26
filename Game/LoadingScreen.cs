using System.Diagnostics;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Components;
using SE2Core;

namespace SE2DecalStudio.Game;

/// <summary>
/// Keeps the game's loading screen until the decals of the world are there. The game shows it as long as the client's session says that it is still loading, which it does for its
/// first few ticks. If the decals are not ready then, it is told to say so for one tick more, again and again, but never for long. Worlds without decals open as always. Client scene tick only.
/// </summary>
internal static class LoadingScreen
{
    private const double Most = 30;             // seconds longer than the game itself
    private const double ForShips = 1;          // of these for ships, blocks and moving parts that are not there: some never come
    private const double EachTick = 100;        // milliseconds of waiting: the world goes on behind the loading screen, so not too many ticks

    private static readonly WeakReference<Session?> Seen = new(null);
    private static FixedLoadingPhaseSessionComponent? _phase;
    private static int _own, _more;
    private static long _began, _held;

    public static void Declare(Feature f)
    {
        f.NeedField(typeof(FixedLoadingPhaseSessionComponent), nameof(FixedLoadingPhaseSessionComponent.LoadingFrames));
        f.NeedField(typeof(FixedLoadingPhaseSessionComponent), nameof(FixedLoadingPhaseSessionComponent.FramesFinished));
    }

    /// <summary>The world is not shown yet, and it has decals: there is time for more than in play.</summary>
    public static bool On => _phase != null;

    /// <summary>In every tick, before anything else: the first one of a world matters.</summary>
    public static void Enter(Session client)
    {
        if (Seen.TryGetTarget(out Session? seen) && ReferenceEquals(seen, client))
            return;
        Seen.SetTarget(client);
        Leave();
        if (WorldStore.HasDecals(Sessions.Server) && client.SessionComponents.TryGet<FixedLoadingPhaseSessionComponent>() is { } phase)
            Begin(phase);
    }

    public static void Begin(FixedLoadingPhaseSessionComponent phase)
    {
        // This tick was counted already. Once the game has shown the world it stays so.
        if (phase.FramesFinished > phase.LoadingFrames)
            Log.Write("Loading: the world is open already, its decals follow.");
        else
            (_phase, _own, _more, _began, _held) = (phase, phase.LoadingFrames, 0, Stopwatch.GetTimestamp(), 0);
    }

    /// <summary>At the end of every tick.</summary>
    public static void Tick()
    {
        if (_phase is not { } phase)
            return;
        try
        {
            TestDecal.Hurry(EachTick);
            if (phase.FramesFinished < _own)
                return;         // the game is not ready either
            if (_held == 0)
                _held = Stopwatch.GetTimestamp();
            double held = Stopwatch.GetElapsedTime(_held).TotalSeconds;
            string? missing = WorldStore.Missing(held < ForShips) ?? TestDecal.Missing(held < ForShips);
            if (missing != null && held < Most)
            {
                phase.LoadingFrames = phase.FramesFinished + 1;
                _more++;
                return;
            }
            Log.Write($"Loading: the world opens {Stopwatch.GetElapsedTime(_began).TotalSeconds:0.0} s after its first tick, {held:0.0} s ({_more} tick(s)) of that only for decals"
                      + (missing != null ? $" | NOT READY YET: {missing}" : ", all of them are ready") + $" | {WrapMasks.Ahead} picture(s) were made ahead, {WrapMasks.Different} in all");
        }
        catch (Exception ex) { Log.Write($"Loading: unexpected error, the world opens now: {ex}"); }
        Leave();
    }

    /// <summary>Once a second from outside of the world's ticks: should these stop, nothing may keep the loading screen.</summary>
    public static void Watch()
    {
        if (_phase == null || _held == 0 || Stopwatch.GetElapsedTime(_held).TotalSeconds < Most + 5)
            return;
        Log.Write("Loading: the world did not go on, the game decides again when it opens.");
        Leave();
    }

    /// <summary>The game decides again. Also when the world is left.</summary>
    public static void Leave()
    {
        if (_phase is { } phase)
            phase.LoadingFrames = _own;
        _phase = null;
    }
}
