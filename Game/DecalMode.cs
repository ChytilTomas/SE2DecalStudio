using System.Collections;
using System.Collections.Concurrent;
using System.Reflection;
using Avalonia.Controls;
using Keen.Game2.Client.GameSystems.PlayerControl.PlayerInput.InputHandlers;
using Keen.Game2.Client.GameSystems.Toolbars.PaintTool;
using Keen.Game2.Client.UI.Library.Controls.ControlHints;
using Keen.Game2.Client.UI.Library.Controls.QuickMenu;
using Keen.Game2.Client.UI.Library.Controls.RadialMenu;
using Keen.Game2.Client.WorldObjects.Tools;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.Game2.Simulation.WorldObjects.Tools;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.Core.Input;
using Keen.VRage.Core.Render;
using Keen.VRage.DCS.Components;
using Keen.VRage.Input;
using Keen.VRage.Library.Collections;
using Keen.VRage.Library.Definitions;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Utils;
using SE2Core;
using SE2DecalStudio.Content;
using SE2DecalStudio.Ui;

namespace SE2DecalStudio.Game;

/// <summary>
/// Decals as a second mode of the game's own paint gun. Its R wheel gets a "Decals" slice; in decal mode the same wheel
/// and the same legend at the bottom of the screen show the decal actions instead of the colours. The mode ends with
/// Escape, with "Back to Paint" on the wheel, or when the paint gun is put away. Main thread only, except On.
/// </summary>
internal static class DecalMode
{
    private const string WheelPicture = "color wheel", ShadePicture = "color shade";
    private const string PaintGunRender = "Keen.Game2.Client.WorldObjects.Tools.PaintToolRenderComponent";

    private static MethodBase? _refreshLegend, _hideBrush;
    private static FieldInfo? _definition, _paintTool, _wheelContent, _wheelLayer;
    private static PropertyInfo? _hintList;

    private static PaintToolInputHandlerComponent? _gun;        // the paint gun in the player's hands
    private static volatile bool _on;
    private static bool _openStudio, _studioSeen, _legendHeld, _legendEmpty, _legendEditing;
    private static Entity? _aimedGrid;                          // when the wheel was opened
    private static (bool Asks, Entity? Grid) _removeAll;        // chosen on the wheel, to be asked about: of this grid, or without one of the world
    private static uint? _colorBefore;                          // while any colour can be chosen on the wheel
    private static bool _ownBefore;                             // it was that of the decal that is being changed

    // The slices of the wheel that is open. The game's own classes, so that the wheel draws them like its own.
    private static readonly Dictionary<BaseRadialMenuPanel, (WheelAction Action, ColorHSV Color)> Slices = new(ReferenceEqualityComparer.Instance);
    private static readonly ConcurrentDictionary<string, string> Icons = new();     // icon id -> picture that is ready
    private static int _iconsStarted;

    /// <summary>The brush asks from a job thread.</summary>
    public static bool On => _on;

    public static void Declare(Feature f)
    {
        f.Postfix(typeof(PaintToolInputHandlerComponent), "UpdateHints", typeof(DecalMode), nameof(AfterLegendFilled), args: [typeof(ControlHintsLayer)]);
        f.Prefix(typeof(ToolInputHandlerBaseComponent), "OnBeforeRemovedFromScene", typeof(DecalMode), nameof(BeforeToolRemoved));
        f.Postfix(typeof(PaintToolMenuScreenViewModel), "CreateQuickMenuData", typeof(DecalMode), nameof(AfterWheelMade));
        f.Prefix(typeof(PaintToolMenuScreenViewModel), "SelectionChanged", typeof(DecalMode), nameof(BeforeWheelChoice));
        f.Postfix(typeof(PaintToolMenuScreenViewModel), "SelectionChanged", typeof(DecalMode), nameof(AfterWheelChoice));
        // The paint brush would lie over the decal. Skips only the drawing of that brush, only in decal mode.
        f.Prefix(PaintGunRender, "UpdateBrush", typeof(DecalMode), nameof(BeforeBrushDrawn));
        _hideBrush = f.NeedMethod(PaintGunRender, "OnDisabled");
        _refreshLegend = f.NeedMethod(typeof(ToolInputHandlerBaseComponent), "UpdateHints", args: []);
        _definition = f.NeedField(typeof(PaintToolInputHandlerComponent), "_definition");
        _paintTool = Bind.Field(typeof(PaintToolInputHandlerComponent), "_paintToolControllable", out _);     // without it placing has no spray
        _hintList = Bind.Property(typeof(ControlHintsLayer), "Hints", out _);      // without it "Decals" is an entry of its own
    }

