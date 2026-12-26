using System.Diagnostics;
using System.Globalization;
using Keen.Game2.Client.UI.Helpers;
using Keen.Game2.Client.GameSystems.PlayerControl;
using Keen.Game2.Client.GameSystems.UI3D;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.Core.Render;
using Keen.VRage.Core.Render.Materials;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Utils;
using Keen.VRage.Render.Contracts;
using Keen.VRage.Render.EngineComponents;
using SE2Core;
using SE2DecalStudio.Content;

namespace SE2DecalStudio.Game;

/// <summary>
/// The live preview: one temporary decal that follows the player's aim while the paint gun is in decal mode. Placing
/// leaves it in the player's hands, with its size and rotation, for the next one.
///
/// It is a real decal, made from the same Placement that placing then uses, so it looks exactly like the
/// result. A wrapped one consists of several, one for each box of the Placement. It is a child of the target grid's render root (moves with the grid without lag) but never
/// enters TestDecal's ledger. Only its transform, size or texture change while it moves; a new decal is
/// made only when the target grid changes.
/// Frame() runs once per frame after the camera is final and before the renderer takes the frame: aiming
/// earlier would use last frame's camera with this frame's grid, which shakes at speed.
/// The outline and text are redrawn by the game's own world-space UI and leave nothing behind.
/// </summary>
internal static partial class DecalPreview
{
    private const float MinCovered = 0.2f;
    private const float WhollyCovered = 0.85f;     // a few points always miss at grooves and holes
    private const int RecheckFrames = 10, RecheckWrapFrames = 30;
    private const double RestSeconds = 0.2;         // then a wrapped preview is finished
    // Texture files in the game's Temp folder, which stay until the next start: from the first on smaller ones, from the second on only a click makes them.
    private const long ManyBytes = 1L << 30, MaxBytes = 1L << 31;
    private const string Duplicate = "Placed";        // right after a click, until the player aims elsewhere
    private const float Steady = 0.001f;        // aim changes below 1 mm are noise

    private const float SteadyUp = 0.003f;      // and turns below 0.2 degrees
    // A large picture that is finished is not taken apart again by a hand that trembles.
    private const float Large = 2f, LargeSteady = 0.004f, LargeSteadyUp = 0.008f;     // metres; of its size; about 0.5 degrees

    private static readonly ColorSRGB Bad = new(255, 60, 50), Partial = new(255, 205, 60);
    private static readonly Action<Entity> GridLeaving = OnGridLeaving;
    private static readonly PreviewAdjust Adjust = new();

    private static Session? _client;
    private static object? _controlled;         // the character, seat or tool the player had at the start
    private static TestDecalSettings _settings = new();
    private static CurrentContent.Ready _content = null!;     // while Active
    private static bool _placeWhenReady;        // clicked while the content was still being made
    private static (TestDecal.PlacedDecal Decal, TestDecal.Patch Patch)? _copied;      // until its content is loaded
    private static bool _measuredAgain;         // for this click, because a block had changed
    private static bool _confirmed;             // for this click: the planes were measured again, over several frames
    private static bool _locked, _lockedByClick;
    private static bool _overhangs;             // can be placed, but a part of it will not show
    private static string? _problem;
    private static string _label = "";

    // What is aimed at. Grid is watched while it is set, so that nothing outlives it.
    private static Entity? _grid;
    private static RootEntity _root;
    private static Vector3 _position, _normal, _up;      // _up: the picture's top at rotation 0
    private static bool _carried;               // _up came over an edge and is not the one closest to upright
    private static string _aimed = "";
    private static Placement? _placement;
    private static bool _moved;                 // since it was measured
    private static int _measuredVersion, _framesSinceMeasure;
    private static long _measuredAt, _restingSince;
    private static double _measureTook;         // milliseconds

    // Measuring a large wrapped one takes longer than a frame has: it goes on in the next ones, and what was measured last is shown until then.
    private const double Slice = 5, RestSlice = 8, ClickSlice = 14;     // milliseconds of a frame: while it moves, to finish one at rest, and while a click waits for it
    private static Placement.Measuring? _measuring;
    private static bool _recheck;               // it is only about whether the hull has changed
    private static double _measuringTook, _finishTook;
    private static long _pauseAt;
    private static readonly Func<bool> Pause = static () => Stopwatch.GetTimestamp() >= _pauseAt;
    private static void PauseAfter(double milliseconds) => _pauseAt = Stopwatch.GetTimestamp() + (long)(milliseconds * Stopwatch.Frequency / 1000);
    /// <summary>What was measured last is not what the player sees now.</summary>
    private static bool Outdated => _moved || _measuredVersion != Adjust.Version || (_measuring != null && !_recheck);
    private static WrapMasks? _masks;           // for _placement, or for one before it
    private static bool _manyLogged, _fullLogged;
    private static LiveMasks? _live;            // while it moves, and until those are loaded

    /// <summary>One temporary decal, and exactly what the renderer was last told about it.</summary>
    private sealed class Shown
    {
        public DecalEntity Decal;
        public DecalMaterialDefinition? Material;
        /// <summary>The picture it shows, also if some of that is left out while it moves.</summary>
        public DecalTexture? Picture;
        public RelativeTransform Local;
        public Vector3 Size;
        public float FalloffZ;
        public DecalFlags Surfaces;
        /// <summary>It belongs to the placed decal that is being changed.</summary>
        public bool Lent;
    }

    // The preview: one for each box of the placement.
    private static readonly List<Shown> Decals = [];
    private static RenderId _shownRoot;

    private static Stats _stats = new();

    // The highlight of the placed decal that Shift is held on: like the game's own on things that can be used, a yellow that comes and goes every three seconds.
    private const double Pulse = 3;
    private const float Faint = 0.04f, Strong = 0.24f, Above = 0.02f;       // opacity; metres above the surface
    private const int MostAreas = 1000;
    private static TestDecal.PlacedDecal? _marked;
    private static int _markedGone, _markedMoves;
    private static long _markedSince;
    private static Vector3[] _corners = [];     // four for each part, in the space of its grid
    private static bool _deep;                  // the marked one lies on panels and frames, which would hide a flat marking
    private static bool _shaped;                // to where its picture has something
    private static string? _keys, _choice;      // below that decal
    private static (int Index, int Count) _choiceOf;

    /// <summary>The preview is hidden, and the placed decal under the crosshair is marked instead.</summary>
    public static bool Removing
    {
        get => _removing;
        set
        {
            _removing = value;
            if (!value)
                _chosen = null;
        }
    }
    private static bool _removing;
    /// <summary>How many there are. Casts a ray.</summary>
    public static int PlacedUnderAim => Active && _edit == null ? Stack().Count : 0;

    public static bool Active => _client != null;
    /// <summary>Nothing in the player's hands: the decal was put away, with its size and rotation.</summary>
    public static bool Empty { get; private set; }
    /// <summary>Held in place on the grid instead of following the aim.</summary>
    public static bool Held => _locked;
    /// <summary>The preview has taken over the content that is ready, and its size belongs to it.</summary>
    public static bool Settled => !CurrentContent.Busy && _copied == null && _edit is null or { Content: not null } && (!Active || ReferenceEquals(_content, CurrentContent.Shown));
    /// <summary>The grid aimed at.</summary>
    public static Entity? Grid => _grid;
    public static DecalOrientation Orientation => _settings.Orientation;
    public static DecalProjection Projection => _settings.Projection;

    // ---- Player actions (client scene tick)

