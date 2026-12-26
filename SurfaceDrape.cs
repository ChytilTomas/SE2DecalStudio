using System.Numerics;

namespace SE2DecalStudio;

/// <summary>
/// The other way to lay a picture: it stays straight, as seen from the front, on every level it lies on. Folding a picture over a block that
/// stands in the middle of it tears it: the hull around the block is reached from four sides, and each side brings another part of
/// the picture. So a picture larger than the blocks, or one that would be torn, is laid like this: planes that face the same way as the main one
/// under it show it straight on, sides between two levels stay free, and where the hull ends it is folded round the edge as before. The main one is
/// not always the one aimed at: on a small ramp it is the deck around it, so that the picture does not jump when the aim moves onto the ramp.
///
/// Blocks have panels, frames, recesses and handles. If there are any under the picture, the main plane gets one deep box that shows on all of them as seen
/// from the front. A box for each level would come and go with every small move of the aim, because a narrow one is only found if a node lies on it.
///
/// Only connected surface is reached: from one point to the next either the surface goes on, or there is a closed wall between the two levels.
/// </summary>
internal sealed partial class SurfaceWrap<TBlock>
{
    private const float Facing = 0.44f;         // 63.9 degrees: the steepest slope of the game still counts
    private const float Steepest = 2.05f;       // what such a slope rises on a metre
    private const float Stride = 0.125f;        // half of the smallest block
    private const float Level = 0.24f;          // a wall is looked for this often on its height
    private const float Trim = 0.06f;           // lower things do not block the way
    private const int Tries = 4;                // neighbours that a node is tried from

    private const int Probes = 9;               // across the picture, to find the main plane
    private const float Block = 2.55f;          // on a picture that is large enough, one large block is still a step

    private const float Shallow = 0.2f;         // levels closer than this to the main plane are details of a block; the smallest block has 0.25

    private bool _draped, _torn;
    private bool _inside;                       // the last step ended because the hull hides what is there, not in a gap
    private bool _open;                         // nothing rises above the details of the main plane on this march
    private WrapFace _front;                    // how a straight picture is seen from its front
    private Vector3[] _points = [];             // where each node lies, if it was reached from the front
    private bool[] _marched = [], _beyond = [];
    private readonly List<(float Height, SurfaceHit<TBlock> Hit)> _column = [];

    /// <summary>Whether the picture lies straight instead of being folded over everything.</summary>
    public bool Draped => _draped;

    /// <summary>Where a straight picture is seen from.</summary>
    public Vector3 Front => _front.Normal;
    /// <summary>Higher and lower levels are not part of the same picture any more.</summary>
    private float Tallest => MathF.Max(MathF.Max(MathF.Max(_width, _height) * 0.5f, MathF.Min(MathF.Max(_width, _height), Block)), _draped ? MathF.Abs(HeightOf(_points[_stepsY * _columns + _stepsX])) : 0f) + 0.05f;
    private float HeightOf(Vector3 position) => Vector3.Dot(position - _front.Origin, Front);
    private bool TurnedToFront(Vector3 normal) => Vector3.Dot(normal, Front) > Facing;

