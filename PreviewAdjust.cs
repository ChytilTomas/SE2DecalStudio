using System.Numerics;

namespace SE2DecalStudio;

/// <summary>
/// Size and rotation chosen in the preview. The size is kept for the next one, the rotation is not.
/// No game types, so it can be tested offline.
/// </summary>
internal sealed class PreviewAdjust
{
    public const float MinSize = 0.1f, MaxSize = 10f;
    private const float StepFactor = 1.1f;

    private float _startWidth, _startHeight;
    private float _scale = 1f;      // of both sides together, without any stretching

    public float Width { get; private set; }
    public float Height { get; private set; }

    /// <summary>Degrees clockwise as the player sees it, 0 up to 360.</summary>
    public float Rotation { get; private set; }

    /// <summary>Goes up with every change.</summary>
    public int Version { get; private set; }

    /// <summary>Everything about size and rotation, to go back to.</summary>
    public readonly record struct State(float Width, float Height, float Rotation, float Scale, float StartWidth, float StartHeight);

    public State Keep() => new(Width, Height, Rotation, _scale, _startWidth, _startHeight);

    public void Restore(State kept)
    {
        (Width, Height, Rotation, _scale, _startWidth, _startHeight) = (kept.Width, kept.Height, kept.Rotation, kept.Scale, kept.StartWidth, kept.StartHeight);
        Version++;
    }

    /// <summary>For a new preview: upright. The size from the settings file replaces the player's only when it changed.</summary>
    public void Start(float width, float height)
    {
        if (width == _startWidth && height == _startHeight)
        {
            Rotation = 0f;
            Version++;
            return;
        }
        (_startWidth, _startHeight) = (width, height);
        Reset();
    }

    /// <summary>For content that replaces another: edited text and icons keep the player's size and rotation, anything else starts in its own size.</summary>
    public void Take(Content.PreparedContent before, Content.PreparedContent now)
    {
        Content.DecalContent old = before.Content, content = now.Content;
        bool same = old.Kind == content.Kind && before.FromLibrary == now.FromLibrary && string.Equals(before.LibraryPath, now.LibraryPath, StringComparison.OrdinalIgnoreCase);
        if (now.Size is var (width, height))
        {
            Start(content.Width, content.Height);
            Put(width, height);         // no limits: a long text can be larger than what the player can choose
        }
        else if (same && content.Drawn)
            Reshape(content.Width, content.Height);
        else if (!same || content.Asset != old.Asset)
            Start(content.Width, content.Height);
    }

    /// <summary>For content that is put into a placed decal: another picture gets the room that the one before had, and the rotation stays.</summary>
    public void TakeOver(Content.PreparedContent before, Content.PreparedContent now)
    {
        Content.DecalContent content = now.Content;
        if (now.Size == null && content.Drawn && before.Content.Kind == content.Kind)
            Reshape(content.Width, content.Height);
        else
            FitInto(content.Width, content.Height);
    }

    /// <summary>In its own shape, as large as fits into the size it has now. One of the same shape as before also stays as stretched as it is.</summary>
    private void FitInto(float width, float height)
    {
        if (width == _startWidth && height == _startHeight)
            return;
        _scale = MathF.Min(Width / width, Height / height);
        (_startWidth, _startHeight) = (width, height);
        RestoreShape();
    }

    public void Reset()
    {
        (Width, Height, Rotation, _scale) = (_startWidth, _startHeight, 0f, 1f);
        Version++;
    }

    /// <summary>The same content in a slightly different shape, such as an edited text: keeps the player's scale and rotation.</summary>
    public void Reshape(float width, float height)
    {
        if (width == _startWidth && height == _startHeight)
            return;
        (Width, Height) = (Width * width / _startWidth, Height * height / _startHeight);
        (_startWidth, _startHeight) = (width, height);
        Version++;
    }

    /// <summary>How much larger than its normal size it is, by the side that grew more.</summary>
    public float Factor => _startWidth <= 0f ? 1f : MathF.Max(Width / _startWidth, Height / _startHeight);