    public static void Begin(Session client)
    {
        if (CurrentContent.Shown is not { } content)
        {
            Log.Write("Preview: not started, the textures are still being loaded.");
            return;
        }
        (_client, _content) = (client, content);
        _settings = TestDecalSettings.Load();
        Adjust.Start(content.Content.Width, content.Content.Height);
        (_locked, _placeWhenReady, _problem, _label, _stats) = (false, false, null, "", new Stats());
        Empty = false;
        _controlled = Controlled(client);
        Log.Write($"Preview: started | {content.Content.Kind} \"{content.Content.Name}\" | {Describe()} | {_settings}");
    }

    /// <summary>Whether the player took or left a seat, or changed to a tool with its own controls, since the start.</summary>
    public static bool ControlChanged => _client != null && !ReferenceEquals(_controlled, Controlled(_client));

    private static object? Controlled(Session client) =>
        client.SessionComponents.TryGet<ClientPlayersSessionComponent>()?.LocalPlayerController?.GetTopControllable();

    /// <summary>Ends the preview and removes everything it made. Safe to call at any time.</summary>
    public static void End(string reason)
    {
        if (!Active)
            return;
        _copied = null;
        try
        {
            CancelEdit(reason);
            Release();
        }
        finally
        {
            (_client, _controlled) = (null, null);
            Removing = Empty = false;
            (_marked, _chosen, _corners, _edit) = (null, null, [], null);
            AskewPictures.Drop();
            GlowingParts.Forget();
            _stats.LeftOut = _live?.Drawn ?? 0;
            if (_live != null)
                TestDecal.Retire(_live);        // the renderer may still draw the last frame with them
            _live = null;
        }
        Log.Write($"Preview: ended ({reason}) | {_stats}");
        _stats = new();         // they know the ship it was on last, and with it the world
    }

    /// <summary>The hands are empty then, but decal mode goes on.</summary>
    public static void PutAway()
    {
        if (!Active || Empty)
            return;
        Empty = true;
        (_placeWhenReady, _measuredAgain, _locked, _problem) = (false, false, false, null);
        (_placement, _measuring) = (null, null);
        DropMasks();
        HideDecal();
        Log.Write($"Preview: put away | {Describe()}");
    }

    /// <summary>The same decal again.</summary>
    public static void TakeOut()
    {
        if (!Active || !Empty)
            return;
        (Empty, _label) = (false, "");
        Log.Write($"Preview: in hand again | {Describe()}");
    }

    public static void Resize(int steps) { Adjust.Scale(steps); _stats.Sized++; }
    public static void Stretch(int steps) { Adjust.Stretch(steps); _stats.Stretched++; }
    public static void Rotate(float degrees) { Adjust.Rotate(degrees); _stats.Rotated++; }
    /// <summary>The player's, or before the first preview the content's own.</summary>
    public static (float Width, float Height) Size =>
        Adjust.Width <= 0f && CurrentContent.Latest is { } made ? (made.Content.Width, made.Content.Height) : (Adjust.Width, Adjust.Height);
    /// <summary>How much larger than its normal size.</summary>
    public static float Factor => Adjust.Factor;
    public static int SizeVersion => Adjust.Version;
    public static void SetSize(float width, float height) => Adjust.SetSize(width, height);
    public static void ResetSize() => Adjust.ResetSize();
    public static void RestoreShape() => Adjust.RestoreShape();
    public static PreviewAdjust.State KeepSize() => Adjust.Keep();
    /// <summary>Together with the content it belonged to, after that was restored.</summary>
    public static void RestoreSize(PreviewAdjust.State kept)
    {
        Adjust.Restore(kept);
        if (Active)
            (_content, _label) = (CurrentContent.Shown!, "");
    }
    public static void Reset()
    {
        if (_edit is { } edit)
        {
            ResetEdit(edit);
            return;
        }
        Adjust.Reset();
        if (_carried && _grid != null)      // also one that is held
            (_up, _moved, _measuring) = (UpFor(_grid.Data.GetWorldTransform(), _normal, Camera(), null), true, null);
        _carried = false;
        _stats.Resets++;
    }

    /// <summary>Switches between upright for the engineer and in line with the grid. Also turns a preview that is held.</summary>
    public static void SwitchOrientation()
    {
        DecalOrientation other = _settings.Orientation == DecalOrientation.Engineer ? DecalOrientation.Surface : DecalOrientation.Engineer;
        SetChoice(s => s.Orientation = other);
        _carried = false;
        if (_grid != null)
            (_up, _moved, _measuring) = (UpFor(_grid.Data.GetWorldTransform(), _normal, Camera(), null), true, null);
        _label = "";
        Log.Write($"Preview: now {_settings.Orientation} aligned | {Describe()}");
    }

    /// <summary>Remembers a choice, unless it is only about the decal that is being changed.</summary>
    private static void SetChoice(Action<TestDecalSettings> choice)
    {
        if (_edit != null)
            choice(_settings);
        else
            _settings.Remember(choice);
    }

    /// <summary>Switches between flat projection and wrapping. Position, size and rotation stay.</summary>
    public static void SwitchProjection() => Project(_settings.Projection == DecalProjection.Flat ? DecalProjection.Wrap : DecalProjection.Flat);

    private static void Project(DecalProjection projection)
    {
        if (_settings.Projection == projection)
            return;
        SetChoice(s => s.Projection = projection);
        (_placement, _measuring, _label) = (null, null, "");
        Log.Write($"Preview: now {(projection == DecalProjection.Wrap ? "wrapped over edges" : "flat projection")} | {Describe()}");
    }

    /// <summary>Takes a copy of the placed decal under the crosshair into the player's hands, with its size and rotation.</summary>
    /// <returns>Whether there is one.</returns>
    public static bool CopyAimed()
    {
        if (!Active)
            return false;
        if (Aimed() is not { } aimed)
        {
            Log.Write("Copy: no decal under the crosshair.");
            return false;
        }
        (TestDecal.PlacedDecal decal, TestDecal.Patch patch) = (aimed.Decal, aimed.Patch);
        _placeWhenReady = false;
        Empty = false;
        if (_locked)
            ToggleLock();
        ContentRequest request = ContentRequest.For(decal.Record, decal.Asset);
        CurrentContent.Want(request);
        DecalWindow.PickedUp(request);
        _copied = (decal, patch);
        Log.Write($"Copy: decal id={decal.Id} {decal.Record.Kind} \"{decal.Record.Name}\" {decal.Size.X:0.00} x {decal.Size.Y:0.00} m{(decal.Wrapped ? $", wrapped over {decal.Patches.Count(p => !p.Destroyed)} surface(s)" : "")}");
        Project(decal.Wrapped ? DecalProjection.Wrap : DecalProjection.Flat);
        return true;
    }

    /// <summary>The copy's content is loaded and has its size; now the same rotation, as the player sees it.</summary>
    /// <param name="patch">The part that was aimed at.</param>
    private static void TurnLike(TestDecal.PlacedDecal decal, TestDecal.Patch patch)
    {
        if (decal.Destroyed || CurrentContent.Error != null)
            return;
        _carried = false;       // its rotation is counted from upright
        RelativeTransform lies = patch.InGrid;
        Vector3 normal = -lies.Orientation.GetForward();
        normal.Normalize();
        Vector3 up = UpFor(decal.Grid.Data.GetWorldTransform(), normal, Camera(), null), top = Placement.Up(lies);
        if (patch.Skew?.ToBox(System.Numerics.Vector2.UnitY) is { } turned)
        {
            top = Placement.Right(lies) * (turned.X * patch.Size.X) + top * (turned.Y * patch.Size.Y);
            top.Normalize();
        }
        Adjust.Rotate(DecalUp.Turned(ToNumerics(up), ToNumerics(normal), ToNumerics(top)) - Adjust.Rotation);
    }