    /// <summary>
    /// The picture as seen from the front of the plane that takes up most of it. The aimed one, unless another is clearly larger.
    /// </summary>
    private WrapFace MainPlane(WrapFace aimed)
    {
        float up = Tallest, down = MathF.Max(_width, _height);
        var planes = new List<(Vector3 Normal, Vector3 At, float Area)>();
        for (int i = 0; i < Probes * Probes; i++)
        {
            var p = new Vector2((i % Probes / (Probes - 1f) - 0.5f) * 2f * Inside * _width, (i / Probes / (Probes - 1f) - 0.5f) * 2f * Inside * _height);
            SurfaceHit<TBlock>? top = null;
            foreach (SurfaceHit<TBlock> hit in Cast(aimed.At(p) + aimed.Normal * up, -aimed.Normal, up + down))
                if (top == null || hit.Distance < top.Value.Distance)
                    top = hit;
            if (top is not { } seen || Vector3.Dot(seen.Normal, aimed.Normal) is not (> Facing and var cos))
                continue;
            int known = planes.FindIndex(q => Vector3.Dot(q.Normal, seen.Normal) > SameTilt && MathF.Abs(Vector3.Dot(seen.Position - q.At, q.Normal)) < 0.05f);
            if (known < 0)
                planes.Add((seen.Normal, seen.Position, 1f / cos));
            else
                planes[known] = planes[known] with { Area = planes[known].Area + 1f / cos };
        }
        float AreaFacing(Vector3 normal) => planes.Where(q => Vector3.Dot(q.Normal, normal) > SameTilt).Sum(q => q.Area);
        (Vector3 Normal, Vector3 At, float Area) best = default;
        foreach (var plane in planes)
            if (Vector3.Dot(plane.Normal, aimed.Normal) <= SameTilt && (best.Area == 0f || AreaFacing(plane.Normal) > AreaFacing(best.Normal) || (AreaFacing(plane.Normal) == AreaFacing(best.Normal) && plane.Area > best.Area)))
                best = plane;
        // Not if two others are about as large, as on a bevel between a wall and a roof.
        if (best.Area == 0f || AreaFacing(best.Normal) < AreaFacing(aimed.Normal) * 1.25f
            || planes.Any(q => Vector3.Dot(q.Normal, aimed.Normal) <= SameTilt && Vector3.Dot(q.Normal, best.Normal) <= SameTilt && AreaFacing(q.Normal) * 1.5f > AreaFacing(best.Normal)))
            return aimed;
        Vector3 n = best.Normal, sum = aimed.Normal + n;
        float tilt = 1f + Vector3.Dot(aimed.Normal, n);
        return new WrapFace { Index = 0, Origin = aimed.Origin + n * Vector3.Dot(best.At - aimed.Origin, n), X = Tilted(aimed.X), Y = Tilted(aimed.Y), Normal = n, Straight = true };

        Vector3 Tilted(Vector3 v) => Vector3.Normalize(v - sum * (Vector3.Dot(v, n) / tilt));
    }

    /// <summary>Whether another level lies a little above or below this plane, somewhere under the picture.</summary>
    /// <returns>In steps, the last one tells.</returns>
    private IEnumerable<bool> FindDetails(WrapFace plane)
    {
        float depth = DetailDepth;
        for (int node = 0; node < _owner.Length; node++)
        {
            (float height, bool level) = (float.NegativeInfinity, false);
            foreach (SurfaceHit<TBlock> hit in Cast(plane.At(Point(node)) + plane.Normal * depth, -plane.Normal, depth * 2f))
                if (plane.Height(hit.Position) is var h && h > height)
                    (height, level) = (h, Vector3.Dot(hit.Normal, plane.Normal) > SameTilt);
            if (level && MathF.Abs(height) > Relief)
            {
                yield return true;
                yield break;
            }
            if (node % 16 == 15)
                yield return false;
        }
        yield return false;
    }

    /// <summary>The face that a node is on. One with depth at the height of the node: an edge is reached from the surface, not from the plane.</summary>
    private WrapFace LevelAt(int node) => _faces[_owner[node]] is { Depth: > 0f } deep ? LevelAt(_points[node], deep) : _faces[_owner[node]];
    private static WrapFace LevelAt(Vector3 at, WrapFace deep) =>
        new() { Index = deep.Index, Origin = deep.Origin + deep.Normal * deep.Height(at), X = deep.X, Y = deep.Y, Normal = deep.Normal, Straight = true };

    /// <summary>For a small picture not as deep: that would no longer be the same place.</summary>
    private float DetailDepth => Math.Clamp(MathF.Max(_width, _height) * 0.5f, Relief, Shallow);

