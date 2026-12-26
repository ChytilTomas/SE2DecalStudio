using System.Diagnostics;
using Keen.Game2.Client.GameSystems.Decals;
using Keen.Game2.Client.GameSystems.UI3D;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.Core.Input;
using Keen.VRage.Core.Platform;
using Keen.VRage.DCS.Components;
using Keen.VRage.DCS.Scenes;
using Keen.VRage.Input;
using Keen.VRage.Input.EngineComponents;
using Keen.VRage.Library.Utils;
using SE2Core;

namespace SE2DecalStudio.Game;

/// <summary>
/// Features and the game hooks each needs (checked before anything is patched), and the player's keys.
/// Ten features: the decals with their preview, the paint gun's decal mode, keeping decals in the world's save, taking them along when a ship is copied
/// or saved as a blueprint, in creative mode and in survival, colours that show at once in the studio, the paint gun spraying when a decal is placed, and new decals on top of older ones.
/// </summary>
[FeatureDeclarations]
internal static class Hooks
{
    public static Feature TestDecalFeature = null!, PaintGunFeature = null!, SaveFeature = null!, BlueprintFeature = null!, TintFeature = null!, SprayFeature = null!, OnTopFeature = null!,
        MergeFeature = null!, NativeUndoFeature = null!, HologramFeature = null!, LoadingFeature = null!;

    /// <summary>One key or button, and whether it went down in this tick.</summary>
    internal sealed class Button(string id, string defaultInput)
    {
        public readonly DigitalInput Input = PluginKeys.Get(id, defaultInput);
        public readonly string Label = PluginKeys.Label(id, defaultInput);
        public bool Down, Pressed;

        public void Read(IInputDevice? keyboard, IInputDevice? mouse)
        {
            bool down = keyboard?.GetDigitalState(Input) == true || mouse?.GetDigitalState(Input) == true;
            (Pressed, Down) = (down && !Down, down);
        }
    }

    // Only read in the paint gun's decal mode. Everything else is on its R wheel.
    internal static readonly Button
        Place = new("decal-place", "Mouse::Left"),       // with Shift on a placed decal: remove
        Copy = new("decal-copy", "Mouse::Right"),        // with Shift on a placed decal: copy; alone: put the decal in hand away, or take it out again
        Escape = new("decal-back", "Keyboard::Escape"),
        Hold = new("preview-fix", "Mouse::Middle"),       // with Shift on a placed decal: change that decal
        Left = new("preview-left", "Keyboard::Left"),
        Right = new("preview-right", "Keyboard::Right"),
        Up = new("preview-up", "Keyboard::Up"),
        Down = new("preview-down", "Keyboard::Down"),
        Shift = new("preview-rotate", "Keyboard::Shift"),
        Ctrl = new("preview-rotate-fine", "Keyboard::Control"),
        Alt = new("preview-width-only", "Keyboard::Alt"),
        Undo = new("decal-undo", "Keyboard::Z"),         // both with Ctrl
        Redo = new("decal-redo", "Keyboard::Y");

    private static readonly Button[] Actions = [Place, Copy, Escape, Hold, Left, Right, Up, Down], Buttons = [.. Actions, Shift, Ctrl, Alt, Undo, Redo];

    /// <summary>Choosing a tool ends decal mode. The game still gets these keys.</summary>
    private static readonly DigitalInput[] ToolKeys =
        Enumerable.Range(0, 10).Select(i => new DigitalInput(KeyboardInputs.TryGetInputFromName($"Keyboard::D{i}")!.Value)).ToArray();

    /// <summary>What the game does not get in decal mode, see PreviewInput. Shift alone stays with it: the player walks and sprints.</summary>
    private static readonly HashSet<InputId>
        Modifiers = [Ctrl.Input, Alt.Input], WithCtrl = [Undo.Input, Redo.Input],
        Captured = new(Actions.Select(b => (InputId)b.Input)) { MouseInputs.VerticalWheel };

    // Actions whose start was kept from the game: it must not get the rest of them either.
    private static readonly HashSet<InputControl> Withheld = new(ReferenceEqualityComparer.Instance as IEqualityComparer<InputControl>);

