using System.Numerics;

namespace SE2DecalStudio;

/// <summary>One place where a ray meets a surface that faces it.</summary>
internal readonly record struct SurfaceHit<TBlock>(Vector3 Position, Vector3 Normal, float Distance, TBlock? Block) where TBlock : class;

/// <summary>Every surface along a ray that faces it, in any order. The list is only valid until the next call.</summary>
/// <param name="direction">A unit vector.</param>
internal delegate IReadOnlyList<SurfaceHit<TBlock>> SurfaceRays<TBlock>(Vector3 from, Vector3 direction, float length) where TBlock : class;

/// <summary>How the flat picture lies on one plane of the hull: moved and turned, never mirrored.</summary>
internal sealed class WrapFace
{
    public required int Index { get; init; }
    /// <summary>Where the picture's centre would be on this plane. Often in the air or inside the hull.</summary>
    public required Vector3 Origin { get; set; }
    /// <summary>The picture's right and top on this plane. If it lies askew: the directions between, at a right angle.</summary>
    public required Vector3 X { get; init; }
    public required Vector3 Y { get; init; }
    public required Vector3 Normal { get; init; }
    /// <summary>How much longer it is here along X and Y. Only a slope under a picture that is laid straight has other than 1.</summary>
    public Vector2 Scale { get; init; } = Vector2.One;
    /// <summary>It shows the picture as seen from the front of the first face, see SurfaceWrap.Drape.</summary>
    public bool Straight { get; init; }
    /// <summary>How far a metre to the picture's right goes along Y, and one to its top along X. Not 0 on a slope that is not in line with the picture.</summary>
    public Vector2 Shear { get; init; }
    public bool Askew => Shear != Vector2.Zero;
    /// <summary>How far the surface rises and falls around the plane.</summary>
    public float Low { get; internal set; }
    public float High { get; internal set; }
    /// <summary>More than 0: it shows on everything that is turned to its front and at most this far above or below its plane.</summary>
    public float Depth { get; internal set; }
    /// <summary>Points of the sample grid on it.</summary>
    public int Nodes { get; internal set; }
    /// <summary>Its plane also meets surface that this part of the picture does not belong to.</summary>
    public bool Leaks { get; internal set; }

    /// <param name="p">Metres from the picture's centre.</param>
    public Vector3 At(Vector2 p) => Origin + Direction(p);
    public Vector3 Direction(Vector2 d) => X * (d.X * Scale.X + d.Y * Shear.Y) + Y * (d.Y * Scale.Y + d.X * Shear.X);
    public Vector2 Flat(Vector3 position) => FlatDirection(position - Origin);
    public Vector2 FlatDirection(Vector3 v) => InPicture(new(Vector3.Dot(v, X), Vector3.Dot(v, Y)));
    /// <param name="d">Metres on the hull along X and Y.</param>
    public Vector2 InPicture(Vector2 d) => Askew ? new Vector2(d.X * Scale.Y - d.Y * Shear.Y, d.Y * Scale.X - d.X * Shear.X) / (Scale.X * Scale.Y - Shear.X * Shear.Y) : d / Scale;
    public float Height(Vector3 position) => Vector3.Dot(position - Origin, Normal);

    /// <summary>Width and height of the box along X and Y that a picture of this size needs here.</summary>
    public Vector2 Box(float width, float height) => new(width * Scale.X + height * MathF.Abs(Shear.Y), height * Scale.Y + width * MathF.Abs(Shear.X));

    /// <summary>How the picture lies in that box. Null: it fills it.</summary>
    public PictureSkew? Skew(float width, float height)
    {
        if (!Askew)
            return null;
        Vector2 box = Box(width, height), x = InPicture(new(box.X, 0f)), y = InPicture(new(0f, box.Y));
        return new(x.X / width, y.X / width, x.Y / height, y.Y / height);
    }
}

/// <summary>
/// Lays a flat picture over a hull like a sticker: from its centre outwards along the surface, folded wherever the surface
/// bends. Each plane it reaches becomes one <see cref="WrapFace"/>. A fold turns the picture about the line where two planes meet, so
/// both planes show the same point of the picture there and the scale is the same everywhere. Large pictures are laid in another way, see SurfaceDrape.cs.
///
/// The surface is only known through rays. The picture is covered by a grid of nodes, handled from the centre outwards, and
/// each node is reached by walking over the surface from a neighbour that was reached before. So a surface that is not
/// connected is never reached, every node lies on one face at most, and the same input always gives the same result.
///
/// Where three or more planes meet, a flat picture cannot cover everything. A plane is shown the way it was reached first; what
/// would come to it a second time in another direction is left out.
/// No game types, so it can be tested offline. One thread only.
/// </summary>
internal sealed partial class SurfaceWrap<TBlock> where TBlock : class
{
    public const int MaxFaces = 64;             // no more than WorldFile takes back
    private const int MaxNodes = 441, MinSteps = 3, MaxFolds = 14, MaxPasses = 10;
    private const int Glance = 7;               // points across the picture for a first look
    private const float Spacing = 0.125f;       // half of the smallest block
    private const float Inside = 0.49f;         // slightly inside the edge, like CoverageMap
    private const float Relief = 0.03f;         // grooves and trims up to this belong to the plane
    private const float SameTilt = 0.9976f;     // 4 degrees
    private const float FoldBack = -0.985f;     // 170 degrees: around the edge of a sheet
    private const float Touch = 0.004f, Near = 0.02f, Behind = 0.01f;
    private const float Reach = 0.1f;           // connected surface is looked for in steps of this