    /// <summary>Holds the preview where it is on the grid, or lets it follow the aim again.</summary>
    public static void ToggleLock()
    {
        if (_grid == null)
            return;
        _locked = !_locked;
        _lockedByClick = false;
        if (!_locked)
            (_placeWhenReady, _measuredAgain) = (false, false);     // a click that still waited is taken back
        Log.Write($"Preview: {(_locked ? $"fixed on grid {_grid.DEntity} at {TestDecal.Fmt(_position)} normal {TestDecal.Fmt(_normal)}" : "follows the aim again")}");
    }

    /// <summary>Moves the decal along the surface, in the direction the player sees. Fixes it in place first.</summary>
    public static void Nudge(int right, int up, float step)
    {
        if (_placement is not { } placement || _grid == null || Outdated)
            return;
        if (!_locked)
            ToggleLock();
        RelativeTransform axes = Placement.Axes(_position, _normal, _up);
        WorldTransform camera = Camera(), gridWorld = _grid.Data.GetWorldTransform();
        Vector3 x = Placement.Right(axes), y = Placement.Up(axes);
        Vector3 screenRight = WorldTransform.TransformDirectionInv(WorldTransform.TransformDirection(Vector3.Right, camera), gridWorld);
        Vector3 screenUp = WorldTransform.TransformDirectionInv(WorldTransform.TransformDirection(Vector3.Up, camera), gridWorld);
        var (r, u) = PreviewAdjust.ScreenAxes(Vector3.Dot(screenRight, x), Vector3.Dot(screenRight, y),
            Vector3.Dot(screenUp, x), Vector3.Dot(screenUp, y));
        Vector3 offset = x * ((right * r.X + up * u.X) * step) + y * ((right * r.Y + up * u.Y) * step);
        Vector3 before = _normal;
        (_position, _normal) = placement.Moved(_client!, offset);
        if (!_normal.Equals(before))
        {
            // Over an edge the picture keeps its direction, in line with the armor there if that was asked for.
            var tilted = DecalUp.Tilt(ToNumerics(_up), ToNumerics(before), ToNumerics(_normal));
            bool wrap = _settings.Projection == DecalProjection.Wrap;
            bool upright = true;
            _up = FromNumerics(_settings.Orientation != DecalOrientation.Surface ? tilted
                : wrap ? DecalUp.OverEdge(ToNumerics(_normal), ToNumerics(EngineerUp(gridWorld, _normal, camera)), tilted, out upright) : DecalUp.OfGridNear(ToNumerics(_normal), tilted));
            _carried = !upright;
        }
        _moved = true;      // measure again
        _stats.Nudged++;
    }

    /// <summary>
    /// Places what the preview shows and keeps the preview for the next one. Does nothing but say why while it is red. While new content is still being
    /// made it holds the preview in place and places it when that is done, so a click never places the old text.
    /// </summary>
    public static void Commit()
    {
        if (_copied != null || _placeWhenReady)
            return;         // still being loaded, or a click waits already
        if (_edit is { Open: false } edit)
        {
            if (edit.Content != null)
                ApplySoon();
            return;
        }
        _confirmed = false;
        PlaceNow();
    }

    private static void PlaceNow()
    {
        if (Outdated && _grid != null)
            _problem = null;        // that was about where it was before
        if (_problem == null && (_placement != null || _measuring != null) && !CurrentContent.Busy && MustFinish)
        {
            // What a wrapped preview leaves for later while it moves is done now, if it does not take long.
            PauseAfter(ClickSlice);
            if (Outdated)
            {
                if (_moved || _measuredVersion != Adjust.Version)
                    _measuring = null;      // begun for where it was before
                _measureTook = 0;
                _problem = Check();
                if (Outdated)
                    _problem = null;
                _label = "";
            }
            if (_problem == null && !Outdated && _placement != null && Finish(_placement))
                Show(_placement, false);
        }
        if (_problem == null && (_placement != null || _measuring != null) && (CurrentContent.Busy || (MustFinish && !Finished)))
        {
            WaitToPlace();
            return;
        }
        if (_problem != null || _placement is not { } placement || Decals.Count != placement.Boxes.Count || Outdated)
        {
            Log.Write($"Preview: not placed: {_problem ?? "not measured yet"}");
            LetGoOfClick();
            return;
        }
        if (_edit != null && Unchanged(_edit, placement))
        {
            CancelEdit("nothing was changed");
            return;
        }
        // Whether the hull is still the same takes as long as measuring: for a large picture not in one frame either.
        if (placement is { Wrap: not null, IsCovered: true } && !_confirmed && _measureTook > Slice)
        {
            _measuring = Placement.Measure(_client!, _grid!, _root, _position, _normal, _up, Adjust.Width, Adjust.Height, Adjust.Rotation, _settings);
            (_recheck, _measuringTook, _confirmed) = (true, 0, true);
            WaitToPlace();
            return;
        }
        WrapMasks? masks = placement.NeedsMasks && _masksShown && ReferenceEquals(_masks?.Placement, placement) ? _masks : null;
        if (TestDecal.Place(_client!, placement, _content, masks, _confirmed, _measuredAgain, _aimed, _edit?.Decal, _edit is { } e ? Handles(e) : null, out bool hullChanged) is not { } placed)
        {
            _measuredAgain = hullChanged;
            if (hullChanged)
            {
                (_placement, _measuring, _measuredAgain) = (null, null, true);
                WaitToPlace();
            }
            else
                LetGoOfClick();
            return;
        }
        _measuredAgain = false;
        // Compares with what the renderer was last told about the preview, not with the plan both came from.
        // From the distance between the two directions: Acos of a dot product shows 0.03 deg for identical ones.
        float off = 0f, turned = 0f, larger = 0f;
        bool samePicture = true;
        for (int i = 0; i < Decals.Count; i++)
        {
            (Shown a, TestDecal.Patch b) = (Decals[i], placed.Patches[i]);
            off = MathF.Max(off, Vector3.Distance(a.Local.Position, b.ShownAt.Position));
            float apart = MathF.Max(Vector3.Distance(Placement.Up(a.Local), Placement.Up(b.ShownAt)), Vector3.Distance(Placement.Right(a.Local), Placement.Right(b.ShownAt)));
            turned = MathF.Max(turned, 2f * MathF.Asin(MathF.Min(apart * 0.5f, 1f)) * 180f / MathF.PI);
            larger = MathF.Max(larger, Vector3.Distance(a.Size, b.Shot.Size(b.Size)));
            samePicture &= ReferenceEquals(a.Picture, masks?[i]?.Texture ?? _content.Texture);
        }
        Log.Write($"Match: preview and placed decal differ by {off * 1000f:0.00} mm, {turned:0.00} deg, size {larger * 1000f:0.00} mm"
                  + $"{(placed.Wrapped ? $" on {Decals.Count} surface(s)" : "")}, {(samePicture ? "same picture" : "OTHER PICTURE")} | {Describe()}");
        if (masks != null)
        {
            _masks = null;
            TestDecal.Retire(masks);
        }
        if (_edit != null)
            EndEdit(_edit);
        else if (_locked)
            ToggleLock();
        DecalMode.Placed();
    }

    /// <summary>For undo: a click whose decal is not placed yet, because something about it is still being made. False if there is none.</summary>
    public static bool TakeClickBack()
    {
        if (!_placeWhenReady)
            return false;
        Log.Write("Undo: the click that was still waiting is taken back.");
        (_placeWhenReady, _measuredAgain) = (false, false);
        if (_locked)
            ToggleLock();
        return true;
    }