    /// <summary>Everything that was reached before is forgotten.</summary>
    /// <param name="start">The surface under the centre; null: the first that is found from there, for a plane with details.</param>
    private IEnumerable<bool> Drape(WrapFace front, WrapFace aimed, SurfaceHit<TBlock>? start, int[] order, float[] distance)
    {
        int centre = _stepsY * _columns + _stepsX;
        _front = front;
        _faces.Clear();
        _refused.Clear();
        Array.Fill(_owner, None);
        Array.Clear(_blocks);
        Array.Clear(_tried);
        Covered = 0;
        (aimed.Nodes, aimed.Low, aimed.High) = (0, 0f, 0f);
        _faces.Add(ReferenceEquals(front, aimed) || front.Depth > 0f ? front : Slope(0, aimed.Origin, aimed.Normal, Vector2.Zero));
        (_points, _marched, _beyond) = (new Vector3[_owner.Length], new bool[_owner.Length], new bool[_owner.Length]);
        _points[centre] = aimed.Origin;
        _draped = true;
        _only = null;
        int origin = centre;
        WrapFace onto = _faces[0];
        if (start is { } aimedAt && front.Depth > 0f && !Lies(front, aimedAt))        // aimed at a slope beside the main plane
            _faces.Add(onto = Slope(1, aimed.Origin, aimed.Normal, Vector2.Zero));
        if (start == null)
            foreach (int node in order)
            {
                Look(Point(node));
                if (_column.Count == 0 || !Lies(_faces[0], _column[0].Hit) || BehindHull(aimed.Origin, _column[0].Hit.Position))
                    continue;
                (start, origin) = (_column[0].Hit, node);
                break;
            }
        if (start is not { } known)
            yield break;
        // Always all of its depth, not only as far as the nodes happen to reach.
        (front.Low, front.High) = (-front.Depth, front.Depth);
        Take(origin, onto, known);
        if (front.Depth == 0f)
            _points[centre] = aimed.Origin;
        foreach (bool step in Pass(order, distance, node => _owner[node] == None && BitOperations.PopCount(_tried[node]) < Tries, (from, node) =>
        {
            if (!_faces[_owner[from]].Straight)
                return null;
            _marched[node] = true;
            if (March(from, Point(node), out bool beyond) is not { } hit)
            {
                _beyond[node] |= beyond;
                return null;
            }
            if (FaceUnder(hit, Point(node)) is not { } face)
                return null;
            return (face, hit);
        }))
            yield return step;
        // Round the ends of the hull. Places that could be reached from the front and are not shown, such as rounded edges, stay free. The main plane
        // comes first: from the front of a block that stands before a corner, the wall beside it would show a part of the picture too far out.
        FindMoving();
        int rounds = _faces.Any(f => f.Straight && f.Index > 0 && f.Nodes > 0) ? 2 : 1;
        for (int round = 0; round < rounds; round++)
        {
            bool main = round == 0;
            Array.Clear(_tried);
            foreach (bool step in Pass(order, distance, node => _owner[node] == None && (_beyond[node] || !_marched[node]) && BitOperations.PopCount(_tried[node]) < Tries,
                (from, node) => (main ? _owner[from] == 0 || !_faces[_owner[from]].Straight : _owner[from] != 0)
                    && Round(from, Point(node)) is var (face, hit) && !face.Straight && Stays(face, hit.Block) && !StandsOn(from, node, hit) ? (face, hit) : null))       // straight on, that place was refused already
                yield return step;
        }
    }