    // How far beside the surface the walls of a fold are looked for. Collision shapes have edges rounded by 1.5 cm; the second is for bevels.
    private static readonly float[] Depths = [0.025f, 0.08f];
    // Above it also right at the surface: in a sharp corner anything higher is inside the other wall already.
    private static readonly float[] Lifts = [0.004f, .. Depths];

    private readonly SurfaceRays<TBlock> _cast;
    private readonly float _width, _height;
    private readonly int _stepsX, _stepsY, _columns, _rows;
    private readonly int[] _owner;              // face of each node, or None
    private readonly TBlock?[] _blocks;
    private readonly Func<TBlock, TBlock?>? _blockOf;
    private readonly Dictionary<TBlock, (TBlock Block, bool Moves)> _homes = [];
    private TBlock? _only;                      // the block with moving parts that the picture does not fold away from
    private readonly byte[] _tried;             // neighbours it was tried from
    private readonly List<WrapFace> _faces = [], _refused = [];
    private readonly bool _coarse;              // nodes so far apart that surface between them can be missed
    private bool _frozen;                       // no new faces any more
    private bool _known;                        // the last step came to a real plane that this part of the picture is not shown on

    private const int None = -1;
    private IEnumerator<bool>? _work;           // until it is measured
    private int _leaksKnown;                    // faces that FindLeaks is done with

    public IReadOnlyList<WrapFace> Faces => _faces;
    public int Rays { get; private set; }
    public int NodeCount => _owner.Length;
    public int Covered { get; private set; }

    private SurfaceWrap(SurfaceRays<TBlock> cast, WrapFace aimed, float width, float height, Func<TBlock, TBlock?>? blockOf)
    {
        (_cast, _front, _width, _height, _blockOf) = (cast, aimed, width, height, blockOf);
        _faces.Add(aimed);
        float spacing = Spacing;
        while (true)
        {
            (_stepsX, _stepsY) = (Steps(width), Steps(height));
            (_columns, _rows) = (_stepsX * 2 + 1, _stepsY * 2 + 1);
            if (_columns * _rows <= MaxNodes)
                break;
            spacing *= 1.05f;
        }
        _coarse = spacing > Spacing * 1.2f;
        _owner = new int[_columns * _rows];
        Array.Fill(_owner, None);
        _blocks = new TBlock?[_owner.Length];
        _tried = new byte[_owner.Length];

        int Steps(float side) => Math.Max(MinSteps, (int)MathF.Ceiling(side * Inside / spacing));
    }

    /// <param name="origin">The point of the surface under the picture's centre.</param>
    /// <param name="normal">The surface's direction there.</param>
    /// <param name="x">The picture's right and top there.</param>
    /// <param name="blockOf">The block that a moving part belongs to; null for what is a block itself.</param>
    public static SurfaceWrap<TBlock> Measure(SurfaceRays<TBlock> cast, Vector3 origin, Vector3 normal, Vector3 x, Vector3 y, float width, float height, Func<TBlock, TBlock?>? blockOf = null)
    {
        SurfaceWrap<TBlock> wrap = Begin(cast, origin, normal, x, y, width, height, blockOf);
        wrap.Work(static () => false);
        return wrap;
    }

    /// <summary>One that is measured little by little, see <see cref="Work"/>. Until that is done it must not be used.</summary>
    public static SurfaceWrap<TBlock> Begin(SurfaceRays<TBlock> cast, Vector3 origin, Vector3 normal, Vector3 x, Vector3 y, float width, float height, Func<TBlock, TBlock?>? blockOf = null)
    {
        var wrap = new SurfaceWrap<TBlock>(cast, new WrapFace { Index = 0, Origin = origin, X = x, Y = y, Normal = normal, Straight = true }, width, height, blockOf);
        wrap._work = wrap.Spread().GetEnumerator();
        return wrap;
    }

    /// <summary>Goes on measuring until all is done, then true, or until it is told to pause. The result does not depend on the pauses.</summary>
    public bool Work(Func<bool> pause)
    {
        while (_work?.MoveNext() == true)
            if (pause())
                return false;
        _work = null;
        return true;
    }

    // ---- The grid of nodes

    private Vector2 Point(int node) => new(
        (node % _columns - _stepsX) * Inside * _width / _stepsX,
        (node / _columns - _stepsY) * Inside * _height / _stepsY);