    /// <summary>The middle of the wheel. Without it the paint gun's own colours still work.</summary>
    public static void DeclareAnyColor(Feature f)
    {
        f.Postfix(typeof(RadialMenu), "Draw", typeof(DecalMode), nameof(AfterWheelDrawn));
        _wheelContent = f.NeedField(typeof(RadialMenu), "_parent");
        _wheelLayer = f.NeedField(typeof(RadialMenu), "_viewModel");
    }

    // ---- The mode

    private static void Enter()
    {
        _on = true;
        _openStudio = !_studioSeen;     // the first time there is nothing chosen yet
        Log.Write("Mode: decals.");
        RefreshLegend();
    }

    public static void Leave(string reason)
    {
        if (!_on)
            return;
        (_on, _openStudio, _aimedGrid, _removeAll) = (false, false, null, default);
        Log.Write($"Mode: paint ({reason}).");
        try
        {
            Dialog.Close();
            TakeColorBack();
            DecalPreview.End(reason);
        }
        finally
        {
            Spray.Stop();
            RefreshLegend();
        }
    }

    /// <summary>A decal was placed.</summary>
    public static void Placed()
    {
        if (_gun != null && _paintTool?.GetValue(_gun) is PaintToolControllableComponent tool)
            Spray.Start(tool);
    }

    /// <summary>Every client scene tick.</summary>
    /// <param name="menuOpen">The wheel, the studio or any other screen has the mouse.</param>
    public static void Tick(Session client, bool menuOpen)
    {
        if (!_on)
            return;
        if (!Hooks.PaintGunFeature.On || _gun == null)
        {
            Leave("no paint gun");      // its hooks were switched off after an error, or it is gone
            return;
        }
        if (menuOpen)
            return;
        Dialog.Tick();
        if (_removeAll.Asks)
            AskToRemoveAll(client);
        TakeColorBack();            // the wheel was closed without a choice
        if (!DecalPreview.Active)
        {
            if (CurrentContent.Shown != null)
                DecalPreview.Begin(client);
            else if (CurrentContent.Error == null)
                return;         // still being loaded; after an error the studio must open, to choose something else
        }
        else if (DecalPreview.ControlChanged)
        {
            Leave("the player took or left a seat, or changed tool");
            return;
        }
        if (_openStudio && DecalPreview.Settled)     // what is in hand must be complete: closing goes back to it
        {
            (_openStudio, _studioSeen) = (false, true);
            DecalWindow.Open(client);
        }
        if (_legendHeld != DecalPreview.Held || _legendEmpty != DecalPreview.Empty || _legendEditing != DecalPreview.Editing)
            RefreshLegend();
    }

    /// <summary>The world is being closed.</summary>
    public static void SessionUnloading()
    {
        _gun = null;
        Slices.Clear();
        Spray.Forget();     // first: there is no gun left to stop
        Leave("session unloading");
    }

    private static void BeforeToolRemoved(ToolInputHandlerBaseComponent __instance)
    {
        if (!ReferenceEquals(__instance, _gun))
            return;
        _gun = null;        // first: its legend is about to go
        if (_on)
            DecalWindow.CloseNow();
        Leave("the paint gun was put away");
    }

    // ---- The legend at the bottom of the screen

