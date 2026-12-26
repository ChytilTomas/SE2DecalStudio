using System.Diagnostics;
using Keen.Game2.Client.GameSystems.Decals;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.Core.Render.Materials;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Render.Contracts;

namespace SE2DecalStudio.Game;

/// <summary>One box a decal is projected through: X/Y around Local, Size.Z from its front into the surface.</summary>
/// <param name="Front">How far its front is above the surface.</param>
/// <param name="Skew">How the picture lies in it, if it does not fill it. Then it needs a texture of its own.</param>
internal readonly record struct DecalBox(RelativeTransform Local, Vector3 Size, DecalFalloff Falloff, float Front, PictureSkew? Skew = null);

/// <summary>
/// Everything that defines where and how a decal is projected, in grid space. The preview shows one and
/// placing uses that same object, so the two cannot differ. Client scene tick only (shared buffers).
/// </summary>
internal sealed class Placement
{
    /// <summary>Sample points under a decal, see SurfaceFit.</summary>
    public const int Samples = 81;

    private static readonly List<float>[] Heights = Enumerable.Range(0, Samples).Select(_ => new List<float>()).ToArray();

    public required Entity Grid { get; init; }
    public required RootEntity Root { get; init; }
    /// <summary>The point on the surface under the decal's centre, and the surface normal there.</summary>
    public required Vector3 Position { get; init; }
    public required Vector3 Normal { get; init; }
    /// <summary>The decal's axes at the surface: -Z goes into it. A large wrapped one can lie straight on another plane, see SurfaceWrap.Front.</summary>
    public required RelativeTransform Flat { get; init; }
    /// <summary>The projection box: X/Y around it, Size.Z from its front into the surface.</summary>
    public required RelativeTransform Local { get; init; }
    /// <summary>X and Y are the picture's; the box of a slope can be longer.</summary>
    public required Vector3 Size { get; init; }
    public required DecalFalloff Falloff { get; init; }
    public required float Low { get; init; }
    public required float High { get; init; }
    /// <summary>How far the front of the box is above Flat.</summary>
    public required float Front { get; init; }
    /// <summary>How many of the sample points have connected surface. 0: none under the centre either.</summary>
    public required int Covered { get; init; }
    public int Points { get; init; } = Samples;
    /// <summary>All boxes. A flat decal has the one above, a wrapped one a box for each plane it lies on.</summary>
    public required IReadOnlyList<DecalBox> Boxes { get; init; }
    /// <summary>What the preview shows on. The renderer takes most moving parts for another kind of surface than the hull; a placed decal has patches of its own for them.</summary>
    public required DecalFlags Surfaces { get; init; }
    public const DecalFlags WithParts = DecalFlags.Blocks | DecalFlags.FloatingObjects;

    // Only for a wrapped decal.
    public SurfaceWrap<Entity>? Wrap { get; private init; }
    private int[] _boxOfFace = [];
    /// <summary>
    /// For each box, whether it would show parts of the picture a second time elsewhere, as far as a quick look tells. Until its mask is ready it
    /// is better not shown at all. The same for one that needs a picture drawn askew. Hardly ever the first one: something must follow the aim, and alone it looks like a flat decal.
    /// </summary>
    public bool[] Doubles { get; private set; } = [];
    /// <summary>For each box, whether it must show only its own part of the picture. Null until <see cref="Finish"/>.</summary>
    public bool[]? Masked { get; private set; }
    /// <summary>Which part is on which block and box, if a box is masked or there are moving parts. A moving part counts as a block of its own.</summary>
    public CoverageMap<Entity>? Coverage { get; private set; }
    private CoverageMap<Entity>? _covering;     // until it is done
    private GlowingParts? _glowing;             // the same
    /// <summary>The blocks and moving parts that were met while measuring, also those that it does not lie on.</summary>
    private HashSet<Entity> _under = [];
    /// <summary>For each box the cells on screens and lamps, as far as a quick look tells, across the box itself, also if the picture lies askew in it. Null: none.</summary>
    private ClearArea?[]? _glow;
    /// <summary>There seem to be screens or lamps under it.</summary>
    public bool Glows => _glow != null;
    public bool NeedsMasks => Masked != null && (Array.IndexOf(Masked, true) >= 0 || Coverage?.HasClear == true);
    /// <summary>Nothing of the decal would show: there are only screens and lamps.</summary>
    public bool OnlyClear { get; private set; }
    /// <summary>Which block is where is known already, so that a click need not find out.</summary>
    public bool IsCovered => Masked != null && Coverage != null;