    private int NodeAt(Vector2 p)
    {
        int column = (int)MathF.Round(p.X / _width / Inside * _stepsX) + _stepsX, row = (int)MathF.Round(p.Y / _height / Inside * _stepsY) + _stepsY;
        return column < 0 || row < 0 || column >= _columns || row >= _rows ? None : row * _columns + column;
    }

    private int Neighbour(int node, int direction)
    {
        int d = direction < 4 ? direction : direction + 1;          // 0..8 without the node itself
        int column = node % _columns + d % 3 - 1, row = node / _columns + d / 3 - 1;
        return column < 0 || row < 0 || column >= _columns || row >= _rows ? None : row * _columns + column;
    }

    /// <summary>In steps, so that it can pause between them.</summary>
    private IEnumerable<bool> Spread()
    {
        int centre = _stepsY * _columns + _stepsX;
        var order = new int[_owner.Length];
        var distance = new float[_owner.Length];
        for (int i = 0; i < order.Length; i++)
            (order[i], distance[i]) = (i, Point(i).LengthSquared());
        Array.Sort(order, (a, b) => distance[a] != distance[b] ? distance[a].CompareTo(distance[b]) : a.CompareTo(b));

        // Panels, frames, handles: details of a block are not folded over.
        WrapFace first = _faces[0], large = _coarse ? MainPlane(first) : first;
        // The centre can also be over a groove or a bolt.
        SurfaceHit<TBlock>? under = SurfaceAt(first, Vector2.Zero);
        bool details = false;
        foreach (bool found in FindDetails(large))
        {
            details = found;
            yield return true;
        }
        details |= under == null;
        if (!details && !_coarse)
        {
            Take(centre, first, under!.Value);
            foreach (bool step in Pass(order, distance, node => _owner[node] == None, (from, node) => Walk(_faces[_owner[from]], Point(from), Point(node))))
                yield return step;
            DropDoubles();
            // It was folded over something so narrow that the next move of the aim could miss it.
            details = !_torn && _faces.Any(f => f.Index > 0 && f.Nodes <= _owner.Length / 25);
        }
        if (details)
        {
            large.Depth = DetailDepth;
            foreach (bool step in Drape(large, first, under, order, distance))
                yield return step;
            if (OnlyFromAfar(large, first))
            {
                first.Depth = DetailDepth;
                foreach (bool step in Drape(first, first, under, order, distance))
                    yield return step;
            }
            DropDoubles();
        }
        else if (_coarse || _torn)
        {
            WrapFace aimed = first, main = _coarse ? large : MainPlane(aimed);
            foreach (bool step in Drape(main, aimed, under, order, distance))
                yield return step;
            if (OnlyFromAfar(main, aimed))
                foreach (bool step in Drape(aimed, aimed, under, order, distance))
                    yield return step;
            DropDoubles();
        }
        if (!_draped)
        {
            FindMoving();
            for (int node = 0; node < _owner.Length && _only != null; node++)
                if (_owner[node] != None && !Stays(_faces[_owner[node]], _blocks[node]))
                {
                    _faces[_owner[node]].Nodes--;
                    (_owner[node], _blocks[node]) = (None, null);
                    Covered--;
                }
        }
        _frozen = true;

        // If it is not connected, it does not count.
        bool OnlyFromAfar(WrapFace main, WrapFace aimed) =>
            !ReferenceEquals(main, aimed) && _faces.Where(f => Vector3.Dot(f.Normal, main.Normal) > SameTilt).Sum(f => f.Nodes) < Covered / 3;
    }

    /// <summary>
    /// Whether the picture is one on a door or something else that moves: then it is not folded over onto the floor or another block, which would stay behind.
    /// The frame belongs to the door. Not a large picture on a wall with a door in it, nor one on a machine with a fan.
    /// </summary>
    private void FindMoving()
    {
        _only = null;
        if (_blockOf == null)
            return;
        var on = new Dictionary<TBlock, (int All, int Moving)>();
        int straight = 0;
        for (int node = 0; node < _owner.Length; node++)
        {
            if (_owner[node] == None || !_faces[_owner[node]].Straight)
                continue;
            straight++;
            if (_blocks[node] is not { } surface)
                continue;
            var (block, moves) = HomeOf(surface);
            var (all, moving) = on.GetValueOrDefault(block);
            on[block] = (all + 1, moving + (moves ? 1 : 0));
        }
        foreach (var (block, (all, moving)) in on)
            if (all * 2 >= straight && moving * 4 >= straight)
                _only = block;
    }

    private (TBlock Block, bool Moves) HomeOf(TBlock surface)
    {
        if (!_homes.TryGetValue(surface, out var home))
            _homes.Add(surface, home = _blockOf!(surface) is { } block ? (block, true) : (surface, false));
        return home;
    }