    /// <summary>Goes from a node to another point of the picture as seen from the front, up and down every step between. Null if there is no connected surface.</summary>
    /// <param name="beyond">The hull ends there, or goes on too high or too low.</param>
    private SurfaceHit<TBlock>? March(int node, Vector2 to, out bool beyond)
    {
        beyond = false;
        Vector2 from = Point(node);
        int steps = Math.Max(1, (int)MathF.Ceiling((to - from).Length() / Stride - 0.01f));
        Vector3 at = _points[node];
        SurfaceHit<TBlock>? last = null;
        // Mostly nothing stands in the way: then one ray tells it for all steps.
        float start = HeightOf(at);
        Vector3 whole = _front.At(to) + Front * start - at;         // it may lie a little beside its node
        bool clear = !Stands(at, whole / whole.Length(), whole.Length());
        _open = clear || Cast(at + Front * (MathF.Max(_faces[0].Depth, start) + Relief - start), whole / whole.Length(), whole.Length()).Count == 0;
        for (int i = 1; i <= steps; i++)
        {
            Vector2 p = Vector2.Lerp(from, to, (float)i / steps);
            Next next = StepTo(at, p, clear, start, out last);
            // Not from below a floor back onto the wall above it: from there the way down would be free.
            if (next == Next.Gap && !_inside && StepTo(at, p + new Vector2(0.007f, 0.011f), clear, start, out last) == Next.Surface      // the seam between two blocks
                && !BehindHull(last!.Value.Position, _front.At(p) + Front * HeightOf(last.Value.Position)))
                next = Next.Surface;
            if (next is Next.Gap or Next.Tall)
            {
                beyond = true;
                return null;
            }
            if (last is { } hit)
                at = hit.Position;
        }
        return last;
    }

    private enum Next { Surface, Gap, Tall, Hidden }

    /// <param name="clear">Nothing stands on the way at the level where it started.</param>
    private Next StepTo(Vector3 at, Vector2 p, bool clear, float start, out SurfaceHit<TBlock>? found)
    {
        found = null;
        _inside = false;
        float here = HeightOf(at);
        Vector3 way = _front.At(p) + Front * here - at;
        float length = way.Length(), rise = length * Steepest + Relief;
        way /= length;
        Look(p);
        // Within the depth of one box it does not matter how it gets from one level to the other.
        bool deep = _faces[0].Depth > 0f && MathF.Abs(here) <= _faces[0].Depth;
        if (deep && _column.Count > 0 && MathF.Abs(_column[0].Height) <= _faces[0].Depth)
        {
            if (!_open && (_inside = BehindHull(at, _column[0].Hit.Position)))
                return Next.Gap;
            if (!TurnedToFront(_column[0].Hit.Normal))
                return Next.Hidden;
            found = _column[0].Hit;
            return Next.Surface;
        }
        // Up: the highest level with a closed wall below it.
        foreach (var (height, hit) in _column)
        {
            if (height <= here + rise)
                break;
            // Where blocks touch, their sides inside the hull answer as well.
            if (TurnedToFront(hit.Normal) && WallUp(at, way, length, here, height) && !Buried(at + Front * (height - here + 0.02f), hit.Position + Front * 0.02f))
            {
                // What is seen, not what lies just below it.
                found = _column.FirstOrDefault(c => c.Height >= height && c.Height < height + Trim && TurnedToFront(c.Hit.Normal), (Height: height, Hit: hit)).Hit;
                return Next.Surface;
            }
        }
        bool above = false;
        foreach (var (height, hit) in _column)
        {
            if (height > (deep ? MathF.Max(here + rise, _faces[0].Depth) : here + rise))
            {
                above = true;
                continue;
            }
            // The sides of blocks inside the hull, below a floor for example.
            if (above && deep && !_open && MathF.Abs(height) <= _faces[0].Depth && (_inside = BehindHull(at, hit.Position)))
                return Next.Gap;
            if (!TurnedToFront(hit.Normal))
                return Next.Hidden;         // a steep side covers what is below
            if (height >= here - rise)
            {
                if (height < here + Trim && !(clear && MathF.Abs(here - start) < Relief && MathF.Abs(height - start) < Relief) && Blocked(at, way, length, here, height, out bool tall))
                    return tall ? Next.Tall : Next.Hidden;
                if (!_open && (_inside = BehindHull(at, hit.Position)))
                    return Next.Gap;
                found = hit;
                return Next.Surface;
            }
            if (Buried(at + Front * 0.02f, at + way * length + Front * 0.02f))
                return Next.Tall;
            // Down: the same wall, seen from below.
            if (!WallUp(hit.Position, -way, length, height, here))
                return Next.Gap;
            found = hit;
            return Next.Surface;
        }
        return Next.Gap;
    }