    /// <summary>
    /// Same convention as the game's armor impact decals: placement in grid space, box looking straight into
    /// the surface (normal alignment 1), box front pulled out by SurfaceOffset * depth. On curved or stepped
    /// parts the box grows to cover the surface's measured rise and fall.
    /// </summary>
    /// <param name="up">The direction of the picture's top along the surface at rotation 0.</param>
    /// <param name="rotation">Degrees clockwise as seen from outside.</param>
    /// <returns>Begun, not done: a large wrapped one takes longer than one frame has.</returns>
    public static Measuring Measure(Session client, Entity grid, RootEntity root, Vector3 position, Vector3 normal, Vector3 up,
        float width, float height, float rotation, TestDecalSettings settings) =>
        settings.Projection == DecalProjection.Wrap
            ? MeasureWrapped(client, grid, root, position, normal, up, width, height, rotation, settings)
            : new(null, () => MeasureFlat(client, grid, root, position, normal, up, width, height, rotation, settings));

    /// <summary>A placement that is being measured, with the values it was begun with.</summary>
    public sealed class Measuring(SurfaceWrap<Entity>? wrap, Func<Placement> done)
    {
        /// <summary>Goes on until it is done or told to pause; then null.</summary>
        /// <param name="before">What is shown now. If this is the same, it is not looked at any closer.</param>
        public Placement? Work(Session client, Placement? before, Func<bool> pause)
        {
            if (_made == null)
            {
                if (wrap?.Work(pause) == false)
                    return null;
                _made = done();
            }
            if (before?.SameAs(_made) == true)
                return _made;
            long started = Stopwatch.GetTimestamp();
            bool ready = _made.Prepare(client, pause);
            Prepared += Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            return ready ? _made : null;
        }

        private Placement? _made;
        /// <summary>Milliseconds for what only the preview needs, see <see cref="Prepare"/>.</summary>
        public double Prepared { get; private set; }
    }

    private static Placement MeasureFlat(Session client, Entity grid, RootEntity root, Vector3 position, Vector3 normal, Vector3 up,
        float width, float height, float rotation, TestDecalSettings settings)
    {
        WorldTransform gridWorld = grid.Data.GetWorldTransform();
        var parameters = new DecalPlacementParameters(position, normal) { UpHint = up };
        float angle = rotation * MathF.PI / 180f;
        RelativeTransform flat = parameters.GetTransform(angle, 1f, 0f);
        float reach = Reach(width, height);

        int used = 0;
        bool parts = false;
        var under = new HashSet<Entity>();
        IReadOnlyList<float> HeightsAt(float x, float y)
        {
            List<float> heights = Heights[used++];
            heights.Clear();
            foreach (VisibleSurface.Hit hit in SurfacesAt(client, gridWorld, flat, reach, x, y))
                if (ReferenceEquals(hit.Grid, grid))
                {
                    heights.Add(reach - hit.Distance);
                    parts |= hit.Block != null && MovingParts.Of(client, hit.Block) != null;
                    if (hit.Surface is { } surface)
                        under.Add(surface);
                }
            return heights;
        }

        bool onSurface = false;
        foreach (float h in HeightsAt(0f, 0f))
            onSurface |= MathF.Abs(h) < 0.02f;
        used = 0;
        var (low, high, covered) = !onSurface ? (0f, 0f, 0) : SurfaceFit.Measure(width, height, reach, HeightsAt);
        if (!settings.FitToSurface)
            (low, high) = (0f, 0f);

        float front = high + settings.Depth * settings.SurfaceOffset;
        var size = new Vector3(width, height, settings.Depth + high - low);
        // The renderer's fade distance is a fraction of the box depth: keep it constant in metres.
        // Angle: full strength while cos(tilt) >= sin(FalloffAngle), so FalloffAngle = 90 - start angle.
        DecalFalloff falloff = DecalFalloff.Default;
        falloff.FalloffZ *= settings.Depth / size.Z;
        falloff.FalloffAngle = (90f - settings.FadeStartAngle) * MathF.PI / 180f;

        var box = new DecalBox(parameters.GetTransform(angle, 1f, front), size, falloff, front);
        return new Placement
        {
            Grid = grid, Root = root, Position = position, Normal = normal, Flat = flat,
            Local = box.Local, Size = size, Falloff = falloff,
            Low = low, High = high, Front = front, Covered = covered, Boxes = [box], Surfaces = parts ? WithParts : DecalFlags.Blocks, _under = under,
        };
    }