    /// <summary>Holds the preview where it is and places it as soon as everything about it is ready.</summary>
    private static void WaitToPlace()
    {
        _placeWhenReady = true;
        if (_locked)
            return;
        ToggleLock();
        _lockedByClick = _locked;
    }

    /// <summary>The click came to nothing: it must not leave the preview held.</summary>
    private static void LetGoOfClick()
    {
        if (_locked && _lockedByClick)
            ToggleLock();
    }

    /// <summary>A click waits until everything about the preview is known: for a wrapped one, and for one over screens or lamps, which would show for a moment otherwise.</summary>
    private static bool MustFinish => _settings.Projection == DecalProjection.Wrap || _placement?.Glows == true || (_measuring != null && !_recheck);

    /// <summary>Nothing about a wrapped preview will change any more unless the player or the hull changes it.</summary>
    private static bool Finished =>
        !Outdated && _placement is { Masked: not null } p && Decals.Count == p.Boxes.Count
        && (!p.NeedsMasks || (_masks is { Ready: true } m && ReferenceEquals(m.Placement, p) && m.Asset.Id == _content.Content.Asset.Id && _masksShown));

    /// <summary>Every client scene tick.</summary>
    public static void Tick()
    {
        TickEdit();
        if (!Active || !_placeWhenReady || CurrentContent.Busy || Removing)
            return;
        if (CurrentContent.Error != null)
        {
            _placeWhenReady = false;
            LetGoOfClick();
        }
        else if ((_problem != null && !Outdated) || (ReferenceEquals(_content, CurrentContent.Shown) && _placement != null && !Outdated && !(_confirmed && _measuring != null)
                                      && Decals.Count == _placement.Boxes.Count && (!MustFinish || Finished)))      // shown again after removing
        {
            _placeWhenReady = false;
            PlaceNow();
        }
    }

    // ---- Every frame

    /// <summary>After the game's UI3D component is ready to draw.</summary>
    public static void Frame(UI3DSessionComponent ui)
    {
        if (_client == null || !ReferenceEquals(ui.Entity.Scene, _client.Scene))
            return;
        long started = Stopwatch.GetTimestamp();
        WorldTransform camera = Camera();
        TakeContent();
        PauseAfter(_placeWhenReady ? ClickSlice : _placement == null ? RestSlice : Slice);
        if (Hooks.MenuOpen)
        {
            HideDecal();        // the studio has its own picture; the size and a held position are kept
            return;
        }
        if (_edit is { Content: null })
            return;             // the decal shows itself until everything is ready
        if (!_locked)
            Follow(camera);
        if (Removing)
        {
            HideDecal();
            if (_grid != null && !Empty)
                Check();        // stays measured, so that an arrow key can move it at once
            MarkTarget(ui, camera);
            return;
        }
        if (Empty)
            return;
        string? problem = _grid == null ? _farAway != null ? "Too far away" : $"No surface within {Range:0} m" : Check();
        if (problem != _problem)
        {
            _problem = problem;
            _label = "";
            if (problem != null)
                _stats.Problems++;
        }
        if (problem != Duplicate && (problem != null || _placement != null))
            _stats.LogState(problem);
        bool overhangs = problem == null && _placement != null && _placement.Covered < WhollyCovered * _placement.Points;
        if (overhangs != _overhangs)
            (_overhangs, _label) = (overhangs, "");
        if (_edit is { Open: false, Decal.Destroyed: false } edit && _placement != null && CanOpen(edit, problem))
            Open(edit);
        // On an identical decal only the outline: which of two decals in one place wins is up to the renderer.
        if (_placement == null || problem == Duplicate)
            HideDecal();
        else if (_edit is not { Open: false })
        {
            if (problem == null)
                FinishWrap(_placement);
            Show(_placement, problem != null);
        }
        if (_label.Length == 0)
            _label = problem is not null and not Duplicate ? problem : overhangs ? $"{Info()}\nPart hangs over an edge" : Info();
        _stats.Frame(Stopwatch.GetElapsedTime(started).TotalMilliseconds, _grid, camera, _position);
        if (_placement != null)
            Draw(ui, camera, _placement);       // nothing at all when no ship is aimed at, like the paint brush
        else if (_grid == null && _farAway is { } metres)
            ui.AddText(camera.Position + (Vector3D)camera.Orientation.GetForward() * metres - (Vector3D)WorldTransform.TransformDirection(Vector3.Up, camera) * (0.05f * metres), "Too far away, come closer", Bad, null);
    }

    /// <summary>How far away it can be placed, in metres. Nobody sees all of a large one from close by.</summary>
    private static float Range => _settings.MaxDistance + 2f * MathF.Max(Adjust.Width, Adjust.Height);
    private const float FurthestShip = 150f;
    private static float? _farAway;             // metres to the ship that is aimed at but cannot be reached
    private static long _lookedFar;

    /// <summary>Takes over content that has become ready, and asks for a finer picture when text or an icon has grown.</summary>
    private static void TakeContent()
    {
        CurrentContent.Ready shown = CurrentContent.Shown!;
        DecalContent content = shown.Content;
        if (!ReferenceEquals(shown, _content))
        {
            if (_edit?.Content != null)
                Adjust.TakeOver(_content.Prepared, shown.Prepared);
            else
                Adjust.Take(_content.Prepared, shown.Prepared);
            (_content, _label) = (shown, "");
        }
        if (_copied is { } copied && !CurrentContent.Busy)
        {
            _copied = null;
            TurnLike(copied.Decal, copied.Patch);
        }
        if (_edit is { Hands: not null, Content: null } edit)
        {
            if (CurrentContent.Busy || CurrentContent.Error != null)
                return;
            BeginAtDecal(edit);
            if (_edit == null)
                return;         // cancelled: something else is in hand again
        }
        if (content.Drawn && !CurrentContent.Busy && CurrentContent.Error == null
            && TextRaster.Side(MathF.Max(Adjust.Width, Adjust.Height) * 0.999f) > TextRaster.Side(MathF.Max(content.Width, content.Height) * content.Scale))
            CurrentContent.Want(new ContentRequest { Text = content.Text, Icon = content.Icon, Scale = Adjust.Factor, LibraryPath = shown.Prepared.LibraryPath, Library = shown.Prepared.FromLibrary }, 250);
    }