    /// <summary>Goes on from a node over the end of the hull. On a plane with details from the outermost surface right at that end: a floor begins at the threshold, not below the door leaf behind it.</summary>
    private (WrapFace Face, SurfaceHit<TBlock> Hit)? Round(int node, Vector2 to)
    {
        if (Reach(to) is var (face, hit) && !face.Straight)
            return !OutOfPlace(hit) ? (face, hit) : null;
        // Right behind an edge there is too little of the next surface to tell it from a groove.
        Vector2 little = Vector2.Normalize(to - Point(node)) * 0.015f;
        if (!_faces[_owner[node]].Straight)
            return null;
        Look(to - little);
        if (_column.Count == 0 || !Lies(_faces[_owner[node]], _column[0].Hit))
            return null;
        return Reach(to + little) is var (next, further) && !next.Straight && !OutOfPlace(further) ? (next, further with { Position = next.At(to) }) : null;

        (WrapFace Face, SurfaceHit<TBlock> Hit)? Reach(Vector2 to)
        {
            if (_faces[_owner[node]] is not { Depth: > 0f } deep)
                return Walk(_faces[_owner[node]], Point(node), to);
            Vector2 from = Point(node);
            Vector3 at = _points[node];
            float on = 0f, off = 1f;
            for (int i = 0; i < 5; i++)
            {
                float middle = (on + off) / 2f;
                Look(Vector2.Lerp(from, to, middle));
                if (_column.Count > 0 && Lies(deep, _column[0].Hit) && !BehindHull(at, _column[0].Hit.Position))
                    (on, at) = (middle, _column[0].Hit.Position);
                else
                    off = middle;
            }
            return Walk(LevelAt(at, deep), Vector2.Lerp(from, to, on), to);
        }
    }

    /// <summary>What nobody would call the next surface behind an end: the side of a detail of the main plane, or what stands so close to something else that it cannot be seen.</summary>
    private bool OutOfPlace(SurfaceHit<TBlock> hit)
    {
        foreach (SurfaceHit<TBlock> other in Cast(hit.Position + hit.Normal * 0.005f, hit.Normal, Trim))
            if (Vector3.Dot(other.Normal, hit.Normal) < -0.9f)
                return true;
        if (_faces[0].Depth == 0f || MathF.Abs(_faces[0].Height(hit.Position)) > _faces[0].Depth || MathF.Abs(Vector3.Dot(hit.Normal, Front)) > Facing)
            return false;
        Vector3 inside = hit.Position - hit.Normal * 0.02f;
        if (BehindHull(hit.Position + hit.Normal * 0.02f, inside))
            return false;           // that is a floor or another hull, not a detail
        foreach (SurfaceHit<TBlock> top in Cast(inside + Front * (_faces[0].Depth + Relief - _faces[0].Height(inside)), -Front, _faces[0].Depth * 2f + Relief))
            if (Lies(_faces[0], top))
                return true;
        return false;
    }

    /// <summary>Whether this is on a block that stands on the plane which was folded to, a container on the floor for example, and not on a wall behind it. Its sides stay free, like those of what stands on the main plane.</summary>
    private bool StandsOn(int from, int to, SurfaceHit<TBlock> hit)
    {
        WrapFace ground = _faces[_owner[from]];
        if (ground.Straight || ground.Height(hit.Position) < Relief)
            return false;
        Vector3 at = ground.At(Point(from)), way = ground.Direction(Point(to) - Point(from));
        float length = way.Length() + 0.05f;
        way = Vector3.Normalize(way);
        // Neither a trim, which it goes on over, nor a wall.
        return (ground.Height(hit.Position) >= Trim || Cast(at + ground.Normal * Trim, way, length).Count > 0) && Cast(at + ground.Normal * Block, way, length).Count == 0;
    }