    /// <summary>
    /// A box on every plane that the picture reaches when it is folded over the hull. Each has the size of the whole picture, so
    /// that it needs no texture of its own, and is thin, so that it shows on its own plane only.
    /// </summary>
    private static Measuring MeasureWrapped(Session client, Entity grid, RootEntity root, Vector3 position, Vector3 normal, Vector3 up,
        float width, float height, float rotation, TestDecalSettings settings)
    {
        RelativeTransform flat = new DecalPlacementParameters(position, normal) { UpHint = up }.GetTransform(rotation * MathF.PI / 180f, 1f, 0f);
        var met = new HashSet<Entity>();
        var wrap = SurfaceWrap<Entity>.Begin(RaysOn(client, grid, met), ToNumerics(position), ToNumerics(normal),
            ToNumerics(Right(flat)), ToNumerics(Up(flat)), width, height, MovingParts.BlockOf);
        return new(wrap, () => FromWrap(client, wrap, met, flat, grid, root, position, normal, up, width, height, settings));
    }

    private static Placement FromWrap(Session client, SurfaceWrap<Entity> wrap, HashSet<Entity> met, RelativeTransform flat, Entity grid, RootEntity root, Vector3 position, Vector3 normal, Vector3 up,
        float width, float height, TestDecalSettings settings)
    {
        var boxes = new List<DecalBox>();
        var boxOfFace = new int[wrap.Faces.Count];
        foreach (WrapFace face in wrap.Faces)
        {
            boxOfFace[face.Index] = -1;
            if (face.Nodes == 0 && face.Index > 0)
                continue;
            float front = face.High + settings.WrapReach;
            System.Numerics.Vector2 area = face.Box(width, height);
            var size = new Vector3(area.X, area.Y, front - face.Low + settings.WrapReach);
            // Full strength up to half the reach on both sides, then fading out.
            DecalFalloff falloff = DecalFalloff.Default;
            falloff.FalloffZ = settings.WrapReach * 0.5f / size.Z;
            falloff.FalloffAngle = (90f - settings.FadeStartAngle) * MathF.PI / 180f;
            // The one aimed at as it is: turning it into axes and back would lose a little. The first can also be a larger plane beside that.
            RelativeTransform local = face.Index == 0 && face.Scale == System.Numerics.Vector2.One && !face.Askew
                && Vector3.Distance(FromNumerics(face.Origin), position) < 0.0001f && Vector3.Dot(FromNumerics(face.Normal), normal) > 0.99999f
                ? new RelativeTransform(position + normal * front, flat.Orientation)
                : new DecalPlacementParameters(FromNumerics(face.Origin), FromNumerics(face.Normal)) { UpHint = FromNumerics(face.Y) }.GetTransform(0f, 1f, front);
            boxOfFace[face.Index] = boxes.Count;
            boxes.Add(new DecalBox(local, size, falloff, front, face.Skew(width, height)));
        }
        DecalBox first = boxes[0];
        HashSet<Entity> under = wrap.Nodes().Select(n => n.Block).OfType<Entity>().ToHashSet();
        return new Placement
        {
            Grid = grid, Root = root, Position = position, Normal = normal, Flat = flat,
            Local = first.Local, Size = new Vector3(width, height, first.Size.Z), Falloff = first.Falloff,
            Low = wrap.Faces[0].Low, High = wrap.Faces[0].High, Front = first.Front, Covered = wrap.Covered, Points = wrap.NodeCount,
            Surfaces = under.Any(b => MovingParts.BlockOf(b) != null || MovingParts.Of(client, b) != null) ? WithParts : DecalFlags.Blocks, _under = met,
            Boxes = boxes, Wrap = wrap, _boxOfFace = boxOfFace, Doubles = new bool[boxes.Count],
        };
    }