    private static KeyRepeat _left, _right, _up, _down;
    private static RemoveHold _remove;
    private static bool _motionLogFailed;
    private static bool _waitForRelease;        // what closed a menu must not act in the world too

    /// <summary>The wheel, the studio or any other screen has the mouse: the preview waits.</summary>
    public static bool MenuOpen { get; private set; }
    private static IPlatformWindow? _window;

    public static void Declare()
    {
        TestDecalFeature = Feature.Define("Decals with live preview", f =>
        {
            // Client scene tick: key polling + decal calls, on the thread the game's own decals use.
            f.Postfix(typeof(Scene), nameof(Scene.Tick), typeof(Hooks), nameof(SceneTick), args: [typeof(bool)]);
            // Remove our decals while the client scene still exists (world unload / exit to menu).
            f.Prefix(typeof(DecalSessionComponent), "OnBeforeSessionUnloaded", typeof(Hooks), nameof(BeforeDecalSessionUnloaded));
            // Once per frame between the final camera and the renderer: move and outline the preview.
            f.Postfix(typeof(UI3DSessionComponent), nameof(UI3DSessionComponent.UpdateTransform), typeof(Hooks), nameof(AfterUI3DReady));
            // Keep the mouse buttons, wheel and preview keys from the game in decal mode.
            f.Prefix(typeof(InputContext), "Dispatch", typeof(Hooks), nameof(BeforeDispatch));
        });
        PaintGunFeature = Feature.Define("Decal mode of the paint gun (R > Decals)", DecalMode.Declare, TestDecalFeature);
        SaveFeature = Feature.Define("Decals are saved with the world", WorldStore.Declare, TestDecalFeature);
        LoadingFeature = Feature.Define("Decals are there when a world opens", LoadingScreen.Declare, SaveFeature);
        BlueprintFeature = Feature.Define("Decals go along with copied ships and blueprints", Blueprints.Declare, SaveFeature);
        MergeFeature = Feature.Define("Decals go along onto other ships, in rows and with parts of ships", Blueprints.DeclareMerging, BlueprintFeature);
        HologramFeature = Feature.Define("Decals of blueprints show once their blocks are built in survival", Blueprints.DeclareHolograms, MergeFeature);
        NativeUndoFeature = Feature.Define("Decals go and come back with the game's own undo", NativeUndo.Declare, BlueprintFeature);
        TintFeature = Feature.Define("Colors show at once, any color on the wheel", f =>
        {
            Tint.Declare(f);
            DecalMode.DeclareAnyColor(f);
        }, PaintGunFeature);
        SprayFeature = Feature.Define("The paint gun sprays when a decal is placed", Spray.Declare, PaintGunFeature);
        OnTopFeature = Feature.Define("A new decal lies on top of older ones", OnTop.Declare, TestDecalFeature);
    }

    /// <summary>Engine thread, 1 Hz (called by the plugin's pump).</summary>
    public static void Tick()
    {
        _engineThread = Environment.CurrentManagedThreadId;
        if (SaveFeature is { On: true })
            Guard("engine", WorldStore.EngineTick);
        Guard("loading", LoadingScreen.Watch);
        Guard("memory", MemoryLog.Tick);
    }

    private static int _engineThread;