    /// <summary>An exact size in metres.</summary>
    public void SetSize(float width, float height) => Put(Math.Clamp(width, MinSize, MaxSize), Math.Clamp(height, MinSize, MaxSize));

    private void Put(float width, float height)
    {
        (Width, Height) = (width, height);
        float byWidth = Width / _startWidth, byHeight = Height / _startHeight;
        if (MathF.Abs(byWidth / byHeight - 1f) < 0.001f)
            _scale = byWidth;
        Version++;
    }

    /// <summary>The content's own size. Keeps the rotation.</summary>
    public void ResetSize()
    {
        _scale = 1f;
        RestoreShape();
    }

    /// <summary>Undoes stretching: the content's own shape, as large as it was before.</summary>
    public void RestoreShape()
    {
        (Width, Height) = (_startWidth * _scale, _startHeight * _scale);
        Version++;
    }

    /// <summary>Both sides by the same factor. Stops where one side reaches its limit, so the shape never changes.</summary>
    public void Scale(int steps)
    {
        float factor = MathF.Pow(StepFactor, steps);
        float largest = MaxSize / MathF.Max(Width, Height), smallest = MinSize / MathF.Min(Width, Height);
        // A size from the settings file may lie outside the limits already: then only move back towards them.
        factor = Math.Clamp(factor, MathF.Min(smallest, 1f), MathF.Max(largest, 1f));
        (Width, Height, _scale) = (Width * factor, Height * factor, _scale * factor);
        Version++;
    }

    /// <summary>Width only.</summary>
    public void Stretch(int steps)
    {
        // One that is beyond the limits already only moves back towards them.
        Width = Math.Clamp(Width * MathF.Pow(StepFactor, steps), MathF.Min(MinSize, Width), MathF.Max(MaxSize, Width));
        Version++;
    }

    public void Rotate(float degrees)
    {
        float turned = (Rotation + degrees) % 360f;
        Rotation = turned < 0f ? turned + 360f : turned;
        if (Rotation >= 360f)       // -tiny + 360 rounds up
            Rotation = 0f;
        Version++;
    }

    /// <summary>
    /// Which way "right" and "up" on the screen go on the surface, as whole steps along its two axes.
    /// Always two different axes, however the camera is tilted.
    /// </summary>
    /// <param name="rightX">Screen right along the surface's own x axis, and so on.</param>
    public static ((int X, int Y) Right, (int X, int Y) Up) ScreenAxes(float rightX, float rightY, float upX, float upY)
    {
        // Compare both ways of pairing them up and take the one that fits better.
        return MathF.Abs(rightX) + MathF.Abs(upY) >= MathF.Abs(rightY) + MathF.Abs(upX)
            ? ((Sign(rightX), 0), (0, Sign(upY)))
            : ((0, Sign(rightY)), (Sign(upX), 0));
        static int Sign(float v) => v < 0f ? -1 : 1;
    }
}

/// <summary>A held key: one step at once, then a steady repeat.</summary>
internal struct KeyRepeat
{
    private const double FirstDelay = 0.4, Interval = 0.06;
    private bool _down;
    private double _next;

    /// <param name="now">Seconds on any steady clock.</param>
    public bool Step(bool down, double now)
    {
        bool pressed = down && !_down;
        _down = down;
        if (!down || (!pressed && now < _next))
            return false;
        _next = now + (pressed ? FirstDelay : Interval);
        return true;
    }
}

/// <summary>
/// Shift with a left click removes decals and with a right click copies them, but Shift also goes with the wheel, the arrow keys, and with placing. So it means removing only while a
/// placed decal is aimed at, and what was done first with it stays until it is let go: after turning, moving, copying or placing, clicks place; after removing one,
/// clicks only remove. A double click so never removes what it has just placed, or places something where it has just removed.
/// </summary>
internal struct RemoveHold
{
    private bool _placing, _removing;

