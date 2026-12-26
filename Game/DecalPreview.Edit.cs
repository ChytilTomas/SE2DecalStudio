using Keen.Game2.Client.WorldObjects.CubeGrids;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Utils;
using Keen.VRage.Render.Contracts;
using SE2Core;
using SE2DecalStudio.Content;

namespace SE2DecalStudio.Game;

/// <summary>
/// Changing a decal that is placed already. The preview becomes that decal: held where it is, with its content, size and rotation, and everything
/// that works on a preview works on it. The placed decal is not touched until the player applies the change: it only lends its render entities, is
/// saved as it was, and gets them back when the player cancels. Applying replaces it, as one step for undo. What was in the player's hands before comes back in the end.
/// </summary>
internal static partial class DecalPreview
{
    private sealed class Edit(TestDecal.PlacedDecal decal)
    {
        public readonly TestDecal.PlacedDecal Decal = decal;

        // What was in the player's hands. Null until it is complete, then the decal's own content is asked for.
        public CurrentContent.Kept? Hands;
        public PreviewAdjust.State HandsSize;
        public Action HandsStudio = static () => { };
        public bool HandsEmpty;
        public DecalProjection HandsProjection;
        public DecalOrientation HandsOrientation;

        // As it is at the start. Null until its content is there.
        public CurrentContent.Ready? Content;
        public PreviewAdjust.State Size;
        public int SizeVersion;
        public float Rotation;
        public Vector3 Position, Up;

        /// <summary>The preview shows instead of it.</summary>
        public bool Open;
        /// <summary>Its render entities that show nothing now.</summary>
        public List<DecalEntity> Spare = [];
        public TexturePin? Textures;        // of the decal, so that it is there at once after cancelling
    }

    private static Edit? _edit;
    private static TestDecal.PlacedDecal? _chosen;      // of several under the crosshair, by the player

    /// <summary>A placed decal is being changed.</summary>
    public static bool Editing => _edit != null;

    // ---- Which decal

    private static List<TestDecal.Target> Stack() => TestDecal.Aimed(_client!, Range, _settings.MaxDistance);

    /// <summary>The decal that a click would remove, copy or change: the one the player chose, as long as it is under the crosshair.</summary>
    private static TestDecal.Target? Aimed(out int index, out int count)
    {
        List<TestDecal.Target> stack = Stack();
        (index, count) = (stack.FindIndex(t => ReferenceEquals(t.Decal, _chosen)), stack.Count);
        if (index < 0)
            (index, _chosen) = (0, null);
        return count == 0 ? null : stack[index];
    }

    private static TestDecal.Target? Aimed() => Aimed(out _, out _);

    /// <summary>Goes on to the next decal under the crosshair.</summary>
    /// <param name="down">To one further below, or else further above.</param>
    public static void Choose(bool down)
    {
        if (Aimed(out int index, out int count) is null || count < 2)
            return;
        _chosen = Stack()[(index + (down ? 1 : count - 1)) % count].Decal;
        Log.Write($"Choose: decal id={_chosen.Id} \"{_chosen.Record.Name}\", one of {count} under the crosshair.");
    }

    public static void RemoveAimed()
    {
        if (Aimed() is { } target)
            TestDecal.Remove(target.Decal);
    }

    // ---- Start

    /// <summary>Begins to change the placed decal under the crosshair.</summary>
    public static void EditAimed()
    {
        if (!Active || _edit != null || _copied != null || Aimed() is not { } target)
            return;
        TestDecal.PlacedDecal decal = target.Decal;
        Release();      // also lets go of a preview that is held, and of a click that waits
        HideDecal();
        _problem = null;
        _edit = new Edit(decal);
        Log.Write($"Edit: decal id={decal.Id} {decal.Record.Kind} \"{decal.Record.Name}\" {decal.Size.X:0.00} x {decal.Size.Y:0.00} m{(decal.Wrapped ? $", wrapped over {decal.Patches.Count(p => !p.Destroyed)} surface(s)" : "")}{(decal.Record.Aim == null ? ", from before Phase 6" : "")}");
    }