    private static void RefreshLegend()
    {
        if (_gun != null)
            _refreshLegend!.Invoke(_gun, null);
    }

    private static void AfterLegendFilled(PaintToolInputHandlerComponent __instance, ControlHintsLayer hints)
    {
        if (!ReferenceEquals(_gun, __instance))
        {
            _gun = null;
            Leave("another paint gun was taken");
            _gun = __instance;
            PrepareIcons();
        }
        InputActionDefinition menu = ((PaintToolInputHandlerDefinition)_definition!.GetValue(__instance)!).OpenQuickSelectMenu;
        if (!_on)
        {
            NameQuickMenu(hints, menu);
            return;
        }
        (_legendHeld, _legendEmpty, _legendEditing) = (DecalPreview.Held, DecalPreview.Empty, DecalPreview.Editing);
        hints.Clear();
        hints.AddAction(new BoundActionHint(menu, "Decal Menu"));
        if (_legendEditing)
        {
            hints.AddAction(new KeyHint("Apply", Key(Hooks.Place)));
            hints.AddAction(new KeyHint("Cancel", Key(Hooks.Copy), Key(Hooks.Escape)));
        }
        else
        {
            if (!_legendEmpty)
                hints.AddAction(new KeyHint("Place", Key(Hooks.Place)));
            hints.AddAction(new KeyHint(_legendEmpty ? "Take Decal" : "Put Away", Key(Hooks.Copy)));
            hints.AddAction(new KeyHint("Delete", With(Hooks.Shift, Hooks.Place)));
            hints.AddAction(new KeyHint("Copy", With(Hooks.Shift, Hooks.Copy)));
            hints.AddAction(new KeyHint("Edit", With(Hooks.Shift, Hooks.Hold)));
        }
        if (!_legendEmpty || _legendEditing)
        {
            hints.AddAction(new KeyHint("Resize", new AnalogControl(MouseInputs.VerticalWheel)));
            hints.AddAction(new KeyHint("Rotate", WheelWith(Hooks.Shift)));
            hints.AddAction(new KeyHint("Rotate 1°", WheelWith(Hooks.Ctrl)));
            hints.AddAction(new KeyHint("Width", WheelWith(Hooks.Alt)));
            hints.AddAction(new KeyHint(!_legendHeld ? "Hold in Place" : _legendEditing ? "Move by Mouse" : "Let Go", Key(Hooks.Hold)));
        }
        if (_legendHeld)
            hints.AddAction(new KeyHint("Move", Key(Hooks.Left), Key(Hooks.Up), Key(Hooks.Down), Key(Hooks.Right)));
        if (_legendEditing)
            return;
        hints.AddAction(new KeyHint("Undo", With(Hooks.Ctrl, Hooks.Undo)));
        hints.AddAction(new KeyHint("Redo", With(Hooks.Ctrl, Hooks.Redo)));
        hints.AddAction(new KeyHint("Back to Paint", Key(Hooks.Escape)));

        static InputControl Key(Hooks.Button button) => new DigitalControl(button.Input);
        static InputControl With(Hooks.Button modifier, Hooks.Button button) => new DigitalCompositeInputControl(new DigitalControl(button.Input), Key(modifier));
        static InputControl WheelWith(Hooks.Button modifier) => new AnalogCompositeInputControl(new AnalogControl(MouseInputs.VerticalWheel), Key(modifier));
    }

    /// <summary>The game's own entry for the wheel also says what is new on it: "Quick Menu / Decals".</summary>
    private static void NameQuickMenu(ControlHintsLayer hints, InputActionDefinition menu)
    {
        var entries = _hintList?.GetValue(hints) as IList;
        for (int i = 0; i < entries?.Count; i++)
        {
            if (entries[i] is not ControlHint { Action: BoundActionHint own } entry || !ReferenceEquals(own.InputAction, menu))
                continue;
            entries.RemoveAt(i);
            entries.Insert(i, new ControlHint(new BoundActionHint(menu, $"{own.Name} / {DecalWheel.EntryLabel}"), entry.InputControls));
            return;
        }
        hints.AddAction(new BoundActionHint(menu, DecalWheel.EntryLabel));
    }