    /// <summary>What is shown: removing instead of placing. The preview is hidden.</summary>
    public bool On { get; private set; }
    /// <summary>A click would remove a decal now.</summary>
    public bool Marks { get; private set; }

    /// <param name="onDecal">A placed decal is under the crosshair.</param>
    /// <param name="adjusts">The wheel or an arrow key is used, or a decal was copied: the preview must be seen.</param>
    /// <returns>Whether this click removes. If not, and not <see cref="On"/>, it places.</returns>
    public bool Step(bool shift, bool onDecal, bool adjusts, bool click)
    {
        if (!shift)
        {
            this = default;
            return false;
        }
        if (adjusts)
            (_placing, _removing) = (true, false);
        On = !_placing && (onDecal || _removing);
        Marks = On && onDecal;
        if (click)
            (_placing, _removing) = (_placing || !On, _removing || Marks);
        return click && Marks;
    }
}

/// <summary>How a decal lies on the hull.</summary>
internal enum DecalProjection
{
    /// <summary>Straight onto the surface from one side, like a slide projector.</summary>
    Flat,
    /// <summary>Folded over edges and into corners, like a sticker.</summary>
    Wrap,
}

/// <summary>What 0 degrees means.</summary>
internal enum DecalOrientation
{
    /// <summary>Upright for the player's body.</summary>
    Engineer,
    /// <summary>In line with the grid's own axes, by the quarter turn that is upright for the player.</summary>
    Surface,
}

/// <summary>Which way is "up" for a decal. All vectors are unit vectors in one common space.</summary>
internal static class DecalUp
{
    /// <summary>
    /// Upright for someone with this forward and up. On a wall in front: their up. On the floor: their
    /// forward. On the ceiling: backward. Slopes lie in between. It only jumps on a surface that faces the same
    /// way as they do, which cannot be seen when forward comes from <see cref="Heading"/>.
    /// </summary>
    public static Vector3 For(Vector3 forward, Vector3 up, Vector3 normal) => Tilt(up, -forward, normal);

    /// <summary>
    /// One direction in line with the armor, in grid space: the grid's up on walls, its forward on floors, roofs and
    /// slopes of 45 degrees or flatter. Upright from one side only, so see <see cref="OfGridNear"/>.
    /// </summary>
    public static Vector3 OfGrid(Vector3 normal)
    {
        Vector3 axis = MathF.Abs(normal.Y) < 0.7f ? Vector3.UnitY : -Vector3.UnitZ;
        return Vector3.Normalize(axis - normal * Vector3.Dot(axis, normal));
    }

    /// <summary>In line with the armor like <see cref="OfGrid"/>, by the quarter turn that is closest to a given "up".</summary>
    /// <param name="current">The direction it has now, if any: kept until another is clearly closer, so that it does not flicker halfway.</param>
    public static Vector3 OfGridNear(Vector3 normal, Vector3 up, Vector3? current = null)
    {
        if (current is { } now)
        {
            Vector3 kept = OfGridNear(normal, now), best = OfGridNear(normal, up);
            return Vector3.Dot(up, kept) > Vector3.Dot(up, best) - 0.15f ? kept : best;
        }
        Vector3 a = OfGrid(normal), b = Vector3.Cross(normal, a);
        float alongA = Vector3.Dot(up, a), alongB = Vector3.Dot(up, b);
        return MathF.Abs(alongA) >= MathF.Abs(alongB) - 0.001f ? (alongA < 0f ? -a : a) : (alongB < 0f ? -b : b);
    }

    /// <summary>
    /// For a wrapped decal whose middle goes over an edge: it keeps its direction, though another quarter turn may be closer to upright there. Only
    /// when it would lie more than about 80 degrees off is it turned upright.
    /// </summary>
    /// <param name="up">Upright on this surface.</param>
    /// <param name="carried">The direction it has, brought to this normal by <see cref="Tilt"/>.</param>
    /// <param name="upright">It is as it would be without this: nothing to keep any more.</param>
    public static Vector3 OverEdge(Vector3 normal, Vector3 up, Vector3 carried, out bool upright)
    {
        Vector3 kept = InLine(normal, carried), best = OfGridNear(normal, up);
        if (Vector3.Dot(up, kept) < 0.17f)
        {
            upright = true;
            return best;
        }
        upright = Vector3.Dot(kept, best) > 0.9999f;
        return kept;
    }