    private static void Follow(in WorldTransform camera)
    {
        long started = Stopwatch.GetTimestamp();
        VisibleSurface.Hit? aimed = VisibleSurface.CastAim(_client!, camera.Position, camera.Orientation.GetForward(), _settings.MaxDistance, Range, AimSlit.Radius(Adjust.Width, Adjust.Height), _grid != null ? (_grid, _position, _normal) : null);
        _stats.Aimed(started, aimed?.Distance > _settings.MaxDistance);
        if (aimed is not { } hit || hit.Render.RenderRootEntity is not { IsValid: true } root)
        {
            Release();
            if (Stopwatch.GetElapsedTime(_lookedFar).TotalSeconds > 0.25)
            {
                started = Stopwatch.GetTimestamp();
                (_lookedFar, _farAway) = (Stopwatch.GetTimestamp(), VisibleSurface.CastNearest(_client!, camera.Position, camera.Orientation.GetForward(), FurthestShip)?.Distance);
                _stats.LookedFar(started);
            }
            return;
        }
        _farAway = null;
        WorldTransform gridWorld = hit.Grid.Data.GetWorldTransform();
        Vector3 position = (Vector3)WorldTransform.TransformInv(hit.Position, gridWorld);
        Vector3 normal = WorldTransform.TransformDirectionInv(hit.Normal, gridWorld);
        normal.Normalize();
        Vector3? current = ReferenceEquals(_grid, hit.Grid) ? FromNumerics(DecalUp.Tilt(ToNumerics(_up), ToNumerics(_normal), ToNumerics(normal))) : null;
        Vector3 up = UpFor(gridWorld, normal, camera, current);
        if (current is { } carried && _settings is { Projection: DecalProjection.Wrap, Orientation: DecalOrientation.Surface })
        {
            // Wrapped, its middle goes over the edge while the rest is there already: turning now would show.
            if (Vector3.Dot(normal, _normal) < 0.999f)
                _carried = Vector3.Distance(position, _position) < 0.5f + MathF.Max(Adjust.Width, Adjust.Height) * 0.5f;
            if (_carried)
            {
                up = FromNumerics(DecalUp.OverEdge(ToNumerics(normal), ToNumerics(EngineerUp(gridWorld, normal, camera)), ToNumerics(carried), out bool upright));
                _carried = !upright;
            }
        }
        else
            _carried = false;

        if (!ReferenceEquals(_grid, hit.Grid) || !_root.Id.Equals(root.Id))
        {
            Release();
            (_grid, _root) = (hit.Grid, root);
            _client!.OnBeforeEntityRemovedFromScene.Add(_grid, GridLeaving);
            _stats.Grids++;
        }
        else
        {
            float size = MathF.Max(Adjust.Width, Adjust.Height);
            bool rests = size > Large && Finished;
            if (Vector3.Distance(position, _position) < (rests ? size * LargeSteady : Steady) && Vector3.Dot(normal, _normal) > 0.99999f
                && Vector3.Distance(up, _up) < (rests ? LargeSteadyUp : SteadyUp))
                return;
        }
        (_position, _normal, _up, _moved) = (position, normal, up, true);
        _aimed = $"dist {hit.Distance:0.00} m | block {VisibleSurface.NameOf(hit.Block)}{(hit.Part != null ? $", its moving part {hit.Part.GetComposition()?.DebugNameShort}" : "")}, {(hit.Precise ? "visible mesh" : "collision shape")}";
    }

    /// <summary>
    /// The top of the picture at 0 degrees, in grid space, for the chosen orientation. Upright for the engineer in both:
    /// surface alignment only straightens it to the armor.
    /// </summary>
    /// <param name="current">The direction it has now, brought to this normal; null for a new one.</param>
    private static Vector3 UpFor(in WorldTransform gridWorld, Vector3 normal, in WorldTransform camera, Vector3? current)
    {
        Vector3 up = EngineerUp(gridWorld, normal, camera);
        return _settings.Orientation == DecalOrientation.Surface
            ? FromNumerics(DecalUp.OfGridNear(ToNumerics(normal), ToNumerics(up), current is { } c ? ToNumerics(c) : null))
            : up;
    }

    /// <summary>
    /// Upright as the engineer stands or floats, in grid space. Up is the body's, not the camera's: looking
    /// at a wall from the side or from below must not tilt the picture. In a seat: the seat.
    /// </summary>
    private static Vector3 EngineerUp(in WorldTransform gridWorld, Vector3 normal, in WorldTransform camera)
    {
        Entity? engineer = _client!.SessionComponents.TryGet<ClientPlayersSessionComponent>()?.LocalPlayerController?.GetTopObservableEntity();
        WorldTransform body = engineer?.Data.GetWorldTransform() ?? camera;
        System.Numerics.Vector3 up = InGrid(Vector3.Up, body, gridWorld);
        System.Numerics.Vector3 heading = DecalUp.Heading(up, InGrid(Vector3.Right, camera, gridWorld), InGrid(Vector3.Forward, body, gridWorld));
        return FromNumerics(DecalUp.For(heading, up, ToNumerics(normal)));

        static System.Numerics.Vector3 InGrid(Vector3 direction, in WorldTransform from, in WorldTransform grid) =>
            ToNumerics(WorldTransform.TransformDirectionInv(WorldTransform.TransformDirection(direction, from), grid));
    }

    private static System.Numerics.Vector3 ToNumerics(Vector3 v) => new(v.X, v.Y, v.Z);
    private static Vector3 FromNumerics(System.Numerics.Vector3 v) => new(v.X, v.Y, v.Z);

    /// <summary>Measures again if anything changed. Returns why the decal cannot be placed, or null.</summary>
    private static string? Check()
    {
        // Now and then also without a change: a block under it may have been removed or added.
        bool wrap = _settings.Projection == DecalProjection.Wrap, changed = _moved || _measuredVersion != Adjust.Version;
        // Wrapping a large picture takes some milliseconds: while it moves, at most a third of the time goes there, and what was measured last is shown until then.
        bool due = _placement == null || (changed && (!wrap || Stopwatch.GetElapsedTime(_measuredAt).TotalMilliseconds >= Math.Min(_measureTook, Slice) * 3));
        // At rest at most a fiftieth, so that nobody feels it, but at least every two seconds.
        due |= ++_framesSinceMeasure >= (wrap ? RecheckWrapFrames : RecheckFrames) && !changed && Stopwatch.GetElapsedTime(_measuredAt).TotalMilliseconds >= Math.Min(_measureTook * 50, 2000);
        if (_recheck && changed)
            _measuring = null;
        if (due && _measuring == null)
        {
            if (_measuredVersion != Adjust.Version)
                _label = "";
            _measuring = Placement.Measure(_client!, _grid!, _root, _position, _normal, _up, Adjust.Width, Adjust.Height, Adjust.Rotation, _settings);
            (_recheck, _measuringTook) = (_placement != null && !changed, 0);
            (_moved, _measuredVersion, _framesSinceMeasure) = (false, Adjust.Version, 0);
        }
        if (_measuring != null)
        {
            long started = Stopwatch.GetTimestamp();
            Placement? done = _measuring.Work(_client!, _placement, Pause);
            _measuringTook += Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            if (done != null)
            {
                _stats.SlowestGlow = Math.Max(_stats.SlowestGlow, _measuring.Prepared);
                _measuring = null;
                Take(done);
            }
        }
        if (_placement == null)
            return null;        // still being measured
        if (_placement.Covered == 0)
            return "No surface here";
        if (_placement.Covered < MinCovered * _placement.Points)
            return "Too little surface";
        if (_placement.OnlyClear)
            return "Only a screen or a light here";
        return TestDecal.IsPlaced(_placement, _content.Content.Asset, _edit?.Decal) ? Duplicate : null;

        static void Take(Placement measured)
        {
            // The same again keeps what was finished about it.
            if (_placement == null || !_placement.SameAs(measured))
                (_placement, _restingSince, _finishTook) = (measured, Stopwatch.GetTimestamp(), 0);
            (_measuredAt, _measureTook, _framesSinceMeasure) = (Stopwatch.GetTimestamp(), _measuringTook, 0);
            _stats.Measured++;
            _stats.CountBlinks(_placement);
            _stats.Surfaces = Math.Max(_stats.Surfaces, _placement.Boxes.Count);
            _stats.Rays = Math.Max(_stats.Rays, measured.Wrap?.Rays ?? 0);
            _stats.Slowest = Math.Max(_stats.Slowest, _measureTook);
        }
    }

    private static bool _masksShown;