    /// <summary>A legend entry for this plugin's own keys, which are not actions of the game.</summary>
    private sealed class KeyHint : ActionHint
    {
        private readonly List<InputControl> _keys;

        public KeyHint(string name, params InputControl[] keys)
        {
            (Name, InlineModifiers) = (name, true);     // always visible, with the modifier's icon next to the wheel's
            _keys = [.. keys];
        }

        protected override List<InputControl> GetBoundControls(ActionControlMapping actionControlMappings) => _keys;
    }

    // ---- The wheel

    private static void AfterWheelMade(PaintToolPerPlayerData paintData, ref QuickMenuData __result)
    {
        Slices.Clear();
        if (_on)
        {
            _aimedGrid = DecalPreview.Grid;
            __result = new QuickMenuData { RootMenu = Menu(paintData, DecalWheel.Items(DecalPreview.Orientation, DecalPreview.Projection, CurrentContent.Drawable != null, TestDecal.CountOn(_aimedGrid), TestDecal.Count, DecalPreview.Editing)) };
            return;
        }
        var slices = new MergeableList<BaseRadialMenuPanel>();
        foreach (BaseRadialMenuPanel slice in __result.RootMenu.Panels)
            slices.Add(slice);
        BaseRadialMenuPanel entry = Slice(new BaseRadialMenuPanel(), DecalWheel.EntryLabel, DecalWheel.EntryIcon, true);
        slices.Add(entry);
        Slices.Add(entry, (WheelAction.Studio, default));
        __result.RootMenu = new RadialMenuData(slices, new BaseRadialMenuPanel());
    }

    private static RadialMenuData Menu(PaintToolPerPlayerData paint, IEnumerable<WheelItem> items)
    {
        var slices = new MergeableList<BaseRadialMenuPanel>();
        foreach (WheelItem item in items)
        {
            if (item.Action == WheelAction.Return)
            {
                var look = Singleton<DefinitionManager>.Instance.GetConfiguration<RadialMenuAvaloniaConfiguration>();
                slices.Add(new ReturnRadialMenuPanel(look.QuickMenuReturnIcon, look.QuickMenuReturnHoverIcon));
            }
            else if (item.Action == WheelAction.Color)
                slices.Add(Colors(paint, item));
            else if (item.Inside != null)
                slices.Add(Slice(new SubmenuRadialMenuPanel(Menu(paint, item.Inside), null, null), item.Label, item.Icon, item.Enabled));
            else
            {
                BaseRadialMenuPanel slice = Slice(new BaseRadialMenuPanel(), item.Label, item.Icon, item.Enabled);
                slices.Add(slice);
                Slices.Add(slice, (item.Action, default));
            }
        }
        return new RadialMenuData(slices, new BaseRadialMenuPanel());
    }

    /// <summary>The paint gun's palette, for the decal. The slice shows the decal's colour now.</summary>
    private static BaseRadialMenuPanel Colors(PaintToolPerPlayerData paint, WheelItem item)
    {
        var look = Singleton<DefinitionManager>.Instance.GetConfiguration<RadialMenuAvaloniaConfiguration>();
        var slices = new MergeableList<BaseRadialMenuPanel> { new ReturnRadialMenuPanel(look.QuickMenuReturnIcon, look.QuickMenuReturnHoverIcon) };
        foreach (ColorHSV color in paint.Palette)
        {
            var slice = new ColorRadialMenuPanel(color);
            slices.Add(slice);
            Slices.Add(slice, (WheelAction.Color, color));
        }
        uint now = CurrentContent.Drawable?.Color ?? 0xFFFFFFFF;
        return new PaintToolColorSubMenu(new RadialMenuData(slices, new BaseRadialMenuPanel()), new ColorSRGB((byte)(now >> 16), (byte)(now >> 8), (byte)now).ToHSV())
        {
            DisplayName = item.Label, IsEnabled = item.Enabled,
        };
    }