    /// <summary>The surfaces of one grid, in its own space, wherever it is at that moment. A moving part counts as a block of its own. For one thread and one caller at a time, like VisibleSurface.</summary>
    private static SurfaceRays<Entity> RaysOn(Session client, Entity grid, HashSet<Entity>? met = null)
    {
        var hits = new List<SurfaceHit<Entity>>();
        return (from, direction, length) =>
        {
            hits.Clear();
            WorldTransform gridWorld = grid.Data.GetWorldTransform();
            foreach (VisibleSurface.Hit hit in VisibleSurface.CastAll(client, WorldTransform.Transform(FromNumerics(from), gridWorld),
                         WorldTransform.TransformDirection(FromNumerics(direction), gridWorld), length))
            {
                if (!ReferenceEquals(hit.Grid, grid))
                    continue;
                Vector3 normal = WorldTransform.TransformDirectionInv(hit.Normal, gridWorld);
                hits.Add(new(ToNumerics((Vector3)WorldTransform.TransformInv(hit.Position, gridWorld)),
                    System.Numerics.Vector3.Normalize(ToNumerics(normal)), hit.Distance, hit.Surface));
                if (hit.Surface is { } surface)
                    met?.Add(surface);
            }
            return hits;
        };
    }

    /// <summary>Whether a decal lies as this one does, on the same blocks.</summary>
    public bool SameAs(Placement other) =>
        ReferenceEquals(Grid, other.Grid) && Root.Id.Equals(other.Root.Id) && Boxes.Count == other.Boxes.Count && MathF.Abs(Front - other.Front) < 0.001f
        && (Wrap != null ? other.Wrap != null && Wrap.SameAs(other.Wrap)
            : other.Wrap == null && Surfaces == other.Surfaces && Covered == other.Covered && Size.Equals(other.Size, 0.001f) && Vector3.Distance(Local.Position, other.Local.Position) < 0.0005f
              && Vector3.Distance(Right(Local), Right(other.Local)) < 0.0005f && Vector3.Distance(Up(Local), Up(other.Local)) < 0.0005f && _under.SetEquals(other._under));

    /// <summary>
    /// For a preview that moves, before <see cref="Finish"/> knows it for certain: fills <see cref="Doubles"/>, and finds where it must keep clear. Little by little: the first
    /// time a model is met, that takes longer than a frame. Apart from measuring, because one that is the same as before needs it only once.
    /// </summary>
    private bool Prepare(Session client, Func<bool> pause)
    {
        if (_quick == null)
        {
            if (Wrap != null && Boxes.Count > 1)
            {
                if (Wrap.LeaksAtAGlance(pause) is not { } leaks)
                    return false;
                for (int i = 1; i < leaks.Length; i++)
                    if (_boxOfFace[i] >= 0)
                        Doubles[_boxOfFace[i]] = leaks[i];
            }
            _quick = GlowingParts.Quick(client, Grid, Boxes, _under);
        }
        if (!_quick.Work(pause))
            return false;
        _glow = _quick.Clear();
        return true;
    }
    private GlowingParts? _quick;

    /// <summary>Whether <see cref="LiveCuts"/> has anything for a box, as far as is known now.</summary>
    public bool HasLiveCuts(int box) =>
        Masked == null ? _glow?[box] != null
        : Boxes[box].Skew != null ? Coverage?.HasClearIn(box) == true && _glow?[box] != null
        : Masked[box] || Coverage?.HasClearIn(box) == true;

    /// <summary>What a box must not show, across the box.</summary>
    public CutMap LiveCuts(int box) =>
        Masked == null || Boxes[box].Skew != null ? new(new bool[CoverageMap<Entity>.Side * CoverageMap<Entity>.Side], CoverageMap<Entity>.Side, null, _glow![box]) : Coverage!.Cuts(box, Masked[box]);

    /// <summary>
    /// The slow last step, for when it has come to rest: finds the boxes of a wrapped decal that would also paint where they do not
    /// belong, for example across a gap in the same plane, and the screens and lamps that any decal must keep clear of.
    /// </summary>
    /// <returns>Whether it is done, or was told to pause.</returns>
    public bool Finish(Session client, Func<bool> pause)
    {
        if (Masked != null)
            return true;
        if (_covering == null)
        {
            if (Wrap?.FindLeaks(pause) == false)
                return false;
            // With moving parts it is needed in any case. Their shapes are fine: finding out within a click would be a frame that hangs.
            if (Wrap?.Faces.Any(f => f.Leaks) != true && (Wrap == null || Surfaces != WithParts))
            {
                _glowing ??= new GlowingParts(client, Grid, Boxes, _under);
                if (!_glowing.Work(pause))
                    return false;
                if (_glowing.Shapes.Count == 0)
                {
                    (Masked, _glowing) = (new bool[Boxes.Count], null);
                    return true;
                }
                _glowing = null;        // once more below, with every block that is found then
            }
            _covering = Cover(client, false);
        }
        if (_glowing == null)
        {
            if (!_covering.Work(pause))
                return false;
            _glowing = new GlowingParts(client, Grid, Boxes, _covering.AllBlocks.Concat(_under));
        }
        if (!_glowing.Work(pause))
            return false;
        _glowing.Apply(_covering);
        _glowing = null;
        OnlyClear = _covering.HasClear && !_covering.ShowsAnything();
        var masked = new bool[Boxes.Count];
        foreach (WrapFace face in Wrap?.Faces ?? [])
            if (face.Leaks && _boxOfFace[face.Index] >= 0)
                masked[_boxOfFace[face.Index]] = _covering.Patches.Contains(_boxOfFace[face.Index]);        // without any part that was found it would not show at all
        (Coverage, Masked, _covering) = (_covering, masked, null);
        return true;
    }