    /// <summary>Whether the picture may be on a surface, see <see cref="FindMoving"/>.</summary>
    private bool Stays(WrapFace face, TBlock? surface) =>
        _only == null || face.Straight || TurnedToFront(face.Normal) || (surface != null && ReferenceEquals(HomeOf(surface).Block, _only));

    /// <summary>First straight from the centre outwards. Then around holes, from whatever side they can be reached.</summary>
    private IEnumerable<bool> Pass(int[] order, float[] distance, Func<int, bool> wanted, Func<int, int, (WrapFace, SurfaceHit<TBlock>)?> reach)
    {
        for (int pass = 0; pass < MaxPasses && (_draped || !_torn); pass++)
        {
            bool changed = false;
            foreach (int node in order)
            {
                if (!wanted(node))
                    continue;
                for (int attempt = 0; attempt < 2 && _owner[node] == None; attempt++)
                {
                    int from = Closest(node, distance, pass > 0);
                    if (from < 0)
                        break;
                    _tried[node] |= (byte)(1 << from);
                    int neighbour = Neighbour(node, from);
                    if (reach(neighbour, node) is not var (face, hit))
                        continue;
                    Take(node, face, hit);
                    changed = true;
                }
                yield return true;
            }
            if (!changed)
                break;
        }
    }

    /// <summary>The neighbour that is reached already and lies best on the way from the centre to this node.</summary>
    private int Closest(int node, float[] distance, bool anySide)
    {
        Vector2 p = Point(node), way = Vector2.Normalize(p);
        (int best, float bestOff) = (-1, float.PositiveInfinity);
        for (int d = 0; d < 8; d++)
        {
            int neighbour = Neighbour(node, d);
            if (neighbour < 0 || _owner[neighbour] == None || (_tried[node] & 1 << d) != 0 || (!anySide && distance[neighbour] >= distance[node]))
                continue;
            Vector2 q = Point(neighbour);
            float off = MathF.Abs(way.X * q.Y - way.Y * q.X);
            if (off < bestOff - 1e-5f)
                (best, bestOff) = (d, off);
        }
        return best;
    }

    private void Take(int node, WrapFace face, SurfaceHit<TBlock> hit)
    {
        (_owner[node], _blocks[node]) = (face.Index, hit.Block);
        float height = Math.Clamp(face.Height(hit.Position), -MathF.Max(Relief, face.Depth), MathF.Max(Relief, face.Depth));
        (face.Low, face.High) = (MathF.Min(face.Low, height), MathF.Max(face.High, height));
        face.Nodes++;
        Covered++;
        if (_draped)
            _points[node] = hit.Position;
    }

    /// <summary>
    /// One plane reached in two directions, around the ends of something on it: where both meet, the first one stays.
    /// </summary>
    private void DropDoubles()
    {
        foreach (WrapFace later in _faces)
            foreach (WrapFace first in _faces)
            {
                if (first.Index >= later.Index || !SamePlane(first, later))
                    continue;
                for (int node = 0; node < _owner.Length; node++)
                {
                    if (_owner[node] != later.Index)
                        continue;
                    int there = NodeAt(first.Flat(later.At(Point(node))));
                    if (there == None || _owner[there] != first.Index)
                        continue;
                    _torn |= TurnedToFront(later.Normal);
                    (_owner[node], _blocks[node]) = (None, null);
                    later.Nodes--;
                    Covered--;
                }
            }
    }

    // ---- Walking over the surface