    /// <summary>Every client scene tick.</summary>
    private static void TickEdit()
    {
        if (_edit is not { } e)
            return;
        if (e.Decal.Destroyed)
        {
            if (!DecalWindow.IsOpen)        // it still shows what is in hand
                CancelEdit("the decal is gone with its blocks or its grid");
        }
        else if (e.Hands == null && ReferenceEquals(_content, CurrentContent.Shown) && CurrentContent.Keep() is { } hands)
        {
            (e.Hands, e.HandsSize, e.HandsStudio, e.HandsEmpty) = (hands, Adjust.Keep(), DecalWindow.Remember(), Empty);
            (e.HandsProjection, e.HandsOrientation) = (_settings.Projection, _settings.Orientation);
            Empty = false;
            CurrentContent.Want(ContentRequest.ForEdit(e.Decal.Record, e.Decal.Asset));
            DecalWindow.PickedUp(ContentRequest.For(e.Decal.Record, e.Decal.Asset));
        }
        else if (e.Hands != null && e.Content == null && CurrentContent.Error is { } error)
            CancelEdit($"its content cannot be used: {error}");
    }

    /// <summary>Its content is in hand, in its size: goes to where it is.</summary>
    private static void BeginAtDecal(Edit e)
    {
        if (e.Decal.Destroyed)
            return;
        (e.Content, e.Size) = (_content, Adjust.Keep());
        _settings.Projection = e.Decal.Wrapped ? DecalProjection.Wrap : DecalProjection.Flat;
        if (!HoldAtDecal(e))
            CancelEdit("its grid is not drawn");
    }

    private static bool HoldAtDecal(Edit e)
    {
        Entity grid = e.Decal.Grid;
        if (grid.TryGet<GridRenderComponent>()?.RenderRootEntity is not { IsValid: true } root)
            return false;
        if (!ReferenceEquals(_grid, grid) || !_root.Id.Equals(root.Id))
        {
            Release();
            (_grid, _root) = (grid, root);
            _client!.OnBeforeEntityRemovedFromScene.Add(_grid, GridLeaving);
            _stats.Grids++;
        }
        var (position, normal, top) = TestDecal.AimedAt(e.Decal);
        (_position, _normal) = (FromNumerics(position), FromNumerics(normal));
        // The number that the player sees is counted from upright, as always. The top itself must be exactly the same as before.
        float turned = DecalUp.Turned(ToNumerics(UpFor(grid.Data.GetWorldTransform(), _normal, Camera(), null)), normal, top);
        Adjust.Rotate(turned - Adjust.Rotation);
        _up = FromNumerics(DecalUp.TurnedBack(top, normal, Adjust.Rotation));
        (_carried, _locked, _lockedByClick, _moved, _measuring, _placement, _label, _aimed) = (false, true, false, true, null, null, "", "as it was placed");
        (e.Position, e.Up, e.SizeVersion, e.Rotation) = (_position, _up, Adjust.Version, Adjust.Rotation);
        return true;
    }

    /// <summary>Whether the preview can show instead of the decal: when nobody will see the change, or the player has changed something.</summary>
    private static bool CanOpen(Edit e, string? problem)
    {
        if (problem != null || !_locked || Adjust.Version != e.SizeVersion || !ReferenceEquals(_content, e.Content) || !_position.Equals(e.Position) || !_up.Equals(e.Up)
            || _settings.Projection != (e.Decal.Wrapped ? DecalProjection.Wrap : DecalProjection.Flat))
            return true;
        if (_placement is not { } p || Outdated)
            return false;
        FinishWrap(p);         // also a flat one: the preview must not cover a screen that the decal leaves out
        return p.Masked != null && (!p.NeedsMasks || (_masks is { Ready: true } m && ReferenceEquals(m.Placement, p)));
    }

    /// <summary>Applying would change nothing. More exact than for two decals in one place: a step of 1 cm or 1 degree is a change.</summary>
    private static bool Unchanged(Edit e, Placement placement) =>
        (TestDecal.IsWhole(e.Decal, placement, _content.Content.Asset) || StoodOpen(e.Decal, placement))
        && Vector3.Distance(_position, e.Position) < 0.0005f && Vector3.Distance(_up, e.Up) < 0.001f && MathF.Abs(Adjust.Rotation - e.Rotation) < 0.01f
        && MathF.Abs(Adjust.Width - e.Size.Width) < 0.0005f && MathF.Abs(Adjust.Height - e.Size.Height) < 0.0005f;

    /// <summary>The surface is another one only because a door has moved since the decal was placed.</summary>
    private static bool StoodOpen(TestDecal.PlacedDecal decal, Placement placement) =>
        decal.Parts.Any(f => !f.Pose.Equals(f.Placed, 0.001f)) && !decal.Coverage.HasCuts && decal.Asset.Id == _content.Content.Asset.Id && decal.Wrapped == (placement.Wrap != null);