    /// <summary>
    /// Whether the hull is still as it was for <see cref="Finish"/>, without measuring every part of it again: the same planes, and every block
    /// still where it was. The click would stand still for a moment otherwise.
    /// </summary>
    /// <param name="measured">The planes were just measured again.</param>
    public bool StillFits(Session client, bool measured)
    {
        if (Coverage == null)
            return false;
        if (Wrap == null)       // how high the surface is, the preview looks at several times a second
        {
            WorldTransform gridWorld = Grid.Data.GetWorldTransform();
            return Coverage.Examples().All(e => e.Block != null && ReferenceEquals(BlockShownOn(client, gridWorld, e.X * Size.X, e.Y * Size.Y), e.Block));
        }
        return (measured || Wrap.SameAs(SurfaceWrap<Entity>.Measure(RaysOn(client, Grid), ToNumerics(Position), ToNumerics(Normal), ToNumerics(Right(Flat)), ToNumerics(Up(Flat)), Size.X, Size.Y, MovingParts.BlockOf)))
        && Coverage.Examples().All(e => Wrap.At(new(e.X * Size.X, e.Y * Size.Y)) is var (block, face) && block != null && ReferenceEquals(block, e.Block) && _boxOfFace[face] == e.Patch);
    }

    /// <summary>Finds out which part of the decal is on which block and box, as the hull is now. A moving part counts as a block of its own.</summary>
    /// <param name="atOnce">Otherwise it is only begun.</param>
    public CoverageMap<Entity> Cover(Session client, bool atOnce = true)
    {
        if (Wrap != null)
        {
            var coverage = CoverageMap<Entity>.Begin((x, y) =>
                Wrap.At(new(x * Size.X, y * Size.Y)) is var (block, face) && block != null && _boxOfFace[face] >= 0 ? (block, _boxOfFace[face]) : default,
                Wrap.Nodes().Where(n => n.Block != null && _boxOfFace[n.Face] >= 0).Select(n => (n.At.X / Size.X, n.At.Y / Size.Y, n.Block!, _boxOfFace[n.Face])));
            return atOnce ? AtOnce(coverage) : coverage;
        }
        // The grid can move meanwhile.
        var flat = CoverageMap<Entity>.Begin((x, y) => (BlockShownOn(client, Grid.Data.GetWorldTransform(), x * Size.X, y * Size.Y), 0));
        return atOnce ? AtOnce(flat) : flat;

        CoverageMap<Entity> AtOnce(CoverageMap<Entity> coverage)
        {
            coverage.Work(static () => false);
            var glowing = new GlowingParts(client, Grid, Boxes, coverage.AllBlocks.Concat(_under));
            glowing.Work(static () => false);
            glowing.Apply(coverage);
            return coverage;
        }
    }

    /// <summary>
    /// The block or moving part the decal shows on at (x, y) metres from its centre: the outermost surface inside the box.
    /// A block hidden behind another does not count, so a decal does not move onto it when the front one goes.
    /// </summary>
    public Entity? BlockShownOn(Session client, WorldTransform gridWorld, float x, float y)
    {
        float reach = MathF.Max(Reach(Size.X, Size.Y), MathF.Max(Front, Size.Z - Front));
        Entity? block = null;
        float best = float.NegativeInfinity;
        foreach (VisibleSurface.Hit hit in SurfacesAt(client, gridWorld, Flat, reach, x, y))
        {
            float height = reach - hit.Distance;
            if (!ReferenceEquals(hit.Grid, Grid) || height <= best || height < Front - Size.Z || height > Front)
                continue;
            best = height;
            block = hit.Surface;
        }
        return block;
    }