    /// <summary>Goes from one point of the picture to another, over every edge between. Null if there is no surface.</summary>
    private (WrapFace Face, SurfaceHit<TBlock> Hit)? Walk(WrapFace face, Vector2 from, Vector2 to)
    {
        SurfaceHit<TBlock>? last = null;        // where it came onto this face
        Vector3 open = face.At(from) + face.Normal * 0.003f;        // beside where it is, in the open
        for (int fold = 0; fold <= MaxFolds; fold++)
        {
            Vector2 way = to - from;
            float length = face.Direction(way).Length();        // on the hull; the same as in the picture unless that is stretched here
            SurfaceHit<TBlock>? same = SurfaceAt(face, to, out bool under);
            if (length < Touch)
                return same is { } here ? (face, here) : AtEdge();
            way /= length;
            Vector3 position = face.At(from), direction = face.Direction(way), target = face.At(to);
            (WrapFace Face, float Along, SurfaceHit<TBlock> Hit)? next = null;

            // Something stands on this plane in between. Whatever is below its top is inside of it.
            bool blocked = false, clear = true;
            _known = false;
            foreach (float lift in Lifts)
            {
                SurfaceHit<TBlock>? wall = null;
                // From a little behind: a point exactly in a corner must still see the other wall.
                IReadOnlyList<SurfaceHit<TBlock>> hits = Cast(position + face.Normal * lift - direction * Behind, direction, length + lift + Behind);
                clear &= lift != Lifts[0] || hits.Count == 0;
                foreach (SurfaceHit<TBlock> hit in hits)
                    if (wall == null || hit.Distance < wall.Value.Distance)
                        wall = hit;
                blocked = wall is { } w && Crosses(w) && InOpen(w);
                if (!blocked || wall is not { } found)
                    break;
                next = Onto(found);
                if (next != null)
                    break;
            }
            if (!clear && next == null && same is { } hidden && Buried(open, hidden.Position + face.Normal * 0.003f))
                same = null;
            if (next == null && blocked)
                return AtEdge();
            if (next == null && !under && same is { } reached)
                return (face, reached);
            // The plane ends in between: back from the far side, just below it, to where it goes down.
            if (next == null)
                foreach (float depth in Depths)
                {
                    Vector3 start = target - face.Normal * depth;
                    if (Buried(target + face.Normal * depth, start))
                        break;
                    SurfaceHit<TBlock>? wall = null;
                    foreach (SurfaceHit<TBlock> hit in Cast(start, -direction, length + depth * 4f))
                        if (wall == null || hit.Distance < wall.Value.Distance)
                            wall = hit;
                    if (wall is not { } found || !Crosses(found) || !InOpen(found))
                        break;
                    next = Onto(found);
                    if (next != null)
                        break;
                }
            // It bends too little for that, or goes up gently.
            if (next == null)
            {
                float high = MathF.Max(0.05f, length * 1.2f);
                SurfaceHit<TBlock>? slope = null;
                foreach (SurfaceHit<TBlock> hit in Cast(target + face.Normal * high, -face.Normal, high * 2f))
                    if (slope == null || hit.Distance < slope.Value.Distance)
                        slope = hit;
                if (slope is { } found && Crosses(found) && InOpen(found))
                    next = Onto(found);
            }
            if (next is not var (other, along, edge))
                return same is { } trim && !_known ? (face, trim) : AtEdge();
            from += way * MathF.Max(along, 0f);
            (last, open) = (edge, other.At(from) + (face.Normal + other.Normal) * 0.02f);
            face = other;

            float Along(SurfaceHit<TBlock> hit) => Vector3.Dot(hit.Position - position, hit.Normal) / Vector3.Dot(direction, hit.Normal);
            // In a sharp corner a ray can start inside a block, and then it finds the sides that are hidden between blocks.
            bool InOpen(SurfaceHit<TBlock> hit) => !Buried(open, hit.Position + hit.Normal * 0.003f);
            bool Crosses(SurfaceHit<TBlock> hit) =>
                Vector3.Dot(hit.Normal, face.Normal) is < SameTilt and > FoldBack && MathF.Abs(Vector3.Dot(direction, hit.Normal)) > 1e-3f
                && Along(hit) is var a && a > -Behind && a < (same == null ? length + Touch : length);
            (WrapFace, float, SurfaceHit<TBlock>)? Onto(SurfaceHit<TBlock> hit)
            {
                float a = Along(hit);
                Vector2 at = from + way * a;
                return Fold(face, at, way, hit, to) is { } onto ? (onto, a, hit) : null;
            }
        }
        return null;

        // So close behind an edge that a ray only meets its rounding. Not if something else stands there.
        (WrapFace, SurfaceHit<TBlock>)? AtEdge() =>
            last is { } hit && (to - from).Length() < Near && !Buried(open, face.At(to) + face.Normal * 0.01f) ? (face, hit) : null;
    }