    /// <summary>In line with the armor, without turning a direction that came over an edge. A surface that faces three ways, such as a corner slope, has
    /// no direction in line with all its neighbours: there it stays as it came.</summary>
    public static Vector3 InLine(Vector3 normal, Vector3 carried)
    {
        Vector3 n = Vector3.Abs(normal);
        return MathF.Min(n.X, MathF.Min(n.Y, n.Z)) > 0.01f ? carried : OfGridNear(normal, carried);
    }

    /// <summary>
    /// Where someone looks, level with their body. From the view's right, which stays level when they look up or
    /// down. Not the body's forward: from a seat the player can look behind it.
    /// </summary>
    public static Vector3 Heading(Vector3 up, Vector3 viewRight, Vector3 bodyForward)
    {
        Vector3 heading = Vector3.Cross(up, viewRight);
        return heading.LengthSquared() > 0.01f ? Vector3.Normalize(heading) : bodyForward;
    }

    /// <summary>How far a picture with this top is turned from one with that "up": degrees clockwise as seen from outside, 0 up to 360.</summary>
    public static float Turned(Vector3 up, Vector3 normal, Vector3 top)
    {
        Vector3 right = Vector3.Cross(up, normal);
        float degrees = MathF.Atan2(Vector3.Dot(top, right), Vector3.Dot(top, up)) * 180f / MathF.PI;
        if (MathF.Abs(degrees - MathF.Round(degrees)) < 0.05f)
            degrees = MathF.Round(degrees);     // rounding on the way through the save
        return (degrees + 360f) % 360f;
    }

    /// <summary>The "up" from which a picture with this top is turned by so many degrees: the way back from <see cref="Turned"/>.</summary>
    public static Vector3 TurnedBack(Vector3 top, Vector3 normal, float degrees)
    {
        var (sin, cos) = MathF.SinCos(degrees * MathF.PI / 180f);
        return Vector3.Normalize(top * cos - Vector3.Cross(top, normal) * sin);
    }

    /// <summary>Takes an "up" along when the surface tilts from one normal to another, without turning it.</summary>
    public static Vector3 Tilt(Vector3 up, Vector3 from, Vector3 to)
    {
        float cos = Vector3.Dot(from, to);
        if (cos > -0.999f)
            up -= (from + to) * (Vector3.Dot(up, to) / (1f + cos));
        // Else a surface facing straight away: any direction is as good. Rounding is removed either way.
        up -= to * Vector3.Dot(up, to);
        return Vector3.Normalize(up);
    }
}

/// <summary>Which game actions must wait while the preview is open.</summary>
internal static class PreviewInput
{
    /// <summary>
    /// True if the action uses one of the preview's own inputs, or nothing but modifier keys (sprint, boost).
    /// A modifier together with another key stays with the game: Ctrl+X, Shift+F5, Alt+F4. Except undo and redo, which are the preview's own.
    /// </summary>
    /// <param name="inputs">Every key and button of the action, modifiers included.</param>
    /// <param name="withCtrl">Keys that are the preview's own only together with Ctrl.</param>
    /// <param name="ctrl">Ctrl is held.</param>
    public static bool KeepFromGame<T>(ReadOnlySpan<T> inputs, HashSet<T> captured, HashSet<T> modifiers, HashSet<T> withCtrl, bool ctrl)
    {
        bool onlyModifiers = inputs.Length > 0;
        foreach (T input in inputs)
        {
            if (captured.Contains(input) || (ctrl && withCtrl.Contains(input)))
                return true;
            onlyModifiers &= modifiers.Contains(input);
        }
        return onlyModifiers;
    }
}