    /// <summary>
    /// Moves the centre sideways and back onto the surface there, and takes over that surface's tilt.
    /// Without any surface it stays in the plane.
    /// </summary>
    public (Vector3 Position, Vector3 Normal) Moved(Session client, Vector3 offset)
    {
        if (Wrap != null)
            return Wrap.Push(new(Vector3.Dot(offset, Right(Flat)), Vector3.Dot(offset, Up(Flat)))) is var (pushed, face)
                ? (FromNumerics(pushed), FromNumerics(face.Normal))
                : (Position, Normal);
        WorldTransform gridWorld = Grid.Data.GetWorldTransform();
        Vector3 normal = Normal;
        var flat = new RelativeTransform(Position + offset, Flat.Orientation);
        float reach = Reach(Size.X, Size.Y), best = float.PositiveInfinity;
        foreach (VisibleSurface.Hit hit in SurfacesAt(client, gridWorld, flat, reach, 0f, 0f))
        {
            float height = reach - hit.Distance;
            if (!ReferenceEquals(hit.Grid, Grid) || MathF.Abs(height) >= MathF.Abs(best))
                continue;
            best = height;
            normal = WorldTransform.TransformDirectionInv(hit.Normal, gridWorld);
            normal.Normalize();
        }
        return (float.IsPositiveInfinity(best) ? flat.Position : flat.Position + Normal * best, normal);
    }

    /// <summary>Whether two projections are the same to the eye: 1 cm and about 1 degree.</summary>
    public static bool Same(in RelativeTransform a, Vector3 sizeA, in RelativeTransform b, Vector3 sizeB) =>
        Vector3.Distance(a.Position, b.Position) < 0.01f
        && Vector3.Distance(sizeA, sizeB) < 0.01f
        && Vector3.Dot(a.Orientation.GetForward(), b.Orientation.GetForward()) > 0.9998f
        && Vector3.Dot(Up(a), Up(b)) > 0.9998f;

    public static Vector3 Right(in RelativeTransform t) => RelativeTransform.TransformDirection(Vector3.Right, t);
    public static Vector3 Up(in RelativeTransform t) => RelativeTransform.TransformDirection(Vector3.Up, t);

    private static System.Numerics.Vector3 ToNumerics(Vector3 v) => new(v.X, v.Y, v.Z);
    private static Vector3 FromNumerics(System.Numerics.Vector3 v) => new(v.X, v.Y, v.Z);

    /// <summary>The picture's border on the surface, in grid space, in pairs of points.</summary>
    public IEnumerable<(Vector3 From, Vector3 To)> Border()
    {
        if (Wrap != null)
        {
            System.Numerics.Vector3? last = null;
            foreach (System.Numerics.Vector3? point in Wrap.Border())
            {
                if (last is { } from && point is { } to)
                    yield return (FromNumerics(from), FromNumerics(to));
                last = point;
            }
            yield break;
        }
        Vector3 centre = Position + Normal * (High + 0.01f), x = Right(Flat) * (Size.X * 0.5f), y = Up(Flat) * (Size.Y * 0.5f);
        Vector3 a = centre - x - y, b = centre + x - y, c = centre + x + y, d = centre - x + y;
        yield return (a, b);
        yield return (b, c);
        yield return (c, d);
        yield return (d, a);
    }

    /// <summary>The decal's axes on a surface at rotation 0.</summary>
    public static RelativeTransform Axes(Vector3 position, Vector3 normal, Vector3 up) =>
        new DecalPlacementParameters(position, normal) { UpHint = up }.GetTransform(0f, 1f, 0f);

    /// <summary>How far above and below the aim point surfaces are looked for.</summary>
    private static float Reach(float width, float height) => MathF.Max(width, height) * 0.5f;

    private static List<VisibleSurface.Hit> SurfacesAt(Session client, WorldTransform gridWorld, RelativeTransform flat, float reach, float x, float y)
    {
        Vector3 inward = WorldTransform.TransformDirection(flat.Orientation.GetForward(), gridWorld);
        Vector3D start = WorldTransform.Transform(RelativeTransform.Transform(new Vector3(x, y, reach), flat), gridWorld);
        return VisibleSurface.CastAll(client, start, inward, reach * 2f);
    }
}