    /// <summary>
    /// Whether a place is hidden by what stands beside the way there: below the floor in front of a door, the frame of the door
    /// goes on inside the hull. Looked for above all details.
    /// </summary>
    private bool BehindHull(Vector3 from, Vector3 to)
    {
        float above = HeightOf(from), there = HeightOf(to), over = MathF.Max(_faces[0].Depth, MathF.Max(above, there)) + Relief;
        (from, to) = (from + Front * (over - above), to + Front * (over - there));
        // It may begin right on what it goes into: so from a little further back.
        Vector3 way = to - from;
        return way.LengthSquared() > 1e-8f && Buried(from - Vector3.Normalize(way) * 0.005f, to);
    }

    /// <summary>Everything at one point of the picture that a look from the front meets, the highest first.</summary>
    private void Look(Vector2 p)
    {
        _column.Clear();
        foreach (SurfaceHit<TBlock> hit in Cast(_front.At(p) + Front * Tallest, -Front, Tallest * 2f))
            _column.Add((HeightOf(hit.Position), hit));
        _column.Sort(static (a, b) => b.Height.CompareTo(a.Height));
    }

    /// <summary>Whether a wall without gaps stands between a lower and a higher level, with nothing over the lower one.</summary>
    private bool WallUp(Vector3 low, Vector3 way, float length, float from, float to)
    {
        for (float height = from + 0.05f; ; height += Level)
        {
            bool last = height >= to - 0.03f;
            if (Cast(low + Front * ((last ? to - 0.03f : height) - from) - way * Behind, way, length + Behind * 2f).Count == 0)
                return false;
            if (last)
                return Cast(low + Front * 0.01f, Front, to - from).Count == 0;
        }
    }

    /// <summary>Whether something stands on the surface between two points of about one level, so that they are not seen as connected.</summary>
    /// <param name="tall">It is higher than the picture reaches.</param>
    private bool Blocked(Vector3 at, Vector3 way, float length, float here, float there, out bool tall)
    {
        tall = false;
        if (!Stands(at, way, length))
            return false;
        // Over something thin it goes on, if there is room above it.
        for (float above = 0.3f; above < Tallest; above *= 2f)
        {
            if (Cast(at + Front * above, way, length).Count > 0)
                continue;
            float top = here + above;
            return Cast(at + Front * 0.01f, Front, above).Count > 0 || _column.Any(c => c.Height > there + Trim && c.Height < top);
        }
        tall = true;
        return true;
    }

    private bool Stands(Vector3 at, Vector3 way, float length)
    {
        foreach (SurfaceHit<TBlock> hit in Cast(at + Front * Trim, way, length))
            if (!TurnedToFront(hit.Normal))
                return true;
        return false;
    }

    /// <summary>The straight face of this surface: a known one or a new one.</summary>
    private WrapFace? FaceUnder(SurfaceHit<TBlock> hit, Vector2 p)
    {
        foreach (WrapFace known in _faces)
            if (known.Straight && Lies(known, hit))
                return known;
        if (_frozen || _faces.Count >= MaxFaces)
            return null;
        WrapFace root = _front, face;
        if (Vector3.Dot(hit.Normal, Front) > 0.9995f)
            face = new WrapFace { Index = _faces.Count, Origin = root.Origin + Front * HeightOf(hit.Position), X = root.X, Y = root.Y, Normal = Front, Straight = true };
        else
            face = Slope(_faces.Count, hit.Position, hit.Normal, p);
        // Not a bolt or the rounding of an edge.
        int same = 0;
        foreach (Vector3 side in (ReadOnlySpan<Vector3>)[face.X, -face.X, face.Y, -face.Y])
            foreach (SurfaceHit<TBlock> again in Cast(hit.Position + side * 0.03f + face.Normal * 0.04f, -face.Normal, 0.08f))
                if (MathF.Abs(face.Height(again.Position)) < 0.006f && Vector3.Dot(again.Normal, hit.Normal) > 0.9995f)
                {
                    same++;
                    break;
                }
        if (same < 3)
            return null;
        _faces.Add(face);
        return face;
    }