    /// <summary>
    /// Once the preview rests: finds out whether some of its boxes must be masked, or something under it kept clear, and has the pictures for that made. Until they are
    /// loaded, boxes that would show parts of the picture twice are left out.
    /// </summary>
    private static void FinishWrap(Placement p)
    {
        if (Outdated || (p.Masked == null && !_placeWhenReady && Stopwatch.GetElapsedTime(_restingSince).TotalSeconds < RestSeconds))
            return;
        if (p.Masked == null)
            PauseAfter(_placeWhenReady ? ClickSlice : RestSlice);
        if (!Finish(p))
            return;
        DecalAsset asset = _content.Content.Asset;
        if (!p.NeedsMasks || CurrentContent.Busy || (_masks is { } m && ReferenceEquals(m.Placement, p) && m.Asset.Id == asset.Id))
            return;
        if (DecalTexture.Written(TextureUse.Decal) > MaxBytes || !TextureSlots.ForExtras)
        {
            if (!_fullLogged)
                Log.Write("Wrap: no more masks for previews until the game is restarted. What is left out of a preview appears on a click.");
            _fullLogged = true;
            if (!_placeWhenReady)
                return;
        }
        bool small = DecalTexture.Written(TextureUse.Decal) > ManyBytes;
        if (small && !_manyLogged)
            Log.Write("Wrap: many masks were made since the start, from now on previews use smaller ones. Placed decals become sharp a moment later.");
        _manyLogged |= small;
        DropMasks();
        _masks = new WrapMasks(p, asset, small ? PicturePieces.Few : PicturePieces.Usual);
        _stats.Masked++;
    }

    /// <summary>As far as there is time in this frame. True when it is done.</summary>
    private static bool Finish(Placement p)
    {
        if (p.Masked != null)
            return true;
        long started = Stopwatch.GetTimestamp();
        bool done = p.Finish(_client!, Pause);
        _finishTook += Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        _stats.SlowestFinish = Math.Max(_stats.SlowestFinish, _finishTook);
        return done;
    }

    private static void DropMasks()
    {
        _masks?.Dispose();
        _masks = null;
    }

    private static readonly DecalTexture?[] Askew = new DecalTexture?[SurfaceWrap<Entity>.MaxFaces];       // for each box, only within Show

    private static void Show(Placement p, bool bad)
    {
        if (!_shownRoot.Equals(p.Root.Id))
            HideDecal();
        _shownRoot = p.Root.Id;
        WrapMasks? masks = !bad && _masks is { Ready: true } m && ReferenceEquals(m.Placement, p) && m.Asset.Id == _content.Content.Asset.Id ? _masks : null;
        bool whole = p.Wrap == null || masks != null || (!bad && p.Masked != null && !p.NeedsMasks);
        bool others = false;
        for (int i = 0; i < p.Boxes.Count; i++)
        {
            Askew[i] = !whole && !bad && !p.Doubles[i] && p.Boxes[i].Skew is { } skew ? AskewPictures.For(_content.Content.Asset, skew) : null;
            others |= i > 0 && !p.Doubles[i] && (p.Boxes[i].Skew == null || Askew[i] != null);
        }
        _live?.Begin();
        for (int i = 0; i < p.Boxes.Count; i++)
        {
            DecalBox box = p.Boxes[i];
            // Without its own picture it would be in the wrong place. The first one all the same if nothing else follows the aim.
            bool astray = !whole && box.Skew != null && Askew[i] == null && (i > 0 || others), hidden = astray || (!whole && p.Doubles[i]);
            DecalTexture picture = bad ? _content.Bad : masks?[i]?.Texture ?? Askew[i] ?? _content.Texture;
            Shot shot = !bad && masks?[i] is { } own ? own : new Shot(picture);
            box = box with { Local = shot.Place(box.Local, box.Size), Size = shot.Size(box.Size) };
            DecalMaterialDefinition material = picture.Material;
            // Once it is known which part of the picture belongs to it, it shows just that.
            bool parted = p.Masked != null && box.Skew == null;
            if (!bad && masks == null && !astray && (!hidden || parted) && p.HasLiveCuts(i) && (_live ??= new LiveMasks()).For(p, i, picture) is var (cut, empty))
                (material, hidden) = (cut, empty);
            if (hidden)
                box = box with { Size = TestDecal.Unseen };
            if (i == Decals.Count && TakeSpare(p.Root.Id, out DecalEntity spare))
                Decals.Add(new Shown { Decal = spare, Lent = true, FalloffZ = float.NaN });       // everything is told below
            if (i == Decals.Count)
            {
                DecalEntity decal = RenderEngineComponent.Instance.RenderContracts.CreateDecalEntity("SE2DecalStudio.Preview", box.Local, material,
                    new DecalEntityParentMethod { Root = p.Root.Id }, new DecalCreationParameters(box.Size, p.Surfaces, box.Falloff));
                if (!decal.IsValid)
                    throw new InvalidOperationException("the renderer returned an invalid preview decal");
                Decals.Add(new Shown { Decal = decal, Local = box.Local, Size = box.Size, FalloffZ = box.Falloff.FalloffZ, Surfaces = p.Surfaces, Material = material, Picture = picture });
                _stats.Created++;
                continue;
            }
            Shown s = Decals[i];
            if (!s.Local.Position.Equals(box.Local.Position) || !s.Local.Orientation.Equals(box.Local.Orientation))
                s.Decal.UpdateTransform(box.Local);
            if (s.Surfaces != p.Surfaces)
                s.Decal.SetFlags(p.Surfaces);
            if (!s.Size.Equals(box.Size))
                s.Decal.SetSize(box.Size);
            if (s.FalloffZ != box.Falloff.FalloffZ)
                s.Decal.SetFalloff(box.Falloff);
            if (!ReferenceEquals(s.Material, material))
                s.Decal.SetMaterial(material);
            (s.Local, s.Size, s.FalloffZ, s.Surfaces, s.Material, s.Picture) = (box.Local, box.Size, box.Falloff.FalloffZ, p.Surfaces, material, picture);
        }
        HideFrom(p.Boxes.Count);
        _masksShown = masks != null;
    }

    // ---- Clean-up

    private static void HideDecal()
    {
        HideFrom(0);
        _masksShown = false;
    }

    private static void HideFrom(int first)
    {
        for (int i = Decals.Count - 1; i >= first; i--)
        {
            Shown shown = Decals[i];
            Decals.RemoveAt(i);
            if (shown.Lent)
            {
                shown.Decal.SetSize(TestDecal.Unseen);
                _edit!.Spare.Insert(0, shown.Decal);
                continue;
            }
            _stats.Destroyed++;
            shown.Decal.Dispose();
        }
    }

    /// <summary>Forgets the target and removes the temporary decal.</summary>
    private static void Release()
    {
        HideDecal();
        if (_grid != null)
            _client!.OnBeforeEntityRemovedFromScene.Remove(_grid, GridLeaving);
        Forget();
    }

    private static void Forget()
    {
        (_grid, _root, _placement, _measuring, _locked, _aimed) = (null, default, null, null, false, "");
        (_placeWhenReady, _measuredAgain, _carried) = (false, false, false);         // not on the next ship
        DropMasks();
    }

    /// <summary>The target is about to go: the decal must go before the grid's render root. Must not throw into the game.</summary>
    private static void OnGridLeaving(Entity grid)
    {
        try
        {
            HideDecal();
            Forget();           // the game has already dropped the subscription
            Log.Write($"Preview: target grid {grid.DEntity} removed, preview decal removed first | {_stats.Decals}");
        }
        catch (Exception ex)
        {
            Log.Write($"Preview: error while the target was removed: {ex}");
        }
    }

    // ---- Outline and text