    private static void SceneTick(Scene __instance)
    {
        // The sessions are only looked for once a second, and the first ticks of a world can be over by then.
        // Not from the server's thread. The game itself gives its main thread this name.
        if (WorldStore.IsOpening && (Thread.CurrentThread.Name == "Main Thread" || Environment.CurrentManagedThreadId == _engineThread))
            Guard("sessions", Sessions.Refresh);
        if (SaveFeature.On && Sessions.Server is { } server && ReferenceEquals(__instance, server.Scene))
        {
            Guard("ships", () => WorldStore.ServerTick(server));        // on the server's own thread
            return;
        }
        Session? client = Sessions.Client;
        if (client == null || !ReferenceEquals(__instance, client.Scene))
            return;
        MovingParts.LookAgain();
        if (LoadingFeature.On)
            Guard("loading", () => LoadingScreen.Enter(client));

        var engine = Singleton<VRageCore>.Instance.Engine;
        var window = engine.Single<IPlatformWindows>().Window;
        var devices = engine.Get<InputEngineComponent>().DeviceManager;
        IInputDevice? keyboard = devices.Keyboard, mouse = devices.Mouse;
        foreach (Button button in Buttons)
            button.Read(keyboard, mouse);

        bool handled = false;
        try
        {
            TestDecal.EnterWorld(client);
            _window = window;
            MenuOpen = DecalWindow.IsOpen || Dialog.IsOpen || window.ShowCursor;
            if (MenuOpen || !window.IsActive)
                _waitForRelease = true;
            else if (_waitForRelease)
                _waitForRelease = Actions.Any(b => b.Down);
            else if (DecalMode.On)
            {
                handled = true;
                HandleKeys(client, keyboard, mouse);
            }
        }
        catch (Exception ex) { Log.Write($"keys: unexpected error: {ex}"); }
        if (!handled)
            _remove = default;
        DecalPreview.Removing = _remove.On && DecalPreview.Active;

        Guard("content", CurrentContent.Tick);
        try { DecalMode.Tick(client, MenuOpen); }
        catch (Exception ex)
        {
            Log.Write($"mode: unexpected error: {ex}");
            Guard("mode", () => DecalMode.Leave("error"));      // not again in every tick
        }
        Guard("preview", DecalPreview.Tick);
        Guard("crosshair", () => Crosshair.Tick(client, DecalPreview.Removing && _remove.Marks));
        Guard("tick", TestDecal.Tick);
        Guard("spray", () => Spray.Tick(Place.Down && !MenuOpen));
        if (SaveFeature.On)
            Guard("world", () => WorldStore.Tick(client));
        LoadingScreen.Tick();
        if (_motionLogFailed)
            return;
        try { TestDecal.LogMotion(); }
        catch (Exception ex)
        {
            _motionLogFailed = true;     // diagnostics only: report once, never every frame
            Log.Write($"tick: motion log switched off: {ex}");
        }
    }

    private static void HandleKeys(Session client, IInputDevice? keyboard, IInputDevice? mouse)
    {
        bool editing = DecalPreview.Editing;
        if (editing && (Escape.Pressed || (Copy.Pressed && !Shift.Down)))
        {
            DecalPreview.CancelEdit(Escape.Pressed ? "Escape" : "right click");
            return;
        }
        if (Escape.Pressed)
        {
            DecalMode.Leave("Escape");
            return;
        }
        if (!DecalPreview.Active)
            return;         // content is still being loaded
        if (Copy.Pressed && !Shift.Down)
        {
            if (DecalPreview.Empty)
                DecalPreview.TakeOut();
            else
                DecalPreview.PutAway();
            return;
        }
        foreach (DigitalInput key in ToolKeys)
            if (keyboard?.GetDigitalState(key) == true)
            {
                DecalMode.Leave("another tool was chosen");
                return;
            }
        if (Ctrl.Down && keyboard?.GetDigitalState(KeyboardInputs.V) == true)
        {
            DecalMode.Leave("the game's paste was started");      // both would want the next click
            return;
        }
        if (Ctrl.Down && (Undo.Pressed || Redo.Pressed))
        {
            if (editing)
            {
                // The change is one step that is not done yet.
                if (Undo.Pressed && !DecalPreview.TakeClickBack())
                    DecalPreview.CancelEdit("undo");
            }
            else if (Redo.Pressed)
                TestDecal.Redo(client);
            else if (!DecalPreview.TakeClickBack())
                TestDecal.Undo(client);
            return;
        }
        int notches = (int)MathF.Round(mouse?.GetAnalogState(MouseInputs.VerticalWheel) ?? 0f);
        bool copied = !editing && Copy.Pressed && DecalPreview.CopyAimed();
        int under = Shift.Down ? DecalPreview.PlacedUnderAim : 0;
        bool aims = under > 0, empty = DecalPreview.Empty && !editing;
        // Up and down go through several decals in one place, unless they move a preview that is held.
        bool chooses = under > 1 && _remove.On && !DecalPreview.Held;
        if (chooses && (Up.Pressed || Down.Pressed))
            DecalPreview.Choose(Down.Pressed);
        // With empty hands there is nothing to turn, move or place that Shift could be meant for.
        // While a decal is being changed Shift is only for turning and moving it, also right after that.
        bool removes = _remove.Step(Shift.Down, aims, editing || copied || (!empty && (notches != 0 || Left.Down || Right.Down || (!chooses && (Up.Down || Down.Down)))), Place.Pressed && (aims || !empty));
        if (removes)
            DecalPreview.RemoveAimed();
        else if (_remove.Marks && Hold.Pressed)
        {
            DecalPreview.EditAimed();
            return;
        }
        if (_remove.On || empty)
            return;         // there is no preview to place, hold or change
        if (Place.Pressed)
        {
            DecalPreview.Commit();
            return;
        }

        if (Hold.Pressed)
            DecalPreview.ToggleLock();
        if (notches != 0)
        {
            if (Shift.Down)
                DecalPreview.Rotate(notches * 15f);
            else if (Ctrl.Down)
                DecalPreview.Rotate(notches);
            else if (Alt.Down)
                DecalPreview.Stretch(notches);
            else
                DecalPreview.Resize(notches);
        }
        double now = Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;
        int right = (_right.Step(Right.Down, now) ? 1 : 0) - (_left.Step(Left.Down, now) ? 1 : 0);
        int up = (_up.Step(Up.Down, now) ? 1 : 0) - (_down.Step(Down.Down, now) ? 1 : 0);
        if (right != 0 || up != 0)
            DecalPreview.Nudge(right, up, Shift.Down ? 0.01f : 0.05f);
    }