    /// <summary>
    /// Seen from the front it is the same picture, so along the slope it is longer, and askew if the slope is not in line with the picture.
    /// </summary>
    private WrapFace Slope(int index, Vector3 at, Vector3 normal, Vector2 p)
    {
        float cos = Vector3.Dot(normal, Front);
        Vector3 x = Down(_front.X), y = Down(_front.Y);
        var scale = new Vector2(x.Length(), y.Length());
        (x, y) = (x / scale.X, y / scale.Y);
        bool askew = MathF.Abs(Vector3.Dot(x, y)) > 0.0001f;
        // The two directions at a right angle that are closest to both.
        Vector3 sum = Vector3.Normalize(x + y), off = Vector3.Normalize(x - y), right = (sum + off) * 0.70710678f, top = (sum - off) * 0.70710678f;
        var face = new WrapFace
        {
            Index = index, Origin = at, X = right, Y = top, Normal = normal, Straight = true,
            Scale = askew ? new Vector2(Vector3.Dot(x, right), Vector3.Dot(y, top)) * scale : scale, Shear = askew ? new Vector2(Vector3.Dot(x, top), Vector3.Dot(y, right)) * scale : Vector2.Zero,
        };
        face.Origin -= face.Direction(p);
        return face;

        Vector3 Down(Vector3 v) => v - Front * (Vector3.Dot(v, normal) / cos);
    }

    private static bool Lies(WrapFace face, SurfaceHit<TBlock> hit) =>
        face.Depth > 0f ? Vector3.Dot(face.Normal, hit.Normal) > Facing && MathF.Abs(face.Height(hit.Position)) <= face.Depth
        : Vector3.Dot(face.Normal, hit.Normal) > SameTilt && MathF.Abs(face.Height(hit.Position)) < Relief;

    /// <summary>Like Reached, for a straight picture.</summary>
    private (TBlock? Block, int Face) Seen(Vector2 p, int nearest)
    {
        if (_owner[nearest] != None && _faces[_owner[nearest]] is { Straight: false } side && Enclosed(nearest, p) && SurfaceAt(side, p, out bool under) is { } here && !under)
            return (here.Block, side.Index);
        Look(p);
        SurfaceHit<TBlock>? top = _column.Count > 0 ? _column[0].Hit : null;
        Vector2 off = p - Point(nearest);
        int column = nearest % _columns, row = nearest / _columns, c = column + (off.X < 0f ? -1 : 1), r = row + (off.Y < 0f ? -1 : 1);
        ReadOnlySpan<int> around = [nearest, Index(c, row), Index(column, r), Index(c, r)];
        // Mostly the outermost surface is that of a node beside it.
        bool edge = _faces[0].Depth > 0f && !Enclosed(nearest, p);
        foreach (int node in around)
            if (top is { } hit && node != None && _owner[node] != None && _faces[_owner[node]] is { Straight: true } same && Lies(same, hit))
            {
                if (edge && same.Depth > 0f && BehindHull(_points[node], hit.Position))
                    break;
                return (hit.Block, same.Index);
            }
        bool plain = top is { } outer && TurnedToFront(outer.Normal), end = !plain, folded = false;
        foreach (int node in around)
        {
            if (node == None || _owner[node] == None)
                continue;
            if (!_faces[_owner[node]].Straight)
            {
                folded = true;
                continue;
            }
            if ((p - Point(node)).Length() < 0.001f)
                return (_blocks[node], _owner[node]);
            if (!plain)
                continue;
            if (March(node, p, out bool beyond) is { } hit)
                return FaceUnder(hit, p) is { } face ? (hit.Block, face.Index) : (null, None);
            end |= beyond;
        }
        int walks = 0;
        foreach (int node in around)
        {
            if (!folded || node == None || _owner[node] == None || (!end && _faces[_owner[node]].Straight) || ++walks > 2)
                continue;
            if (Round(node, p) is var (face, hit) && !face.Straight && Stays(face, hit.Block))
                return (hit.Block, face.Index);
        }
        return (null, None);

        int Index(int column, int row) => column < 0 || row < 0 || column >= _columns || row >= _rows ? None : row * _columns + column;
    }
}