    private static void Draw(UI3DSessionComponent ui, in WorldTransform camera, Placement p)
    {
        bool bad = _problem != null && _problem != Duplicate;
        ColorSRGB color = bad ? Bad : _overhangs ? Partial : ColorSRGB.White;
        Vector3 cameraUp = WorldTransform.TransformDirection(Vector3.Up, camera);
        WorldTransform grid = p.Grid.Data.GetWorldTransform();
        Vector3D centre = WorldTransform.Transform(p.Position + p.Normal * (MathF.Min(p.High, 0.05f) + 0.01f), grid);
        Vector3 x = WorldTransform.TransformDirection(Placement.Right(p.Flat), grid) * (p.Size.X * 0.5f);
        Vector3 y = WorldTransform.TransformDirection(Placement.Up(p.Flat), grid) * (p.Size.Y * 0.5f);

        // A frame only as a warning; a decal that can be placed shows just itself.
        if (bad || _overhangs)
        {
            foreach (var (from, to) in p.Border())
                Line(WorldTransform.Transform(from, grid), WorldTransform.Transform(to, grid));
            if (bad)
            {
                Line(centre - (Vector3D)x - (Vector3D)y, centre + (Vector3D)x + (Vector3D)y);
                Line(centre + (Vector3D)x - (Vector3D)y, centre - (Vector3D)x + (Vector3D)y);
            }
        }

        // Below the decal as the player sees it, in the colour, size and format of the game's own building dimensions. Text has a fixed size on screen, so only the gap grows with distance.
        float distance = Math.Clamp((float)(centre - camera.Position).Length(), 1f, 20f);
        float half = MathF.Abs(Vector3.Dot(x, cameraUp)) + MathF.Abs(Vector3.Dot(y, cameraUp));
        Vector3D text = centre - (Vector3D)cameraUp * (half + 0.05f * distance);
        ui.AddText(text, _label, color, null);

        void Line(Vector3D from, Vector3D to) => ui.DrawLine(from, color, to, color, 2f, UI3DSessionComponent.DepthBehavior.Both);
    }

    /// <summary>Highlights the decal that a click would remove or copy, and says which click does what.</summary>
    private static void MarkTarget(UI3DSessionComponent ui, in WorldTransform camera)
    {
        if (Aimed(out int index, out int count) is not { } target)
        {
            _marked = null;     // just left it, or one was removed and Shift is still held
            return;
        }
        TestDecal.PlacedDecal decal = target.Decal;
        Task<bool[]> ink = DecalInk.Of(decal.Asset);
        bool ready = ink.IsCompleted, same = ReferenceEquals(decal, _marked);
        if (!same || _markedGone != decal.Coverage.Gone.Count || _shaped != ready || (decal.Parts.Count > 0 && _markedMoves != TestDecal.PartMoves))
        {
            if (!same)
                _markedSince = Stopwatch.GetTimestamp();
            (_marked, _markedGone, _markedMoves, _shaped) = (decal, decal.Coverage.Gone.Count, TestDecal.PartMoves, ready);
            _deep = decal.Wrapped && decal.Patches.Any(p => p.Size.Z > 0.15f);
            _corners = Corners(decal, ink.IsCompletedSuccessfully ? ink.Result : null);
        }

        WorldTransform grid = decal.Grid.Data.GetWorldTransform();
        Vector3 down = -WorldTransform.TransformDirection(Vector3.Up, camera), localDown = WorldTransform.TransformDirectionInv(down, grid);
        var aimed = (Vector3)WorldTransform.TransformInv(target.Position, grid);
        // Until it is known where the picture has something, only the text: a box that shrinks to it would flicker.
        double phase = Stopwatch.GetElapsedTime(_markedSince).TotalSeconds / Pulse;
        float strength = Faint + (Strong - Faint) * (float)(0.5 + 0.5 * Math.Sin(phase * 2 * Math.PI));
        var color = new ColorSRGB(1f, 1f, 0f, strength);
        float lowest = 0f;
        for (int i = 0; i < _corners.Length; i += 4)
        {
            for (int c = 0; c < 4; c++)
                lowest = MathF.Max(lowest, Vector3.Dot(_corners[i + c] - aimed, localDown));
            if (ready)
                Fill(ui, World(i), World(i + 1), World(i + 2), World(i + 3), color, _deep ? UI3DSessionComponent.DepthBehavior.Both : UI3DSessionComponent.DepthBehavior.InFront);
        }
        // Below the decal, but not where the player does not look: a large one can go on far below the screen.
        float distance = Math.Clamp(target.Distance, 1f, 20f);
        ui.AddText(target.Position + (Vector3D)down * (Math.Min(lowest, 0.3f * target.Distance) + 0.05f * distance), Keys(index, count), ColorSRGB.White, null);

        Vector3D World(int corner) => WorldTransform.Transform(_corners[corner], grid);
    }

    /// <summary>What can be done with the marked decal, and which one of several it is.</summary>
    private static string Keys(int index, int count)
    {
        _keys ??= $"{Icon(Hooks.Place)} Delete     {Icon(Hooks.Copy)} Copy     {Icon(Hooks.Hold)} Edit";
        if (count < 2 || _locked)
            return _keys;           // the arrow keys move a preview that is held
        if (_choice == null || _choiceOf != (index, count))
            (_choice, _choiceOf) = ($"{_keys}\n{Icon(Hooks.Up)} {Icon(Hooks.Down)} {index + 1} / {count}", (index, count));
        return _choice;
    }

    /// <summary>One even colour. The game softens the edges of such a shape by its texture coordinates, which would show as lines between two that touch: these
    /// stay away from the edges.</summary>
    private static void Fill(UI3DSessionComponent ui, Vector3D a, Vector3D b, Vector3D c, Vector3D d, ColorSRGB color, UI3DSessionComponent.DepthBehavior depth)
    {
        Vector3D eye = ui.CameraTransform;
        ui.DrawQuad((Vector3)(a - eye), new Vector2(0.4f, 0.4f), (Vector3)(b - eye), new Vector2(0.6f, 0.4f), (Vector3)(c - eye), new Vector2(0.6f, 0.6f), (Vector3)(d - eye), new Vector2(0.4f, 0.6f), color, depth);
    }

    /// <summary>The corners of all parts of a placed decal that can be seen.</summary>
    /// <param name="ink">Where its picture has something; null: everywhere.</param>
    private static Vector3[] Corners(TestDecal.PlacedDecal decal, bool[]? ink)
    {
        var areas = decal.Coverage.Areas(ink);
        if (areas.Count == 0 || areas.Count > MostAreas)
            areas = decal.Coverage.Areas();     // a very faint or a very fine picture
        Dictionary<int, TestDecal.Patch> patches = decal.Patches.Where(p => !p.Destroyed && !p.Bare && p.Part is not { Entity: null }).ToDictionary(p => p.Index);
        var corners = new List<Vector3>(areas.Count * 4);
        foreach (var (index, x1, y1, x2, y2) in areas)
        {
            if (!patches.TryGetValue(index, out TestDecal.Patch? patch))
                continue;
            // The surface is in the middle of a wrapped one's thin boxes, and below the front of a flat one.
            float z = Above - (decal.Wrapped ? patch.Size.Z * 0.5f : decal.Record.Front);
            foreach (var (x, y) in new[] { (x1, y1), (x2, y1), (x2, y2), (x1, y2) })
            {
                System.Numerics.Vector2 at = patch.Skew?.ToBox(new(x, y)) ?? new(x, y);
                corners.Add(RelativeTransform.Transform(new Vector3(at.X * patch.Size.X, at.Y * patch.Size.Y, z), patch.InGrid));
            }
        }
        return [.. corners];
    }

    /// <summary>The same as in the legend: the game's font has the keys and mouse buttons as characters.</summary>
    private static string Icon(Hooks.Button button) => button.Input.ToUIString() is { Length: > 0 } icon ? icon : button.Label;

    private static string Info() => string.Create(CultureInfo.InvariantCulture, $"{(_edit != null ? "Editing   " : "")}{Adjust.Width:0.00}m x {Adjust.Height:0.00}m   {Adjust.Rotation:0}°{(_settings.Projection == DecalProjection.Wrap ? "   Wrap" : "")}");