    /// <summary>Adds any colour to the wheel's colours. Every wheel of the game comes here, for each of its levels.</summary>
    private static void AfterWheelDrawn(RadialMenu __instance)
    {
        if (_wheelContent!.GetValue(__instance) is not Grid { Children: [var hovered, ..] } content || _wheelLayer!.GetValue(__instance) is not RadialMenuViewModel layer)
            return;
        Control? middle = layer.RadialMenuPanels.Any(p => p != null && Slices.TryGetValue(p, out var slice) && slice.Action == WheelAction.Color) ? AnyColor(layer) : null;
        if (hovered.IsVisible == (middle != null))
            hovered.IsVisible = middle == null;         // the name of the slice under the mouse is there otherwise
        if (middle == null)
        {
            TakeColorBack();                            // the player went back a level
            return;
        }
        __instance.ClipToBounds = false;                // OK is beside the wheel
        content.Children.Add(middle);                   // the game takes it out again with the slices
    }

    private static Control? AnyColor(RadialMenuViewModel layer)
    {
        if (CurrentContent.Drawable is not { Color: { } now } || !Icons.TryGetValue(WheelPicture, out string? wheel) || !Icons.TryGetValue(ShadePicture, out string? shade))
            return null;
        var done = new BaseRadialMenuPanel();
        Slices.Add(done, (WheelAction.ColorDone, default));
        if (_colorBefore == null)
            (_colorBefore, _ownBefore) = (now, DecalPreview.HasOwnContent);
        return new WheelColors(new Image { Source = DecalTexture.ForWindow(wheel) }, new Image { Source = DecalTexture.ForWindow(shade) }, now,
            color => Hooks.PaintGunFeature.Run(() =>
            {
                if (_colorBefore != null)           // not while the wheel is closing
                    Recolor(color, 200);
            }), () => layer.SelectedItem = done);
    }

    /// <summary>The decal shows a colour while the player looks for one, but only OK keeps it.</summary>
    private static void TakeColorBack()
    {
        if (_colorBefore is not { } before)
            return;
        _colorBefore = null;
        if (CurrentContent.Drawable?.Color == before)
            return;
        Log.Write("Mode: no OK on the wheel, the colour goes back.");
        Recolor(before & 0xFFFFFF, 0);
        if (_ownBefore && DecalPreview.Editing)
            DecalPreview.WantOwnContent();
    }

    private static BaseRadialMenuPanel Slice(BaseRadialMenuPanel slice, string label, string icon, bool enabled)
    {
        (slice.DisplayName, slice.IsEnabled) = (label, enabled);
        if (Icons.TryGetValue(icon, out string? picture))
            slice.Icon = slice.HoverIcon = DecalTexture.HandleForWindow(picture);
        return slice;
    }

    /// <summary>
    /// Takes our slices out before the game looks at them: it would make a decal's colour the colour of the paint gun.
    /// What it gets instead only closes the wheel.
    /// </summary>
    private static void BeforeWheelChoice(ref BaseRadialMenuPanel? panel, out (WheelAction Action, ColorHSV Color)? __state)
    {
        __state = null;
        if (panel == null || !Slices.TryGetValue(panel, out var slice))
            return;
        __state = slice;
        if (slice.Action is WheelAction.Color or WheelAction.ColorDone)
            _colorBefore = null;        // chosen: nothing to take back
        panel = new BaseRadialMenuPanel();
    }