    /// <summary>The face behind an edge: a known one if it fits, otherwise a new one.</summary>
    private WrapFace? Fold(WrapFace face, Vector2 edge, Vector2 way, SurfaceHit<TBlock> hit, Vector2 to)
    {
        Vector3 axis = Vector3.Normalize(Vector3.Cross(face.Normal, hit.Normal)), at = face.At(edge);
        float cos = Math.Clamp(Vector3.Dot(face.Normal, hit.Normal), -1f, 1f), sin = MathF.Sqrt(1f - cos * cos);
        Vector3 x = Turn(face.X), y = Turn(face.Y);
        (Vector2 scale, Vector2 shear) = (face.Scale, face.Shear);
        // Beside a stretched slope the picture stays stretched if it is so along the edge, otherwise both would only meet in one point.
        if ((face.Askew || scale != Vector2.One) && face.FlatDirection(axis) is var along && MathF.Abs(along.Length() - 1f) < 0.002f)
        {
            along = Vector2.Normalize(along);
            Vector3 beside = Vector3.Cross(hit.Normal, axis);
            (x, y, scale, shear) = (axis * along.X - beside * along.Y, axis * along.Y + beside * along.X, Vector2.One, Vector2.Zero);
        }
        var folded = new WrapFace { Index = _faces.Count, Origin = at, X = x, Y = y, Normal = hit.Normal, Scale = scale, Shear = shear };
        folded.Origin -= folded.Direction(edge);
        if (_draped && TurnedToFront(hit.Normal) && MathF.Abs(HeightOf(hit.Position)) < Tallest)
        {
            _known = true;      // what can be seen from the front is shown straight or not at all
            return null;
        }
        foreach (WrapFace known in _faces)
            if (SamePlane(known, folded) && (SameLie(known, folded, edge) || Beside(known)))
                return known;
        foreach (WrapFace refused in _refused)
            if (SamePlane(refused, folded) && SameLie(refused, folded, edge))
            {
                _known = true;
                return null;
            }
        if (_frozen || _faces.Count >= MaxFaces)
            return null;
        // Not a bolt or the rounding of an edge: a little further on there must be the same plane.
        Vector3 further = hit.Position + folded.Direction(way) * 0.03f;
        bool confirmed = false;
        foreach (SurfaceHit<TBlock> again in Cast(further + hit.Normal * 0.04f, -hit.Normal, 0.08f))
            confirmed |= MathF.Abs(folded.Height(again.Position)) < 0.006f && Vector3.Dot(again.Normal, hit.Normal) > 0.9995f;
        if (!confirmed)
            return null;
        foreach (WrapFace known in _faces)
            if (SamePlane(known, folded) && Connected(known, folded, (to - edge).Length() > Near ? to : edge + way * Near))
            {
                _refused.Add(folded);
                _torn |= TurnedToFront(folded.Normal);
                _known = true;
                return null;
            }
        _faces.Add(folded);
        return folded;

        // Where a plane with details ends, one panel reaches a little further than the next: what goes on behind that end is one picture all the same.
        bool Beside(WrapFace known) => _draped && _faces[0].Depth > 0f && !known.Straight && known.Scale == folded.Scale && known.Shear == folded.Shear
            && Vector3.Dot(known.X, folded.X) > 0.999f && Vector3.Dot(known.Y, folded.Y) > 0.999f && Vector3.Distance(known.At(edge), folded.At(edge)) < _faces[0].Depth * 2f;
        Vector3 Turn(Vector3 v) => v * cos + Vector3.Cross(axis, v) * sin + axis * (Vector3.Dot(axis, v) * (1f - cos));
    }

    private static bool SamePlane(WrapFace a, WrapFace b) =>
        Vector3.Dot(a.Normal, b.Normal) > 0.9995f && MathF.Abs(a.Height(b.At(b.Flat(a.Origin)))) < 0.015f;

    /// <summary>Both show the picture in the same place and direction.</summary>
    private static bool SameLie(WrapFace a, WrapFace b, Vector2 at) =>
        a.Scale == b.Scale && a.Shear == b.Shear && Vector3.Dot(a.X, b.X) > 0.999f && Vector3.Dot(a.Y, b.Y) > 0.999f && Vector3.Distance(a.At(at), b.At(at)) < 0.03f;

    /// <summary>Whether the plane goes on in the open from this point to what is known of the other face.</summary>
    private bool Connected(WrapFace known, WrapFace other, Vector2 at)
    {
        Vector3 from = other.At(at), to = default;
        float nearest = float.PositiveInfinity;
        for (int node = 0; node < _owner.Length; node++)
        {
            if (_owner[node] != known.Index)
                continue;
            Vector3 there = known.At(Point(node));
            float distance = Vector3.Distance(from, there);
            if (distance < nearest)
                (nearest, to) = (distance, there);
        }
        if (float.IsPositiveInfinity(nearest))
            return false;
        int steps = Math.Clamp((int)MathF.Ceiling(nearest / Reach), 1, 100);
        for (int i = 0; i < steps; i++)
            if (!Open(known, to, Vector3.Lerp(from, to, (float)i / steps)))
                return false;
        return true;
    }

    /// <summary>Whether this plane has surface here that can be seen: nothing stands on it. The other point is one where that is known.</summary>
    private bool Open(WrapFace face, Vector3 known, Vector3 position) =>
        SurfaceAt(face, face.Flat(position)) != null && !Buried(known + face.Normal * 0.05f, position + face.Normal * 0.05f);

    /// <summary>
    /// Whether the second point is inside something, seen from the first, which is not. Where blocks touch, their sides inside the hull answer
    /// rays as well. Only what faces a ray is hit, so one ray counts what is entered on the way and the same ray back what is left.
    /// </summary>
    private bool Buried(Vector3 open, Vector3 position)
    {
        Vector3 way = position - open;
        float length = way.Length();
        if (length < 1e-5f)
            return false;
        way /= length;
        int entered = Cast(open, way, length).Count;
        return entered > 0 && entered > Cast(position, -way, length).Count;
    }

    /// <summary>The surface of this plane at a point of the picture. Null under anything that rises above it.</summary>
    private SurfaceHit<TBlock>? SurfaceAt(WrapFace face, Vector2 at) => SurfaceAt(face, at, out _);

