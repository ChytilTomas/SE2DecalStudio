using System.Diagnostics;
using System.Reflection;
using Keen.Game2.Client.WorldObjects.Tools;
using Keen.Game2.Simulation.WorldObjects.Tools;
using SE2Core;

namespace SE2DecalStudio.Game;

/// <summary>
/// Placing a decal looks and sounds like painting. The arm, the spray and the sound all follow the paint gun being active, so
/// it is made active for a moment, the way the game's own left click does. An active paint gun also paints the block under the
/// crosshair, and the whole ship after a while: that part is skipped until the gun has stopped again.
/// </summary>
internal static class Spray
{
    private const double Shortest = 0.3, NeverStarted = 1;     // seconds

    private static PropertyInfo? _target;
    private static volatile PaintToolControllableComponent? _gun;       // must not paint. Read by the game's job
    private static ToolComponent? _tool;
    private static bool _stopping, _seen, _again, _logged;
    private static long _since;         // started, or asked to stop

    public static void Declare(Feature f)
    {
        f.Prefix(typeof(PaintToolControllableComponent), "PaintToolActive", typeof(Spray), nameof(BeforePainting));
        _target = f.NeedProperty(typeof(PaintToolControllableComponent), "TargetPaintBlock");
    }

    /// <summary>False: the gun is only active for the looks.</summary>
    private static bool BeforePainting(PaintToolControllableComponent __instance) => !ReferenceEquals(__instance, _gun);

    /// <summary>A decal was placed.</summary>
    public static void Start(PaintToolControllableComponent gun)
    {
        if (!Hooks.SprayFeature.On)
            return;
        if (ReferenceEquals(gun, _gun))
        {
            // While it stops, the game may still have to hear of that. Then it starts again after it.
            if (!_stopping)
                _since = Stopwatch.GetTimestamp();
            else if (_seen || Stopwatch.GetElapsedTime(_since).TotalSeconds < NeverStarted)
                _again = true;
            else
            {
                (_stopping, _since) = (false, Stopwatch.GetTimestamp());      // the last try was not answered: once more
                gun.RequestActivatePrimaryAction(true);
            }
            return;
        }
        if (gun.Entity.TryGet<ToolComponent>() is not { IsActive: false } tool)
            return;         // it is painting
        // The block painted last: the game would count down to painting its whole ship.
        _target!.SetValue(gun, null);
        (_tool, _stopping, _seen, _again, _since) = (tool, false, false, false, Stopwatch.GetTimestamp());
        _gun = gun;         // before the request: from here on it does not paint
        gun.RequestActivatePrimaryAction(true);
    }

    /// <summary>Every client scene tick.</summary>
    /// <param name="held">The button that placed the decal is still down, and nothing else has the mouse.</param>
    public static void Tick(bool held)
    {
        if (_gun is not { } gun)
            return;
        bool active = _tool!.IsActive;
        _seen |= active;
        double seconds = Stopwatch.GetElapsedTime(_since).TotalSeconds;
        if (!_stopping)
        {
            if (!held && seconds >= Shortest)
                Stop();
            return;
        }
        if (!_logged && (_seen ? !active : seconds >= NeverStarted))
        {
            _logged = true;
            Log.Write($"Spray: the paint gun {(_seen ? "was active and stopped again" : "DID NOT START")}.");
        }
        // No time limit: an answer that comes late (lag, a paused game) would paint. If none ever comes, the next real painting
        // ends this.
        if (active || !_seen)
            return;
        _gun = null;
        if (_again)
            Start(gun);
    }

    /// <summary>Decal mode ends or the gun is put away. The gun still does not paint until it has really stopped.</summary>
    public static void Stop()
    {
        _again = false;
        if (_gun is not { } gun || _stopping)
            return;
        (_stopping, _since) = (true, Stopwatch.GetTimestamp());
        gun.RequestActivatePrimaryAction(false);
    }

    /// <summary>The world is being closed.</summary>
    public static void Forget() => (_gun, _tool, _again) = (null, null, false);
}