    private static void AfterWheelChoice((WheelAction Action, ColorHSV Color)? __state)
    {
        if (__state is not var (action, color) || _gun == null)
            return;
        if (!_on)
        {
            Enter();
            return;
        }
        if (action is WheelAction.Color or WheelAction.ColorDone or WheelAction.Align or WheelAction.Project or WheelAction.Reset)
            DecalPreview.TakeOut();         // these are about the decal in hand
        switch (action)
        {
            case WheelAction.Studio: _openStudio = true; break;     // when the wheel has closed
            case WheelAction.Color:
                ColorSRGB c = color.ToSRGB();
                Recolor((uint)(c.R << 16 | c.G << 8 | c.B), 0);
                break;
            case WheelAction.ColorDone: Log.Write($"Mode: colour {TextSpec.FormatColor(CurrentContent.Wanted.Color ?? 0)}, from the middle of the wheel."); break;
            case WheelAction.Paint: Leave("chosen on the wheel"); break;
            case WheelAction.Align: DecalPreview.SwitchOrientation(); break;
            case WheelAction.Project: DecalPreview.SwitchProjection(); break;
            case WheelAction.Reset: DecalPreview.Reset(); break;
            case WheelAction.Apply: DecalPreview.ApplySoon(); break;
            case WheelAction.CancelEdit: DecalPreview.CancelEdit("chosen on the wheel"); break;
            // When the wheel has closed, too.
            case WheelAction.RemoveHere: _removeAll = (_aimedGrid != null, _aimedGrid); break;
            case WheelAction.RemoveAll: _removeAll = (true, null); break;
        }
        _aimedGrid = null;
    }

    /// <summary>Many decals at once only go if the player says so.</summary>
    private static void AskToRemoveAll(Session client)
    {
        Entity? grid = _removeAll.Grid;
        _removeAll = default;
        int count = grid != null ? TestDecal.CountOn(grid) : TestDecal.Count;
        if (count == 0)
            return;
        string? name = grid == null ? null : BlueprintScan.Tidy(grid.TryGet<CubeGridComponent>()?.DisplayName.ToString());
        try
        {
            Dialog.Ask(client, "Remove decals?", DecalWheel.RemoveQuestion(count, name), "Remove", () =>
            {
                if (grid != null)
                    TestDecal.RemoveOn(grid);
                else
                    TestDecal.RemoveAll();
            });
            Log.Write($"Mode: asks before removing {count} decal(s) {(name != null ? $"on \"{name}\"" : "of the world")}.");
        }
        catch (Exception ex)
        {
            Log.Write($"Mode: the question could not be shown, so nothing is removed: {ex}");
            WorldStore.Tell("The decals were not removed: the game could not show the question.");
        }
    }

    /// <param name="delay">While the mouse is still moving over the colours.</param>
    private static void Recolor(uint rgb, int delay)
    {
        if (CurrentContent.Recolor(rgb, DecalPreview.Factor, delay) is not { } request)
            return;
        DecalWindow.ContentChanged(request);
        if (delay == 0)
            Log.Write($"Mode: colour {TextSpec.FormatColor(rgb | 0xFF000000)}.");
    }

    /// <summary>Makes the pictures of the wheel in the background, when the player first takes a paint gun. Without them it shows words only.</summary>
    private static void PrepareIcons()
    {
        if (Interlocked.Exchange(ref _iconsStarted, 1) != 0)
            return;
        Task.Run(() =>
        {
            try
            {
                foreach (string id in DecalWheel.Icons)
                {
                    Raster picture = IconRaster.Square(IconPack.Find(id)!.Path, 128, 0xFFFFFFFF);
                    DecalTexture.WriteForWindow(picture);
                    Icons[id] = picture.Id;
                }
                Crosshair.Prepare();
                foreach (var (name, picture) in new[] { (WheelPicture, ColorWheel.Wheel()), (ShadePicture, ColorWheel.Shade()) })
                {
                    DecalTexture.WriteForWindow(picture);
                    Icons[name] = picture.Id;
                }
            }
            catch (Exception ex) { Log.Write($"Wheel: icons not made: {ex}"); }
        });
    }

    // ---- The brush (job thread)

    private static bool BeforeBrushDrawn(object __instance)
    {
        if (!_on)
            return true;
        _hideBrush!.Invoke(__instance, null);
        return false;
    }
}