    /// <param name="under">Something slanted lies on it: a trim, or the foot of a slope.</param>
    private SurfaceHit<TBlock>? SurfaceAt(WrapFace face, Vector2 at, out bool under)
    {
        bool slanted = false;
        try
        {
            // A second time a little beside it: a ray can slip through the seam between two blocks.
            return Look(face.At(at)) ?? Look(face.At(at + new Vector2(0.007f, 0.011f)));
        }
        finally { under = slanted; }

        SurfaceHit<TBlock>? Look(Vector3 position)
        {
            SurfaceHit<TBlock>? best = null;
            float top = -Relief;        // the outermost: below a trim the plane itself is hidden
            slanted = false;
            foreach (SurfaceHit<TBlock> hit in Cast(position + face.Normal * Depths[^1], -face.Normal, Depths[^1] + 0.05f))
            {
                float height = face.Height(hit.Position);
                if (height > Relief)
                    return null;
                bool tilted = Vector3.Dot(hit.Normal, face.Normal) < SameTilt;
                slanted |= tilted && height > Touch;
                if (height < top || tilted)
                    continue;
                (best, top) = (hit, height);
            }
            return best;
        }
    }

    private IReadOnlyList<SurfaceHit<TBlock>> Cast(Vector3 from, Vector3 direction, float length)
    {
        Rays++;
        return _cast(from, direction, length);
    }

    // ---- For whoever shows it

    /// <summary>Which face shows this point of the picture, and the block it lies on.</summary>
    /// <param name="p">Metres from the picture's centre.</param>
    public (TBlock? Block, int Face) At(Vector2 p)
    {
        var found = Reached(p);
        if (found.Face == None)
            return found;
        // One plane reached in two directions: up to where the first one shows.
        WrapFace later = _faces[found.Face];
        if (_draped && later.Straight)
            return found;
        foreach (WrapFace first in _faces)
        {
            if (first.Index >= later.Index)
                break;
            if (first.Nodes > 0 && SamePlane(first, later) && Reached(first.Flat(later.At(p))).Face == first.Index)
                return (null, None);
        }
        return found;
    }

    private (TBlock? Block, int Face) Reached(Vector2 p)
    {
        int nearest = NodeAt(p);
        if (nearest == None)
            return (null, None);
        if (_draped)
            return Seen(p, nearest);
        // Between nodes of one face there is nothing to walk over: one ray tells the block.
        if (_owner[nearest] != None && Enclosed(nearest, p) && SurfaceAt(_faces[_owner[nearest]], p, out bool under) is { } here && !under)
            return (here.Block, _owner[nearest]);
        if (From(nearest) is { } direct)
            return direct;
        // Around the node only where the point is: at most three others.
        Vector2 off = p - Point(nearest);
        for (int d = 0; d < 8; d++)
        {
            int neighbour = Neighbour(nearest, d);
            if (neighbour == None)
                continue;
            Vector2 side = Point(neighbour) - Point(nearest);
            if (side.X * off.X < 0f || side.Y * off.Y < 0f || (_owner[neighbour] != None && _owner[neighbour] == _owner[nearest]))
                continue;
            if (From(neighbour) is { } other)
                return other;
        }
        return (null, None);

        (TBlock?, int)? From(int node) =>
            _owner[node] != None && Walk(_faces[_owner[node]], Point(node), p) is var (face, hit) && Stays(face, hit.Block) ? (hit.Block, face.Index) : null;
    }

    /// <summary>Whether the other three nodes around this point are on the same face as the nearest one.</summary>
    private bool Enclosed(int nearest, Vector2 p)
    {
        Vector2 off = p - Point(nearest);
        int column = nearest % _columns + (off.X < 0f ? -1 : 1), row = nearest / _columns + (off.Y < 0f ? -1 : 1);
        if (column < 0 || column >= _columns)
            column = nearest % _columns;
        if (row < 0 || row >= _rows)
            row = nearest / _columns;
        int face = _owner[nearest];
        return _owner[nearest / _columns * _columns + column] == face && _owner[row * _columns + nearest % _columns] == face && _owner[row * _columns + column] == face;
    }

    /// <summary>Every node that is on the surface, in metres from the picture's centre.</summary>
    public IEnumerable<(Vector2 At, TBlock? Block, int Face)> Nodes()
    {
        for (int i = 0; i < _owner.Length; i++)
            if (_owner[i] != None)
                yield return (Point(i), _blocks[i], _owner[i]);
    }

    /// <summary>
    /// Finds the faces whose plane also meets surface further away that another face shows, or none. Their projection would
    /// paint there too, so that part of their picture has to be masked. In a large picture that is every face that does not show all of
    /// it: what it would meet between the nodes is not known. One on which the picture lies askew needs a picture of its own as well.
    /// </summary>
    public bool FindLeaks()
    {
        FindLeaks(static () => false);
        return _faces.Any(f => f.Leaks);
    }

    /// <summary>The same little by little: true when all is done, then <see cref="WrapFace.Leaks"/> tells.</summary>
    public bool FindLeaks(Func<bool> pause)
    {
        while (_leaksKnown < _faces.Count)
        {
            WrapFace face = _faces[_leaksKnown++];
            face.Leaks = _coarse || face.Askew || face.Depth > 0f ? face.Nodes > 0 && (face.Askew || face.Nodes < _owner.Length) : Leaks(face, _owner.Length > 200 ? 2 : 1);
            if (_leaksKnown < _faces.Count && pause())      // after some work, so that it always gets on
                return false;
        }
        return true;
    }