    private static void Open(Edit e)
    {
        e.Textures = new TexturePin(e.Decal.Patches.Where(p => !p.Destroyed).Select(p => p.Texture).Distinct().ToArray());
        e.Spare = TestDecal.Lend(e.Decal);
        e.Open = true;
        // The preview may need fewer of them, or none on this grid. One that it takes is told its size again before this frame is drawn.
        foreach (DecalEntity spare in e.Spare)
            spare.SetSize(TestDecal.Unseen);
    }

    /// <summary>One of the decal's own render entities, if it can be used there.</summary>
    private static bool TakeSpare(RenderId root, out DecalEntity decal)
    {
        decal = default;
        if (_edit is not { Open: true, Spare.Count: > 0 } e || !e.Decal.Root.Equals(root))
            return false;
        decal = e.Spare[0];
        e.Spare.RemoveAt(0);
        return true;
    }

    /// <summary>Position, size, rotation and projection as they are on the placed decal. New content stays, in the same place.</summary>
    private static void ResetEdit(Edit e)
    {
        if (e.Content == null || e.Decal.Destroyed)
            return;
        Adjust.Restore(e.Size);
        if (!ReferenceEquals(e.Content, _content))
            Adjust.TakeOver(e.Content.Prepared, _content.Prepared);
        _settings.Projection = e.Decal.Wrapped ? DecalProjection.Wrap : DecalProjection.Flat;
        HoldAtDecal(e);
    }

    /// <summary>In hand is the content of the decal that is being changed, without any change.</summary>
    public static bool HasOwnContent => _edit is { Content: { } own } && ReferenceEquals(own.Content.Asset, _content.Content.Asset);

    /// <summary>That content again, with the very same picture: drawing a text anew can look different on a PC without its font.</summary>
    public static void WantOwnContent()
    {
        if (_edit is { } e)
            CurrentContent.Want(ContentRequest.ForEdit(e.Decal.Record, e.Decal.Asset));
    }

    // ---- End

    /// <summary>For the wheel, which hides the preview: applies it as soon as it shows again.</summary>
    public static void ApplySoon()
    {
        if (_edit?.Content == null || _placeWhenReady)
            return;
        _confirmed = false;
        WaitToPlace();
    }

    /// <summary>The placed decal is again exactly as it was, and so are the player's hands.</summary>
    public static void CancelEdit(string reason)
    {
        if (_edit is not { } e)
            return;
        HideDecal();        // what the decal has lent is spare again
        _edit = null;
        try { GiveBack(e); }
        finally { BackToHands(e); }
        Log.Write($"Edit: cancelled ({reason}), decal id={e.Decal.Id} \"{e.Decal.Record.Name}\" {(e.Decal.Destroyed ? "is gone" : "is as it was")}.");
    }

    private static void GiveBack(Edit e)
    {
        if (!e.Open)
            return;
        (e.Open, e.Spare) = (false, []);
        TestDecal.GiveBack(e.Decal);
    }

    /// <summary>The decal that is being changed was destroyed, for example with its ship: nothing may be left on that. The rest is done in the next tick. Must not throw.</summary>
    public static void EditedGone(TestDecal.PlacedDecal decal)
    {
        try
        {
            if (_edit is not { } e || !ReferenceEquals(e.Decal, decal))
            {
                TestDecal.GiveBack(decal);
                return;
            }
            HideDecal();
            GiveBack(e);
        }
        catch (Exception ex) { Log.Write($"Edit: error while the decal was removed: {ex}"); }
    }

    /// <summary>The render entities that a changed decal takes over, as they are shown now: one for each box, then the rest.</summary>
    private static List<DecalEntity> Handles(Edit e) => [.. Decals.Select(s => s.Decal), .. e.Spare];

    /// <summary>The change is made: all the render entities belong to the new decal.</summary>
    private static void EndEdit(Edit e)
    {
        _stats.HandedOn += Decals.Count(s => !s.Lent);
        Decals.Clear();
        (_edit, _masksShown) = (null, false);
        BackToHands(e);
    }

    private static void BackToHands(Edit e)
    {
        if (e.Textures != null)
            TestDecal.Retire(e.Textures);
        Release();
        if (e.Hands is not { } hands)
            return;
        DecalWindow.ForgetBefore();
        e.HandsStudio();
        CurrentContent.Restore(hands);
        RestoreSize(e.HandsSize);
        (_settings.Projection, _settings.Orientation, Empty, _problem, _label) = (e.HandsProjection, e.HandsOrientation, e.HandsEmpty, null, "");
    }
}