    private static string Describe() => $"{Adjust.Width:0.00} x {Adjust.Height:0.00} m, {Adjust.Rotation:0} deg, {(_settings.Orientation == DecalOrientation.Surface ? "surface" : "engineer")} aligned, {(_settings.Projection == DecalProjection.Wrap ? "wrapped" : "flat")}";

    private static WorldTransform Camera() => RenderEngineComponent.Instance.RenderContracts.GetSettings().CameraTransform;

    /// <summary>What the log says about one preview. Written at its end, not every frame.</summary>
    private sealed class Stats
    {
        private readonly long _started = Stopwatch.GetTimestamp();
        private int _frames;
        private string? _loggedProblem = "";        // nothing logged yet
        private double _total, _worst, _topSpeed, _drift;
        private readonly int[] _took = new int[4000];       // frames for each twentieth of a millisecond
        private long _lastProblemLog, _lastFrame;
        private Entity? _grid;
        private WorldTransform _gridWorld;
        private Vector3 _eye, _look, _position;

        public int Measured, Grids, Created, Destroyed, Sized, Stretched, Rotated, Resets, Nudged, Problems, Surfaces, Rays, Masked, HandedOn, LeftOut;
        public double Slowest, SlowestFinish, SlowestGlow;

        // A surface that the preview left and is back on so soon was not left by the player.
        private const double Blink = 0.4;
        private readonly Dictionary<(int, int, int, int), (long Seen, int Round)> _planes = [];
        private Entity? _planesOf;
        private int _round, _blinks, _otherWay;
        private bool? _straight;

        /// <summary>For the log only: how often surfaces come and go, and how often the picture is laid in another way, while the aim moves.</summary>
        public void CountBlinks(Placement p)
        {
            long now = Stopwatch.GetTimestamp();
            if (!ReferenceEquals(_planesOf, p.Grid))
                (_planesOf, _straight) = (p.Grid, null);
            if (_planes.Count > 500 || _straight == null)
                _planes.Clear();
            _round++;
            for (int i = 0; i < p.Boxes.Count; i++)
            {
                if (i < p.Doubles.Length && p.Doubles[i])
                    continue;
                DecalBox box = p.Boxes[i];
                Vector3 n = -box.Local.Orientation.GetForward();
                var plane = ((int)MathF.Round(n.X * 20f), (int)MathF.Round(n.Y * 20f), (int)MathF.Round(n.Z * 20f), (int)MathF.Round(Vector3.Dot(box.Local.Position - n * box.Front, n) * 50f));
                if (_planes.TryGetValue(plane, out var before) && before.Round < _round - 1 && Stopwatch.GetElapsedTime(before.Seen, now).TotalSeconds < Blink)
                    _blinks++;
                _planes[plane] = (now, _round);
            }
            bool straight = p.Wrap?.Draped == true;
            if (_straight is { } was && was != straight && p.Wrap != null)
                _otherWay++;
            _straight = straight;
        }

        private string Blinks => $"surfaces that came and went {_blinks}, laid in another way {_otherWay} times";

        private double _aimTotal, _aimWorst, _farWorst;
        private int _aims, _aimsFar, _far;

        /// <param name="far">Beyond the usual reach.</param>
        public void Aimed(long started, bool far)
        {
            double took = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            (_aims, _aimTotal, _aimWorst) = (_aims + 1, _aimTotal + took, Math.Max(_aimWorst, took));
            if (far)
                _aimsFar++;
        }

        public void LookedFar(long started) => (_far, _farWorst) = (_far + 1, Math.Max(_farWorst, Stopwatch.GetElapsedTime(started).TotalMilliseconds));

        private string Aims => $"aimed {_aims} times in {_aimTotal / Math.Max(_aims, 1):0.00} ms, worst {_aimWorst:0.0}, {_aimsFar} of them beyond the usual reach; looked far {_far} times, worst {_farWorst:0.0} ms";

        public string Decals => $"preview decals created {Created}, destroyed {Destroyed}{(HandedOn > 0 ? $", {HandedOn} went to changed decals" : "")}";

        public void Frame(double milliseconds, Entity? grid, in WorldTransform camera, Vector3 position)
        {
            long now = Stopwatch.GetTimestamp();
            _frames++;
            _total += milliseconds;
            _took[(int)Math.Clamp(milliseconds * 20, 0, _took.Length - 1)]++;
            _worst = Math.Max(_worst, milliseconds);
            if (grid == null)
            {
                _grid = null;
                return;
            }
            WorldTransform world = grid.Data.GetWorldTransform();
            var eye = (Vector3)WorldTransform.TransformInv(camera.Position, world);
            Vector3 look = WorldTransform.TransformDirectionInv(camera.Orientation.GetForward(), world);
            if (ReferenceEquals(grid, _grid))
            {
                double seconds = Stopwatch.GetElapsedTime(_lastFrame, now).TotalSeconds;
                if (seconds > 0.001)
                    _topSpeed = Math.Max(_topSpeed, (world.Position - _gridWorld.Position).Length() / seconds);
                // The player stands still relative to the grid: then the preview must stand still too.
                if (Nudged == 0 && Vector3.Distance(eye, _eye) < 0.0005f && Vector3.Distance(look, _look) < 0.0001f)
                    _drift = Math.Max(_drift, Vector3.Distance(position, _position));
            }
            (_grid, _gridWorld, _eye, _look, _position, _lastFrame) = (grid, world, eye, look, position, now);
        }

        /// <summary>The time that this part of all frames took at the most.</summary>
        private double Of(double part)
        {
            long wanted = (long)Math.Ceiling(_frames * part), seen = 0;
            for (int i = 0; i < _took.Length; i++)
                if ((seen += _took[i]) >= wanted)
                    return Math.Min((i + 1) / 20.0, _worst);
            return _worst;
        }

        /// <summary>
        /// Called every frame. At most one line a second, since sweeping over edges changes it all the time;
        /// a change in between is logged when that second is over, if it still holds.
        /// </summary>
        public void LogState(string? problem)
        {
            if (problem == _loggedProblem)
                return;
            if (_lastProblemLog != 0 && Stopwatch.GetElapsedTime(_lastProblemLog).TotalSeconds < 1)
                return;
            (_lastProblemLog, _loggedProblem) = (Stopwatch.GetTimestamp(), problem);
            Log.Write($"Preview: {(problem == null ? "can be placed" : $"cannot be placed: {problem}")}");
        }

        public override string ToString() =>
            $"{Stopwatch.GetElapsedTime(_started).TotalSeconds:0.0} s, {_frames} frames, {Measured} measured, "
            + $"average {(_frames == 0 ? 0 : _total / _frames):0.00} ms, half {Of(0.5):0.00}, 95 % {Of(0.95):0.00}, 99 % {Of(0.99):0.00}, worst {_worst:0.0} ms | {Decals} | {Grids} grid(s), "
            + $"top grid speed {_topSpeed:0.0} m/s, jump while standing still {_drift * 1000:0.0} mm | "
            + $"wheel steps: {Sized} size, {Stretched} width, {Rotated} rotation; {Nudged} arrow steps, {Resets} resets | {Problems} times not placeable | {Aims}"
            + (SlowestGlow < 0.05 ? "" : $" | doubles, screens and lamps looked for in up to {SlowestGlow:0.0} ms, left out of the picture {LeftOut} times without a file")
            + (Rays == 0 ? "" : $" | wrapped: up to {Surfaces} surfaces, {Rays} rays, measured in up to {Slowest:0.0} ms and finished in up to {SlowestFinish:0.0} ms, spread over frames, masks made {Masked} times, {Blinks}");
    }
}