    /// <summary>
    /// A quick look for the same, for each face, while the picture still moves. Can miss small ones. Of straight ones only slivers, such as the rounding
    /// of an edge: their planes cut through everything beside them as thin lines. What the others show too much is where it should be, seen from the front.
    /// </summary>
    public bool[] LeaksAtAGlance() => LeaksAtAGlance(static () => false)!;

    /// <summary>The same little by little; null until all is done.</summary>
    public bool[]? LeaksAtAGlance(Func<bool> pause)
    {
        int stride = Math.Max(1, Math.Max(_columns, _rows) / Glance);
        while (_glance.Count < _faces.Count)
        {
            WrapFace f = _faces[_glance.Count];
            _glance.Add(f.Straight ? f.Index > 0 && f.Nodes * 25 < Covered && Vector3.Dot(f.Normal, Front) < SameTilt : Leaks(f, stride));
            if (_glance.Count < _faces.Count && pause())
                return null;
        }
        return [.. _glance];
    }
    private readonly List<bool> _glance = [];

    private bool Leaks(WrapFace face, int stride)
    {
        if (face.Nodes == 0)
            return false;
        Vector3 known = face.At(Point(Array.IndexOf(_owner, face.Index)));
        for (int row = 0; row < _rows; row += stride)
            for (int column = 0; column < _columns; column += stride)
            {
                int node = row * _columns + column;
                if (_owner[node] != face.Index && !BesideIt(node) && Open(face, known, face.At(Point(node))))
                    return true;
            }
        return false;

        bool BesideIt(int node)
        {
            for (int d = 0; d < 8; d++)
                if (Neighbour(node, d) is >= 0 and var n && _owner[n] == face.Index)
                    return true;
            return false;
        }
    }

    /// <summary>Where the picture's centre goes when it is pushed along the surface: the point, and the face it is on then.</summary>
    /// <param name="offset">In metres on the hull.</param>
    public (Vector3 Position, WrapFace Face)? Push(Vector2 offset)
    {
        int centre = _stepsY * _columns + _stepsX;
        WrapFace start = _owner[centre] == None ? _faces[0] : LevelAt(centre);
        offset = start.InPicture(offset);
        (int faces, int refused) = (_faces.Count, _refused.Count);
        _frozen = false;
        try
        {
            if (_draped && March(centre, offset, out _) is { } hit && FaceUnder(hit, offset) is { } level)
                return (level.Depth > 0f ? level.At(offset) + level.Normal * level.Height(hit.Position) : hit.Position, level);
            return Walk(start, Vector2.Zero, offset) is var (face, _) ? (face.At(offset), face) : null;
        }
        finally
        {
            _frozen = true;
            _faces.RemoveRange(faces, _faces.Count - faces);        // only looked at for this
            _refused.RemoveRange(refused, _refused.Count - refused);
        }
    }

    /// <summary>The picture's border along the surface, clockwise; null where there is none.</summary>
    public IEnumerable<Vector3?> Border()
    {
        for (int c = 0; c < _columns; c++) yield return On((_rows - 1) * _columns + c);
        for (int r = _rows - 2; r >= 0; r--) yield return On(r * _columns + _columns - 1);
        for (int c = _columns - 2; c >= 0; c--) yield return On(c);
        for (int r = 1; r < _rows; r++) yield return On(r * _columns);

        Vector3? On(int node) => _owner[node] == None ? null : _faces[_owner[node]] is var face ? face.At(Point(node)) + face.Normal * ((face.Depth > 0f ? face.Height(_points[node]) : face.High) + 0.01f) : null;
    }

    /// <summary>The same faces on the same blocks, to the eye.</summary>
    public bool SameAs(SurfaceWrap<TBlock> other)
    {
        if (_width != other._width || _height != other._height || _faces.Count != other._faces.Count)
            return false;
        // A node exactly on the edge of a block can go either way on a ship that moves.
        int different = 0;
        for (int i = 0; i < _blocks.Length; i++)
            if (_owner[i] != other._owner[i] || !ReferenceEquals(_blocks[i], other._blocks[i]))
                different++;
        if (different > _blocks.Length / 100)
            return false;
        for (int i = 0; i < _faces.Count; i++)
            if (Vector3.Distance(_faces[i].Origin, other._faces[i].Origin) > 0.0005f || Vector3.Dot(_faces[i].X, other._faces[i].X) < 0.99999f
                || Vector3.Dot(_faces[i].Normal, other._faces[i].Normal) < 0.99999f
                || MathF.Abs(_faces[i].Low - other._faces[i].Low) + MathF.Abs(_faces[i].High - other._faces[i].High) > 0.001f)
                return false;
        return true;
    }
}