    private static void AfterUI3DReady(UI3DSessionComponent __instance)
    {
        MovingParts.LookAgain();
        TestDecal.FollowParts();
        if (!DecalPreview.Active)
            return;
        try { DecalPreview.Frame(__instance); }
        catch (Exception ex)
        {
            Log.Write($"Preview: unexpected error: {ex}");
            Guard("preview", () => DecalMode.Leave("error"));
        }
    }

    /// <summary>False keeps the action from the game.</summary>
    private static bool BeforeDispatch(InputControl control, ControlActivation activation)
    {
        // Asked again: when a menu closes with the mouse button held, the game starts that action again before the next tick,
        // and the paint gun would paint. So it would with a click while one of them fades out.
        if (MenuOpen && (DecalWindow.HasInput || Dialog.IsOpen || _window!.ShowCursor))
            return true;        // the wheel, the studio and a question need the mouse and Escape, and the game gets nothing below them
        if (activation is ControlActivation.End or ControlActivation.Cancel)
            return Withheld.Count == 0 || !Withheld.Remove(control);
        if (!DecalMode.On)
        {
            if (Withheld.Count == 0)
                return true;
            if (activation == ControlActivation.ValueChange)
                return !Withheld.Contains(control);
            Withheld.Remove(control);
            return true;
        }
        if (!PreviewInput.KeepFromGame(control.Inputs.AsSpan(), Captured, Modifiers, WithCtrl, Ctrl.Down || control.Inputs.AsSpan().Contains((InputId)Ctrl.Input)))
            return true;
        if (activation == ControlActivation.Start)
            Withheld.Add(control);
        return false;
    }

    private static void BeforeDecalSessionUnloaded()
    {
        Guard("unload", DecalMode.SessionUnloading);
        Crosshair.Forget();
        Guard("unload", DecalWindow.CloseNow);
        DecalWindow.HasClosed();        // also if the game drops its screens without telling them
        Guard("unload", () => TestDecal.SessionUnloading(Sessions.Client));
        Withheld.Clear();
    }

    private static void Guard(string what, Action action)
    {
        try { action(); }
        catch (Exception ex) { Log.Write($"{what}: unexpected error: {ex}"); }
    }
}
