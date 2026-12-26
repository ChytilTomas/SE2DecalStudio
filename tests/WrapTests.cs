using System.Numerics;
using SE2DecalStudio;

/// <summary>Hulls made of convex solids, like the game's collision shapes: a ray meets each solid once, where it enters.</summary>
internal sealed class Hull
{
    private sealed record Solid((Vector3 Normal, float Offset)[] Sides, string Name);

    private readonly List<Solid> _solids = [];
    private readonly List<SurfaceHit<string>> _hits = [];

    public Hull Add(string name, params (Vector3 Normal, float Offset)[] sides)
    {
        _solids.Add(new(sides.Select(s => (s.Normal / s.Normal.Length(), s.Offset / s.Normal.Length())).ToArray(), name));
        return this;
    }

    public Hull Box(string name, Vector3 min, Vector3 max) => Add(name,
        (Vector3.UnitX, max.X), (-Vector3.UnitX, -min.X), (Vector3.UnitY, max.Y), (-Vector3.UnitY, -min.Y), (Vector3.UnitZ, max.Z), (-Vector3.UnitZ, -min.Z));

    /// <summary>Points on everything that can be seen, about this far apart.</summary>
    public IEnumerable<(Vector3 At, Vector3 Normal)> Surface(float step)
    {
        foreach (Solid solid in _solids)
            foreach (var (normal, offset) in solid.Sides)
            {
                Vector3 x = Vector3.Normalize(Vector3.Cross(normal, MathF.Abs(normal.Y) > .9f ? Vector3.UnitX : Vector3.UnitY)), y = Vector3.Cross(normal, x);
                // Round the middle of the solid.
                Vector3 centre = default;
                foreach (var s in solid.Sides)
                    centre += s.Normal * MathF.Max(-20f, s.Offset) / 2f;
                centre += normal * (offset - Vector3.Dot(centre, normal));
                for (float u = -3f; u <= 3f; u += step)
                    for (float v = -3f; v <= 3f; v += step)
                    {
                        Vector3 at = centre + x * (u + .013f) + y * (v + .017f);
                        if (solid.Sides.All(s => Vector3.Dot(s.Normal, at) <= s.Offset + 1e-4f) && Seen(at, normal, 1e-4f))
                            yield return (at, normal);
                    }
            }
    }

    public bool Remove(string name) => _solids.RemoveAll(s => s.Name == name) > 0;

    public IReadOnlyList<SurfaceHit<string>> Cast(Vector3 from, Vector3 direction, float length)
    {
        if (!float.IsFinite(from.LengthSquared()) || !(MathF.Abs(direction.LengthSquared() - 1f) < 0.01f) || !(length >= 0f) || !float.IsFinite(length))
            throw new ArgumentException($"no ray for the game's physics: {from} {direction} {length}");
        _hits.Clear();
        foreach (Solid solid in _solids)
        {
            float enter = float.NegativeInfinity, leave = float.PositiveInfinity;
            Vector3 normal = default;
            foreach (var (n, offset) in solid.Sides)
            {
                float speed = Vector3.Dot(n, direction), gap = offset - Vector3.Dot(n, from);
                if (MathF.Abs(speed) < 1e-7f)
                {
                    if (gap < 0f) leave = float.NegativeInfinity;
                }
                else if (speed < 0f)
                {
                    if (gap / speed > enter) (enter, normal) = (gap / speed, n);
                }
                else leave = MathF.Min(leave, gap / speed);
            }
            if (enter >= 0f && enter <= leave && enter <= length)
                _hits.Add(new(from + direction * enter, normal, enter, solid.Name));
        }
        return _hits;
    }

    /// <summary>Nothing of the hull in front of this point of a surface. Up to 5 mm past a corner count as at the corner.</summary>
    public bool Seen(Vector3 position, Vector3 normal, float slack = 0.005f) => !_solids.Any(s => s.Sides.All(p => Vector3.Dot(p.Normal, position + normal * 0.002f) < p.Offset - slack));
}

internal static class WrapTests
{
    private const float Root = 0.70710678f;

    public static void Run(Action<string, bool> report)
    {
        Vector3 up = Vector3.UnitY, side = Vector3.UnitX, forward = Vector3.UnitZ;

        // ---- Flat
        {
            var hull = new Hull();
            for (int x = -4; x < 4; x++)
                for (int z = -4; z < 4; z++)
                    hull.Box($"{x},{z}", new(x * .5f, -.5f, z * .5f), new(x * .5f + .5f, 0, z * .5f + .5f));
            var wrap = Lay(hull, new(.1f, 0, .1f), up, 2f, 1f, 20);
            report($"flat armor of 64 blocks: one face, everything shown, {wrap.Rays} rays", wrap.Faces.Count == 1 && wrap.Covered == wrap.NodeCount && !wrap.FindLeaks());
            report("... and points know their block", wrap.At(Vector2.Zero) is ("0,0", 0));
        }

        // ---- One edge, from every direction
        var edges = new (string Name, Hull Hull, Vector3 Aim, Vector3 Normal, Vector3 Other)[]
        {
            ("down a 45 degree slope", new Hull().Box("cube", new(-3, -3, -3), new(0, 0, 3)).Add("slope", (new(1, 1, 0), 0), (-side, 0), (up, 0), (-up, 3), (forward, 3), (-forward, 3)), new(-.2f, 0, .1f), up, new(Root, Root, 0)),
            ("up a 45 degree slope", new Hull().Box("floor", new(-3, -1, -3), new(3, 0, 3)).Add("slope", (new(-1, 1, 0), 0), (-up, 0), (side, 3), (forward, 3), (-forward, 3)), new(-.2f, 0, .1f), up, new(-Root, Root, 0)),
            ("round a 90 degree edge", new Hull().Box("cube", new(-3, -3, -3), new(0, 0, 3)), new(-.2f, 0, .1f), up, side),
            ("into a 90 degree corner", new Hull().Box("floor", new(-3, -1, -3), new(0, 0, 3)).Box("wall", new(0, -1, -3), new(1, 3, 3)), new(-.2f, 0, .1f), up, -side),
            ("over a sharp 45 degree edge", new Hull().Add("wedge", (up, 0), (new(1, -1, 0), 0), (-side, 3), (forward, 3), (-forward, 3)), new(-.2f, 0, .1f), up, new(Root, -Root, 0)),
        };
        foreach (var e in edges)
        {
            bool two = true, all = true, fine = true;
            int rays = 0;
            for (int degrees = 0; degrees < 360; degrees += 15)
            {
                var wrap = Lay(e.Hull, e.Aim, e.Normal, 1.2f, .8f, degrees);
                two &= wrap.Faces.Count(f => f.Nodes > 0) == 2 && Vector3.Dot(wrap.Faces[1].Normal, e.Other) > .9999f;
                all &= wrap.Covered == wrap.NodeCount;
                fine &= Sound(e.Hull, wrap, 1.2f, .8f) && !wrap.FindLeaks();
                rays = Math.Max(rays, wrap.Rays);
            }
            if (!two || !all)
            {
                var w = Lay(e.Hull, e.Aim, e.Normal, 1.2f, .8f, 15);
                Console.WriteLine($"       {w.Covered}/{w.NodeCount} " + string.Join("  ", w.Faces.Select(f => $"{f.Normal} n={f.Nodes} at {f.Origin}")));
            }
            report($"{e.Name}, at 24 rotations: two faces", two);
            report($"{e.Name}: the whole picture shows", all);
            report($"{e.Name}: same scale, not mirrored, no gap and no overlap, no mask needed; at most {rays} rays", fine);
        }
        {
            // The position across the edge is that of a strip of paper.
            var wrap = Lay(edges[2].Hull, new(-.2f, 0, 0), up, 1f, 1f, 0, side);
            WrapFace wall = wrap.Faces[1];
            report("0.3 m past an edge 0.2 m away is 0.1 m down the wall", Vector3.Distance(wall.At(new(.3f, .25f)), new Vector3(0, -.1f, 0) + wrap.Faces[0].Y * .25f) < 1e-4f);
            report("the picture meets itself at the edge", Vector3.Distance(wall.At(new(.2f, -.3f)), wrap.Faces[0].At(new(.2f, -.3f))) < 1e-4f);
        }

        // ---- Several edges
        {
            // Flat, 45 degrees down, flat again, then a wall.
            var hull = new Hull().Box("top", new(-3, -3, -3), new(0, 0, 3)).Add("slope", (new(1, 1, 0), 0), (-side, 0), (up, 0), (-up, 3), (forward, 3), (-forward, 3))
                .Box("low", new(.5f, -3, -3), new(1.5f, -.5f, 3)).Box("wall", new(1.5f, -3, -3), new(2, 3, 3));
            var wrap = Lay(hull, new(-.3f, 0, 0), up, 5f, 2f, 0, side);
            report($"flat, slope, flat, wall under one 5 m picture: {wrap.Faces.Count(f => f.Nodes > 0)} faces, {wrap.Covered}/{wrap.NodeCount} shown, {wrap.Rays} rays",
                wrap.Draped && wrap.Faces.Count(f => f.Nodes > 0) == 4 && wrap.Covered == wrap.NodeCount && Sound(hull, wrap, 5f, 2f) && !wrap.LeaksAtAGlance().Contains(true));
            report("... and as it is that large, each face is masked to its own part", wrap.FindLeaks() && wrap.Faces.All(f => f.Leaks == f.Nodes > 0));
            report("... the slope shows it as seen from the front", wrap.Faces.Any(f => f.Scale.X > 1.41f && f.Scale.Y == 1f && Vector3.Distance(f.At(new(.5f, 0)), new(.2f, -.2f, 0)) < 1e-3f));
            float along = 0.3f + 1.5f;
            report("... the wall is higher than the picture reaches, so it is folded up: 0.4 m up the wall is where a tape measure says", wrap.Faces.Any(f => Vector3.Distance(f.At(new(along + .4f, 0)), new(1.5f, -.1f, 0)) < 1e-3f));
        }
        foreach (int degrees in new[] { 0, 20, 45, 110 })
        {
            var hull = new Hull().Box("cube", new(-2.5f, -2.5f, -2.5f), Vector3.Zero);
            var wrap = Lay(hull, new(-.3f, 0, -.25f), up, 1.5f, 1.5f, degrees);
            report($"corner of a cube, {degrees} degrees: three faces, each plane in one way only, {100 * wrap.Covered / wrap.NodeCount}% shown",
                wrap.Faces.Count(f => f.Nodes > 0) == 3 && Sound(hull, wrap, 1.5f, 1.5f) && wrap.Covered > wrap.NodeCount / 2 && wrap.Covered < wrap.NodeCount);
            var room = new Hull().Box("floor", new(-3, -1, -3), new(0, 0, 0)).Box("a", new(0, -1, -3), new(1, 3, 1)).Box("b", new(-3, -1, 0), new(0, 3, 1));
            wrap = Lay(room, new(-.3f, 0, -.25f), up, 1.5f, 1.5f, degrees);
            report($"corner of a room, {degrees} degrees: three faces", wrap.Faces.Count(f => f.Nodes > 0) == 3 && Sound(room, wrap, 1.5f, 1.5f));
            var box = new Hull().Box("floor", new(-3, -1, -3), new(3, 0, 3)).Box("box", new(0, 0, 0), new(1, 1, 1));
            wrap = Lay(box, new(-.2f, 0, -.15f), up, 1.5f, 1.5f, degrees);
            report($"foot of a box on a floor, {degrees} degrees: {wrap.Faces.Count(f => f.Nodes > 0)} faces, no point twice",
                wrap.Faces.Count(f => f.Nodes > 0) is 3 or 4 && Sound(box, wrap, 1.5f, 1.5f) && wrap.Covered == wrap.NodeCount);
            report("... both walls claim the same part of the picture, so they are masked", wrap.FindLeaks());
        }

        // ---- What must not be reached
        {
            var hull = new Hull().Box("here", new(-2, -1, -2), new(.2f, 0, 2)).Box("there", new(.7f, -1, -2), new(2, 0, 2));
            var wrap = Lay(hull, Vector3.Zero, up, 2f, 1f, 0, side);
            report("a separate part across a gap is not reached", !Points(2f, 1f).Any(p => wrap.At(p).Block == "there"));
            report("... but it lies in the same plane, so the picture must be masked", wrap.FindLeaks() && wrap.Faces[0].Leaks);
            wrap = Lay(hull.Box("ceiling", new(-2, 1, -2), new(2, 2, 2)), Vector3.Zero, up, 2f, 1f, 0, side);
            report("... under a low ceiling as well", wrap.FindLeaks());
            var mask = Cover(wrap, 2f, 1f);
            bool[] cut = mask.Cuts(0, true).Texels(400, 200, true);
            int leaks = 0, lost = 0;
            for (int i = 0; i < cut.Length; i++)
            {
                float x = ((i % 400 + .5f) / 400 - .5f) * 2f;
                if (x > .24f && !cut[i]) leaks++;
                if (x < .19f && MathF.Abs(x) < .95f && MathF.Abs((i / 400 + .5f) / 200 - .5f) < .48f && cut[i]) lost++;
            }
            report($"... and the mask ends at the gap ({leaks} texels beyond it, {lost} missing, {mask.Samples} points)", leaks == 0 && lost == 0);
        }
        {
            // A strip narrower than the coarse search, between two halves of one block.
            var hull = new Hull().Box("floor", new(-2, -1, -2), new(2, 0, 2)).Box("strip", new(.55f, 0, -2), new(.65f, .1f, 2));
            var wrap = Lay(hull, Vector3.Zero, up, 2f, 2f, 0, side);
            wrap.FindLeaks();
            var map = Cover(wrap, 2f, 2f);
            report($"a strip of 10 cm in a 2 m picture is found: {map.Patches.Distinct().Count()} surfaces", map.Blocks.Contains("strip")
                && wrap.Faces.Where(f => f.Nodes > 0).All(f => map.Patches.Contains(f.Index)));
        }
        {
            var hull = new Hull().Box("base", new(-2, -2, -2), new(2, -.5f, 2)).Box("here", new(-2, -.5f, -2), new(.2f, 0, 2)).Box("there", new(.7f, -.5f, -2), new(2, 0, 2));
            var wrap = Lay(hull, Vector3.Zero, up, 6f, 1f, 0, side);
            report($"through a trench 0.5 m deep and up again: {wrap.Faces.Count(f => f.Nodes > 0)} faces, and the first is masked beyond it",
                !wrap.Draped && wrap.Faces.Count(f => f.Nodes > 0) >= 5 && wrap.FindLeaks() && wrap.Faces[0].Leaks && Sound(hull, wrap, 6f, 1f));
            report("... beyond it the picture goes on as if laid through", wrap.At(new(.2f + .5f + .5f + .5f + .3f, 0)) is ("there", var g) && g != 0);
            wrap = Lay(hull, Vector3.Zero, up, 6f, 2f, 0, side);
            report("a larger picture over it: straight on the bottom and beyond it, the sides stay free",
                wrap.Draped && wrap.FindLeaks() && wrap.At(new(1f, 0)) is ("there", 0) && wrap.At(new(.45f, 0)) is ("base", var f) && Vector3.Distance(wrap.Faces[f].At(new(.45f, 0)), new(.45f, -.5f, 0)) < 1e-4f && Sound(hull, wrap, 6f, 2f));
        }

        // ---- Large pictures over single blocks: straight, as seen from the front
        {
            var hull = new Hull();
            for (int x = -4; x < 4; x++)
                for (int z = -4; z < 4; z++)
                    hull.Box($"deck{x},{z}", new(x * 2.5f, -2.5f, z * 2.5f), new(x * 2.5f + 2.5f, 0, z * 2.5f + 2.5f));
            hull.Box("a", new(-5, 0, -2.5f), new(-2.5f, 2.5f, 0)).Box("b", new(0, 0, -2.5f), new(2.5f, 2.5f, 0)).Box("pole", new(-1.1f, 0, 1f), new(-1f, 1.2f, 1.1f)).Box("rail", new(-10, 0, 3f), new(10, .4f, 3.05f))
                .Add("ramp", (new(1, 2, 0), 5), (-side, 0), (-up, 0), (forward, 6), (-forward, -3.5f)).Box("roof", new(-10, 4, -10), new(10, 4.2f, -3)).Box("under", new(-10, -9, -10), new(10, -4, 10));
            foreach (var (name, aim, normal) in new[] { ("the deck", new Vector3(-1.3f, 0, .8f), up), ("a block on it", new(-3.6f, 2.5f, -1.1f), up), ("a ramp on it", new(2.4f, 1.3f, 4.6f), Vector3.Normalize(new(1, 2, 0))) })
                foreach (int degrees in new[] { 0, 30, 90 })
                {
                    Vector3 right = Vector3.Normalize(side - normal * normal.X), top = Vector3.Cross(normal, right);
                    (float sin, float cos) = MathF.SinCos(degrees * MathF.PI / 180f);
                    var wrap = SurfaceWrap<string>.Measure(hull.Cast, aim, normal, right * cos + top * sin, top * cos - right * sin, 8f, 8f);
                    Vector3 Seen(Vector3 v) => v - (normal + up) * (Vector3.Dot(v, up) / (1f + normal.Y));      // turned with the plane, from the ramp to the deck
                    int rays = wrap.Rays, shown = 0, off = 0, hidden = 0, all = 0;
                    foreach (Vector2 p in Points(8f, 8f))
                    {
                        all++;
                        var (block, index) = wrap.At(p);
                        if (block == null)
                            continue;
                        WrapFace face = wrap.Faces[index];
                        shown++;
                        Vector3 at = face.At(p), front = at - aim - wrap.Front * Vector3.Dot(at - aim, wrap.Front);     // where it is seen
                        if (face.Straight && Vector3.Distance(front, (name == "a ramp on it" ? Seen(right * cos + top * sin) * p.X + Seen(top * cos - right * sin) * p.Y : wrap.Faces[0].Direction(p))) > .002f) off++;
                        if (block is "roof" or "under") hidden++;
                    }
                    report($"8 m over {name}, {degrees} degrees: in one piece as seen from the front, {100 * shown / all} % shown, nothing on other decks, {rays} rays",
                        wrap.Draped && Vector3.Dot(wrap.Front, up) > .999f && off == 0 && hidden == 0 && shown > all * .93f && Sound(hull, wrap, 8f, 8f, .02f) && rays < 6500);
                }
            var slope = Vector3.Normalize(new Vector3(1, 2, 0));
            var onDeck = Lay(hull, new(5.05f, 0, 4.7f), up, 8f, 8f, 0, side);
            report("the arrow keys move a large one from the deck onto a ramp", onDeck.Draped && onDeck.Push(new(-.1f, 0)) is var (climbed, ramp) && Vector3.Distance(climbed, new(4.95f, .025f, 4.7f)) < 2e-3f && Vector3.Dot(ramp.Normal, slope) > .999f);
            var onRamp = Lay(hull, new(4.95f, .025f, 4.7f), slope, 8f, 8f, 0, Vector3.Normalize(side - slope * slope.X));
            int before = onRamp.Faces.Count;
            report("... and back", onRamp.Push(new(.15f, 0)) is var (down, deck) && MathF.Abs(down.Y) < 1e-3f && down.X > 5.05f && Vector3.Dot(deck.Normal, up) > .999f && onRamp.Faces.Count == before);
            var end = Lay(hull, new(-1f, 0, 9f), up, 8f, 8f, 0, side);
            report("... and round the end of the hull", end.Push(new(0, -1.3f)) is var (over, wallFace) && Vector3.Distance(over, new(-1f, -.3f, 10f)) < 2e-3f && Vector3.Dot(wallFace.Normal, forward) > .999f);
            var chamfer = new Hull().Box("top", new(-5, -5, -5), new(0, 0, 5)).Add("chamfer", (new(1, 1, 0), 0), (side, 1.5f), (-side, 0), (-up, 5), (forward, 5), (-forward, 5));
            var over45 = Lay(chamfer, new(-.5f, 0, 2.5f), up, 8f, 8f, 0, side);
            report($"8 m over a 45 degree edge and on down the side, and round the end of the slope: {100 * over45.Covered / over45.NodeCount} % shown", over45.Draped && Sound(chamfer, over45, 8f, 8f, .02f) && over45.Covered > over45.NodeCount * .9f
                && over45.Faces.Any(f => f.Nodes > 0 && Vector3.Dot(f.Normal, side) > .999f && f.Scale == Vector2.One && Vector3.Distance(f.At(new(2.5f, 1f)), new(1.5f, -2f, 1.5f)) < 2e-3f));
            var beside = Lay(hull, new(-3.7f, 1.2f, 0), forward, 8f, 8f, 0, side);
            report("8 m on the side of a block: goes on on the deck in front of it, not between blocks inside the deck",
                beside.Faces.Any(f => f.Nodes > 60 && f.Normal == up) && beside.Faces.Count(f => f.Straight && f.Nodes > 0) == 1 && Sound(hull, beside, 8f, 8f, .02f));
        }
        // ---- Corner slopes lie askew to the picture: it must go on over their edges without a break. At 45 degrees they are in line with it.
        foreach (int degrees in new[] { 0, 20, 45, 135, 250 })
        {
            var hull = new Hull().Box("deck", new(-9, -2.5f, -9), new(9, 0, 9)).Add("corner", (new(1, 1, 1), 2.5f), (-side, 0), (-up, 0), (-forward, 0)).Add("cut", (new(1, 1, 1), 5.5f), (side, 5f), (forward, 5f), (-side, -2.5f), (-up, 0), (-forward, -2.5f), (up, 1f));
            var wrap = Lay(hull, new(-.4f, 0, 1.2f), up, 9f, 7f, degrees);
            int off = 0, askew = 0, box = 0;
            foreach (Vector2 p in Points(9f, 7f))
            {
                var (block, index) = wrap.At(p);
                if (block == null || !wrap.Faces[index].Straight)
                    continue;
                WrapFace face = wrap.Faces[index];
                Vector3 at = face.At(p), flat = wrap.Faces[0].At(p);
                askew += face.Askew ? 1 : 0;
                off += MathF.Abs(at.X - flat.X) + MathF.Abs(at.Z - flat.Z) > .002f || Vector2.Distance(face.Flat(at), p) > .001f ? 1 : 0;
                // Where the renderer paints it: the box in its size, with the texture drawn askew.
                if (face.Skew(9f, 7f) is not { } skew)
                    continue;
                Vector2 size = face.Box(9f, 7f), there = skew.ToBox(p / new Vector2(9f, 7f)), again = skew.ToPicture(there) * new Vector2(9f, 7f);
                box += MathF.Abs(there.X) > .5f || MathF.Abs(there.Y) > .5f || Vector2.Distance(again, p) > .001f
                    || Vector3.Distance(face.Origin + face.X * (there.X * size.X) + face.Y * (there.Y * size.Y), at) > .002f ? 1 : 0;
            }
            wrap.FindLeaks();
            bool[] left = wrap.LeaksAtAGlance();
            report($"corner slopes under 9 x 7 m, {degrees} degrees: in one piece as seen from the front, {askew} points askew", wrap.Draped && (degrees is 45 or 135 ? askew == 0 : askew > 60) && off == 0 && Sound(hull, wrap, 9f, 7f, .02f));
            report("... drawn askew into a box that holds it, placed with a picture of its own, and there while it moves", box == 0 && wrap.Faces.Where(f => f.Askew && f.Nodes > 0).All(f => f.Leaks && (!left[f.Index] || f.Nodes * 25 < wrap.Covered)));
        }
        {
            // While it moves, each way of lying askew needs a picture once: it must not depend on where the picture is.
            var hull = new Hull();
            for (int i = 0; i < 25; i++)
                hull.Add($"{i}", (side, i % 5 * 2.5f + 2.5f), (-side, -(i % 5 * 2.5f)), (forward, i / 5 * 2.5f + 2.5f), (-forward, -(i / 5 * 2.5f)), (up, 2.5f), (-up, 0), (new(1, 1, 1), 9.4f));
            var lies = new HashSet<PictureSkew>();
            int aims = 0, slopes = 0;
            float off = 0;
            for (float x = .3f; x < 12f; x += .45f)
                for (float z = .4f; z < 12f; z += .55f)
                    if (hull.Cast(new(x, 5, z), -up, 6) is { Count: > 0 } hits && hits.MinBy(h => h.Distance) is var hit && hit.Normal.Y > .99f)
                    {
                        aims++;
                        foreach (WrapFace face in Lay(hull, hit.Position, up, 6.7f, 6.7f, 0).Faces.Where(f => f.Nodes > 0))
                            if (face.Skew(6.7f, 6.7f) is { } skew)
                            {
                                slopes++;
                                lies.Add(skew.Rounded());
                                foreach (Vector2 corner in new[] { new Vector2(.5f, .5f), new Vector2(-.5f, .5f) })
                                    off = MathF.Max(off, Vector2.Distance(skew.ToPicture(corner), skew.Rounded().ToPicture(corner)) * 6.7f);
                            }
                    }
            report($"the pictures for that: {lies.Count} for {slopes} slopes under {aims} aims, off by {off * 1000:0} mm at most", slopes > 20 && lies.Count <= 4 && off < .015f);
        }
        {
            // The end of a hull behind a corner slope, as under the wing of a ship: from a slope that lies askew round to the back.
            var hull = new Hull().Add("wing", (up, 0), (-up, 2), (new(1, 1, 1), 0), (-side, 9), (-forward, 9), (new(1, -1, 1), 4f));
            var wrap = Lay(hull, new(-1f, 0, -1.4f), up, 8f, 8f, 20);
            bool round = false, gaps = false;
            foreach (Vector2 p in Points(8f, 8f))
                foreach (Vector2 step in new[] { new Vector2(.01f, 0), new Vector2(0, .01f) })
                    if (wrap.At(p) is var (a, f) && wrap.At(p + step) is var (b, g) && a != null && b != null && f != g)
                    {
                        round |= !wrap.Faces[g].Straight || !wrap.Faces[f].Straight;
                        gaps |= Vector3.Distance(wrap.Faces[f].At(p), wrap.Faces[g].At(p + step)) > .04f;
                    }
            report($"over a corner slope and round the end of the hull: no break at any edge ({string.Join(" ", wrap.Faces.Where(f => f.Nodes > 0).Select(f => $"{(f.Straight ? "straight" : "folded")}{(f.Askew ? " askew" : "")}"))})", round && !gaps && Sound(hull, wrap, 8f, 8f, .02f));
        }
        {
            // The same small: folding would tear it.
            var hull = new Hull().Box("floor", new(-3, -1, -3), new(3, 0, 3)).Box("box", new(0, 0, 0), new(.5f, .5f, .5f));
            var wrap = Lay(hull, new(.25f, .5f, .25f), up, 2f, 2f, 0, side);
            report("2 m over a block of 0.5 m: torn if folded, so it is laid straight", wrap.Draped && wrap.At(new(.6f, .6f)) is ("floor", var f) && Vector3.Distance(wrap.Faces[f].At(new(.6f, .6f)), new(.85f, 0, -.35f)) < 1e-4f && wrap.Covered == wrap.NodeCount);
            wrap = Lay(new Hull().Box("floor", new(-3, -1, -3), new(3, 0, 3)).Box("step", new(0, 0, -3), new(3, .5f, 3)), new(-.2f, 0, 0), up, 2f, 2f, 0, side);
            report("... over a straight step it is still folded", !wrap.Draped && wrap.Faces.Count(f => f.Nodes > 0) == 3 && wrap.Covered == wrap.NodeCount);
            var pads = new Hull().Box("here", new(-2, -.3f, -2), new(1, 0, 2)).Box("there", new(1.4f, -.3f, -2), new(4, 0, 2)).Box("lower", new(-4, -1.5f, -4), new(4, -1.2f, 4));
            wrap = Lay(pads, Vector3.Zero, up, 5f, 3.5f, 0, side);
            report("5 m on a plate: not on one beside it, nor on one below", wrap.Draped && !Points(5f, 3.5f).Any(p => wrap.At(p).Block is "there" or "lower"));
        }
        {
            var hull = new Hull().Box("plate", new(-1, -.1f, -1), new(0, 0, 1)).Box("hull", new(-3, -2, -3), new(3, -.6f, 3));
            var wrap = Lay(hull, new(-.2f, 0, 0), up, 1f, .6f, 0, side);
            report("round the edge of a 10 cm plate to its back, not to the hull behind it",
                wrap.Faces.Any(f => f.Nodes > 0 && Vector3.Dot(f.Normal, -up) > .99f) && !Points(1f, .6f).Any(p => wrap.At(p).Block == "hull") && Sound(hull, wrap, 1f, .6f));
        }
        {
            var hull = new Hull().Box("floor", new(-2, -1, -2), new(2, 0, 2)).Box("bolt", new(.2f, 0, .1f), new(.24f, .02f, .14f)).Box("rail", new(-.3f, 0, -2), new(-.27f, .02f, 2));
            var wrap = Lay(hull, Vector3.Zero, up, 1f, 1f, 10);
            report("bolts and trims of 2 cm belong to the plane", wrap.Faces.Count(f => f.Nodes > 0) == 1 && wrap.Covered == wrap.NodeCount);
        }

        // ---- Curved
        {
            var sides = new List<(Vector3, float)> { (forward, 2), (-forward, 2) };
            for (int i = 0; i < 24; i++)
                sides.Add((new(MathF.Sin(i * MathF.PI / 12), MathF.Cos(i * MathF.PI / 12), 0), 1f));
            var hull = new Hull().Add("tank", [.. sides]);
            var wrap = Lay(hull, up, up, 2f, 1f, 0, side);
            report($"a tank of 24 flat sides: {wrap.Faces.Count(f => f.Nodes > 0)} faces, {wrap.Covered}/{wrap.NodeCount} shown",
                wrap.Faces.Count(f => f.Nodes > 0) is >= 7 and <= 9 && wrap.Covered == wrap.NodeCount && Sound(hull, wrap, 2f, 1f));
        }

        // ---- What is highlighted of a placed decal
        {
            string a = "a", b = "b";
            float Size(List<(int Patch, float X1, float Y1, float X2, float Y2)> l) => l.Sum(s => (s.X2 - s.X1) * (s.Y2 - s.Y1));
            var whole = new CoverageMap<string>((x, y) => a);
            report("highlight: one area for a whole decal", whole.Areas() is [(0, -.5f, -.5f, .5f, .5f)]);
            var folded = new CoverageMap<string>((x, y) => x < .1f ? (a, 0) : (b, 1));
            var both = folded.Areas();
            report("highlight: one area on each side of a fold, together the whole decal", both.Count == 2 && MathF.Abs(Size(both) - 1f) < 1e-4f && both.All(s => (s.X1 + s.X2) / 2 < .1f == (s.Patch == 0)));
            const int cells = CoverageMap<string>.Side;
            var random = new Random(3);
            var ink = Enumerable.Range(0, cells * cells).Select(i => random.Next(4) > 0 && i / cells > 20).ToArray();
            var parts = folded.Areas(ink);
            bool exact = true;
            for (int y = 0; y < cells; y++)
                for (int x = 0; x < cells; x++)
                {
                    float u = Math.Clamp(x / 128f - .5f, -.499f, .499f), v = Math.Clamp(y / 128f - .5f, -.499f, .499f);
                    exact &= parts.Count(p => p.X1 < u && u < p.X2 && p.Y1 < v && v < p.Y2) == (ink[y * cells + x] ? 1 : 0);
                }
            report("highlight: exactly where the picture has something, nowhere twice", exact);
            folded.Remove(b);
            report("highlight: ends where a block is gone", folded.Areas() is [(0, -.5f, -.5f, < .11f and > .09f, .5f)]);
            folded.Remove(a);
            report("highlight: nothing when all are gone", folded.Areas().Count == 0);
            var letter = new byte[64 * 32 * 4];     // something in the upper left quarter
            for (int row = 0; row < 16; row++)
                for (int column = 0; column < 32; column++)
                    letter[(row * 64 + column) * 4 + 3] = 255;
            report("highlight: the picture is the right way up", whole.Areas(new SE2DecalStudio.Content.Raster(64, 32, letter).Ink(cells)) is [(0, -.5f, > -.02f and < .02f, > -.02f and < .02f, .5f)]);
        }

        // ---- Damaged and unfinished blocks
        {
            report("condition of a block: whole when finished, washed out when damaged, bare below half", BlockWear.Strength(1f) == 1f && BlockWear.Strength(.99f) == 1f && BlockWear.Strength(.9f) is > .2f and < .6f
                && BlockWear.Strength(.5f) == BlockWear.Strength(.9f) && BlockWear.Strength(.4f) == 0f && BlockWear.Strength(0f) == 0f && BlockWear.Strength(float.NaN) == 1f);
            string a = "a", b = "b";
            var map = new CoverageMap<string>((x, y) => x < 0f ? (a, 0) : y < 0f ? (b, 0) : (b, 1));
            byte Left(int patch, float x, float y, bool masked = true) => map.Cuts(patch, masked) is var cuts && cuts.Texels(200, 200, true)[At(x, y)] ? (byte)0 : cuts.Faded(200, 200)?[At(x, y)] ?? 255;
            int At(float x, float y) => (int)((.5f - y) * 200) * 200 + (int)((x + .5f) * 200);
            report("nothing is faded at first", !map.IsFadedIn(0) && map.Cuts(0, true).Faded(10, 10) == null);
            report("a block is damaged: it fades there on both faces, and nowhere else", map.Fade(b, .35f) && !map.Fade(b, .35f) && map.IsFadedIn(0) && map.IsFadedIn(1) && !map.HasCuts
                && Left(0, .3f, -.3f) == 89 && Left(1, .3f, .3f) == 89 && Left(0, -.3f, -.3f) == 255 && Left(0, .3f, .3f) == 0);
            report("... up to the very edge of its part", Left(1, .3f, .003f) == 89 && Left(1, .01f, .3f) == 89 && Left(0, .3f, -.01f) == 89);
            report("... almost destroyed: nothing is left there, but the decal stays", map.Fade(b, 0f) && Left(0, .3f, -.3f, false) == 0 && Left(0, -.3f, -.3f, false) == 255 && map.IsAlive(1) && !map.HasCuts
                && map.IsHidden(.3f, -.3f) && !map.IsHidden(-.3f, .3f) && map.Areas() is [(0, -.5f, -.5f, < .01f, .5f)]);
            report("... not even a line at the edge of a mask", map.Cuts(1, true) is var bare && bare.Texels(900, 900, true) is var gone && bare.Faded(900, 900) is { } some && !some.Where((s, i) => s > 0 && !gone[i]).Any());
            report("... repaired: as before", map.Fade(b, 1f) && !map.IsFadedIn(0) && !map.IsFadedIn(1) && Left(0, .3f, -.3f) == 255 && !map.Fade(b, 1f));
            map.Fade(b, .35f);
            map.Remove(b);
            report("... destroyed while damaged: cut away, and no longer damaged", !map.IsFadedIn(0) && !map.IsFadedIn(1) && map.IsCut(.3f, -.3f) && !map.IsAlive(1));

            var pixels = new byte[40 * 20 * 4];
            for (int i = 0; i < pixels.Length; i += 4)
                (pixels[i], pixels[i + 1], pixels[i + 3]) = ((byte)(i / 4 % 40 * 6), (byte)(i / 160 * 12), 200);
            var picture = new SE2DecalStudio.Content.Raster(40, 20, pixels);
            report("fading leaves the colours and takes that much of the opacity", picture.Cut(new bool[800], Enumerable.Repeat((byte)89, 800).ToArray()) is var faded && faded.Pixels[3] == 70 && faded.Pixels[4] == 6 && picture.Cut(new bool[800]).Id == picture.Id);
            var straight = picture.Skewed(new(1, 0, 0, 1));
            report("a picture drawn askew by nothing is the same", straight.Id == picture.Id);
            var lies = new PictureSkew(1.3f, -.3f, -.2f, 1.2f);
            var skewed = picture.Skewed(lies);
            bool right = true;
            foreach (var p in new[] { new Vector2(0, 0), new(.3f, .2f), new(-.35f, .3f), new(.2f, -.4f) })
            {
                Vector2 q = lies.ToBox(p);
                int at = ((int)((.5f - q.Y) * 20) * 40 + (int)((q.X + .5f) * 40)) * 4;
                right &= MathF.Abs(skewed.Pixels[at] / 6f - (p.X + .5f) * 40 + .5f) < 1.2f && MathF.Abs(skewed.Pixels[at + 1] / 12f - (.5f - p.Y) * 20 + .5f) < 1.2f && skewed.Pixels[at + 3] == 200;
            }
            report("a picture drawn askew: each point where the box needs it, nothing beside it", right && skewed.Pixels[3] == 0 && skewed.Pixels[^1] == 0);
        }

        // ---- What it costs: a ray takes about 6 microseconds in the game
        foreach (var (size, most) in new[] { (.5f, 600), (1f, 900), (2f, 2200), (5f, 3000) })
        {
            // Half metre blocks round an edge.
            var hull = new Hull();
            for (int y = -6; y < 0; y++)
                for (int z = -6; z < 6; z++)
                    for (int x = y == -1 ? -6 : -1; x < 0; x++)
                        hull.Box($"{x},{y},{z}", new(x * .5f, y * .5f, z * .5f), new(x * .5f + .5f, y * .5f + .5f, z * .5f + .5f));
            var wrap = Lay(hull, new(-.2f, 0, .1f), up, size, size, 20);
            int measured = wrap.Rays;
            wrap.FindLeaks();
            int leaks = wrap.Rays - measured;
            Cover(wrap, size, size);
            int cover = wrap.Rays - measured - leaks;
            report($"{size} m over an edge of blocks: {measured} rays while it moves, {leaks} when it rests, {cover} when placed", measured <= most && leaks <= 2000 && cover <= 10000);
        }

        // ---- Limits, repeatability, moving
        {
            var hull = edges[2].Hull;
            var plain = Lay(new Hull().Box("plate", new(-9, -1, -9), new(9, 0, 9)), Vector3.Zero, up, 10f, 10f, 30);
            report("10 x 10 m on one plane needs no mask", plain.Covered == plain.NodeCount && !plain.FindLeaks() && !plain.LeaksAtAGlance()[0]);
            var big = Lay(hull, new(-1f, 0, 0), up, 10f, 10f, 30);
            report($"10 x 10 m: {big.NodeCount} nodes, {big.Rays} rays", big.NodeCount <= 441 && big.Rays < 5000);
            var small = Lay(hull, new(-.02f, 0, 0), up, .1f, .1f, 30);
            report("0.1 x 0.1 m over an edge", small.Faces.Count(f => f.Nodes > 0) == 2 && small.Covered == small.NodeCount && Sound(hull, small, .1f, .1f));
            report("the same place gives the same result", Lay(hull, new(-.2f, 0, .1f), up, 1f, 1f, 33).SameAs(Lay(hull, new(-.2f, 0, .1f), up, 1f, 1f, 33)));
            report("another place does not", !Lay(hull, new(-.2f, 0, .1f), up, 1f, 1f, 33).SameAs(Lay(hull, new(-.21f, 0, .1f), up, 1f, 1f, 33)));
            var pushed = Lay(hull, new(-.2f, 0, .1f), up, 1f, 1f, 0, side).Push(new(.3f, 0));
            report("pushed over the edge the centre goes down the wall", pushed is var (at, face) && Vector3.Distance(at, new(0, -.1f, .1f)) < 1e-3f && Vector3.Dot(face.Normal, side) > .999f);
            report("pushed off the hull it stays", Lay(new Hull().Box("plate", new(-1, -.02f, -1), new(0, 0, 1)), new(-.2f, 0, 0), up, 1f, 1f, 0, side).Push(new(.3f, 0)) == null);
            var none = Lay(new Hull(), Vector3.Zero, up, 1f, 1f, 0);
            report("no surface at all: nothing shown", none.Covered == 0 && none.At(Vector2.Zero).Face == -1 && !none.FindLeaks() && none.Border().All(b => b == null));
        }

        // ---- Details of a block: one deep box
        {
            var recessed = new Hull().Box("a", new(-3, -1, -3), new(-.12f, 0, 3)).Box("a", new(-.12f, -1, -3), new(0, -.1f, 3));
            var wrap = Lay(recessed, new(-.25f, 0, 0), up, 1f, 1f, 0, side);
            report($"a strip along the edge lies 0.1 m lower: the picture still goes round it ({wrap.Covered}/{wrap.NodeCount})", wrap.Faces[0].Depth > 0f && wrap.Covered == wrap.NodeCount && wrap.Faces.Any(f => f.Nodes > 0 && Vector3.Dot(f.Normal, side) > .999f));
            report("... pushed onto the strip its centre is on the surface there", Lay(recessed, new(-.25f, 0, 0), up, 1f, 1f, 0, side).Push(new(.2f, 0)) is var (at, _) && Vector3.Distance(at, new(-.05f, -.1f, 0)) < 2e-3f);

            Vector3 tilted = Vector3.Normalize(new(.4f, 1, 0));
            Hull Deck(float gap) => new Hull().Add("ramp", (tilted, 0), (-side, .5f), (side, .5f - gap), (-up, .6f), (forward, .5f), (-forward, .5f)).Box("deck", new(.5f, -1, -4), new(6, -.2f, 4)).Box("panel", new(1, -.5f, -1), new(1.5f, -.1f, 1));
            var ramp = Lay(Deck(0), Vector3.Zero, tilted, 4f, 4f, 0, Vector3.Normalize(new(1, -.4f, 0)));
            report("a large picture aimed at a ramp beside a deck with panels: straight on the deck, and the ramp is part of it", ramp.Faces[0].Depth > 0f && Vector3.Dot(ramp.Faces[0].Normal, up) > .999f && ramp.At(Vector2.Zero).Block == "ramp" && ramp.At(new(1.8f, 0)).Block == "deck" && Sound(Deck(0), ramp, 4f, 4f, .013f));
            var apart = Lay(Deck(.2f), Vector3.Zero, tilted, 4f, 4f, 0, Vector3.Normalize(new(1, -.4f, 0)));
            report("... if the deck is not connected, straight on the ramp and nothing on top of the deck", Vector3.Dot(apart.Faces[0].Normal, tilted) > .999f && apart.At(Vector2.Zero).Block == "ramp"
                && !Points(4f, 4f).Any(p => apart.At(p) is var (block, face) && block is "deck" or "panel" && Vector3.Dot(apart.Faces[face].Normal, up) > .5f));
        }

        // ---- Many hulls of blocks and slopes, from everywhere, also with rounded edges as collision shapes have them and turned in space
        {
            var random = new Random(5);
            int bad = 0, empty = 0, most = 0, rays = 0;
            for (int i = 0; i < 150; i++)
            {
                var hull = new Hull();
                float[] heights = new float[25];
                for (int c = 0; c < 25; c++)
                    heights[c] = random.Next(0, 3) * .5f;
                for (int c = 0; c < 25; c++)
                {
                    float x = (c % 5 - 2) * .5f - .25f, z = (c / 5 - 2) * .5f - .25f, h = heights[c];
                    hull.Box($"b{c}", new(x, -1, z), new(x + .5f, h, z + .5f));
                    if (random.Next(3) == 0)        // a slope on top, down towards +X
                        hull.Add($"s{c}", (new(1, 1, 0), x + .5f + h), (-side, -x), (-up, -h), (forward, z + .5f), (-forward, -z));
                }
                Vector3 from = new((float)random.NextDouble() - .5f, 4, (float)random.NextDouble() - .5f);
                SurfaceHit<string> aim = hull.Cast(from, -up, 6).MinBy(h => h.Distance);
                float width = .3f + (float)random.NextDouble() * 1.2f, height = .3f + (float)random.NextDouble() * 1.2f;
                var wrap = Lay(hull, aim.Position, aim.Normal, width, height, random.Next(360));
                if (wrap.Covered == 0) empty++;
                if (!Sound(hull, wrap, width, height, 0.013f)) bad++;
                (most, rays) = (Math.Max(most, wrap.Faces.Count), Math.Max(rays, wrap.Rays));
            }
            report($"150 random hulls: every point on a visible surface, none stretched or twice; up to {most} faces ({bad} bad, {empty} empty)", bad == 0 && empty <= 2);
        }

        // ---- Which part is on which block and face, and what is left when a block goes
        {
            var hull = new Hull().Box("top", new(-3, -3, -3), new(0, 0, 0)).Box("top2", new(-3, -3, 0), new(0, 0, 3));
            var wrap = Lay(hull, new(-.2f, 0, .1f), up, 1f, 1f, 0, side);
            string[] names = ["top", "top2"];
            var map = new CoverageMap<string>((x, y) => wrap.At(new(x, y)) is var (b, f) && b != null ? (names[Array.IndexOf(names, b)], f) : default);
            report($"blocks and faces: {map.AllBlocks.Count} pairs of 2 blocks, {map.Samples} points", map.AllBlocks.Count == 4 && map.Blocks.Count == 2 && map.Patches.Max() == 1);
            report("both faces are there", map.IsAlive(0) && map.IsAlive(1) && !map.HasCuts);
            report("one point for each block and face, and it is on it", map.Examples().Count() == 4 && map.Examples().All(e => wrap.At(new(e.X, e.Y)) is var (b, f) && b == e.Block && f == e.Patch));
            map.Remove("top");
            // Right is +X and top is -Z here (X x Y = normal): block "top" (z < 0) is above y = 0.1.
            report("a block that goes takes its part from both faces and leaves the rest",
                map.IsAlive(0) && map.IsAlive(1) && map.IsCut(-.2f, .3f) && map.IsCut(.4f, .3f) && !map.IsCut(-.2f, -.3f) && !map.IsCut(.4f, -.3f));
            report("each face is cut only where it is shown itself", Cut(map.Cuts(0, false), -.2f, .3f) && !Cut(map.Cuts(0, false), .4f, .3f) && Cut(map.Cuts(1, false), .4f, .3f) && !Cut(map.Cuts(1, false), -.2f, .3f));
            report("a masked face shows only its own part", Cut(map.Cuts(1, true), -.2f, -.3f) && !Cut(map.Cuts(1, true), .4f, -.3f) && !Cut(map.Cuts(1, true), .2f, -.3f));
            var back = new CoverageMap<string>(map.SaveCells(), map.AllBlocks, map.Gone, map.Patches);
            report("saved and loaded: the same parts", back.HasCuts && back.PatchAt(.4f, -.3f) == 1 && back.PatchAt(-.2f, -.3f) == 0 && back.IsCut(.4f, .3f)
                && back.Cuts(1, true).Texels(300, 300, true).AsSpan().SequenceEqual(map.Cuts(1, true).Texels(300, 300, true)));
            map.Remove("top2");
            report("without blocks no face is left", !map.IsAlive(0) && !map.IsAlive(1));

            static bool Cut(CutMap cuts, float x, float y) => cuts.Texels(100, 100, true)[(int)((.5f - y) * 100) * 100 + (int)((x + .5f) * 100)];
        }
    }

    /// <summary>
    /// What the renderer paints: each box shows its picture on everything inside it. On ships of 2.5 m blocks, as in the game, with pictures of several metres.
    /// </summary>
    public static void Large(Action<string, bool> report)
    {
        // A deck of large blocks with one ramp on it, whose ridge is rounded with small facets: the picture must not jump when the aim goes from one to the other.
        {
            var hull = new Hull();
            for (int x = -3; x < 4; x++)
                for (int z = -4; z < 5; z++)
                    hull.Box($"d{x},{z}", new(x * 2.5f, -2.5f, z * 2.5f), new(x * 2.5f + 2.5f, 0, z * 2.5f + 2.5f));
            const float R = .25f, Y = 2.5f - R * 1.41421356f;
            var sides = new List<(Vector3, float)> { (new(0, 1, 1), 2.5f), (Vector3.UnitX, 2.5f), (-Vector3.UnitX, 0), (-Vector3.UnitY, 0), (-Vector3.UnitZ, 0) };
            foreach (int degrees in new[] { 60, 75, 90, 105, 120, 135, 150, 165 })
            {
                Vector3 facet = new(0, MathF.Sin(degrees * MathF.PI / 180f), MathF.Cos(degrees * MathF.PI / 180f));
                sides.Add((facet, facet.Y * (Y - R) + facet.Z * R + R));
            }
            hull.Add("ramp", [.. sides]);
            int laid = 0, whole = 0, straight = 0, aligned = 0, stripes = 0, onRamp = 0;
            for (float z = -2.2f; z < 4.2f; z += .1f)
            {
                SurfaceHit<string> aim = hull.Cast(new(1.33f, 9, z), -Vector3.UnitY, 20).MinBy(h => h.Distance);
                if (aim.Normal.Y < .5f)
                    continue;
                var wrap = Lay(hull, aim.Position, aim.Normal, 4.15f, 4.61f, 0, Vector3.UnitX);
                laid++;
                onRamp += aim.Normal.Y < .99f ? 1 : 0;
                whole += wrap.Covered > wrap.NodeCount * .97f ? 1 : 0;       // a row of points can fall on the steep back of the ridge, which stays bare
                straight += wrap.Draped && wrap.Front.Y > .999f ? 1 : 0;
                // The same place of the picture is at the same place below, whatever is aimed at.
                aligned += wrap.Faces.All(f => f.Nodes == 0 || new[] { new Vector2(1.5f, 0), new Vector2(0, 1.5f), new Vector2(-1, -1) }.All(p =>
                {
                    Vector3 at = f.At(p), below = aim.Position + new Vector3(p.X, 0, -p.Y);
                    return MathF.Abs(at.X - below.X) < .003f && MathF.Abs(at.Z - below.Z) < .003f;
                })) ? 1 : 0;
                bool[] left = wrap.LeaksAtAGlance();
                stripes += wrap.Faces.Count(f => f.Index > 0 && f.Nodes is > 0 and < 12 && f.Normal.Y < .999f && !left[f.Index]);
            }
            report($"large, over one ramp on a deck: whole ({whole}), straight on the deck ({straight}) and in one place ({aligned}) for all {laid} aims, {onRamp} of them on the ramp; {stripes} facets that would draw lines while it moves",
                onRamp > 15 && whole == laid && straight == laid && aligned == laid && stripes == 0);
        }

        foreach (float size in new[] { 3f, 6f, 10f })
        {
            var random = new Random(11);
            int ships = 12, glance = 0, seen = 0, same = 0, pauses = 0, longest = 0, hidden = 0, painted = 0, moving = 0, placed = 0, shown = 0, nodes = 0, faces = 0, masked = 0, rays = 0, leaks = 0, cover = 0, worst = 0;
            for (int ship = 0; ship < ships; ship++)
            {
                var hull = new Hull();
                const float B = 2.5f;
                var full = new bool[7, 4, 7];
                for (int x = 0; x < 7; x++)
                    for (int z = 0; z < 7; z++)
                    {
                        int h = random.Next(1, 4);
                        for (int y = 0; y < h; y++) full[x, y, z] = y == 0 || random.Next(8) > 0;
                    }
                for (int x = 0; x < 7; x++)
                    for (int y = 0; y < 4; y++)
                        for (int z = 0; z < 7; z++)
                        {
                            Vector3 a = new((x - 3.5f) * B, (y - 2) * B, (z - 3.5f) * B), b = a + new Vector3(B);
                            if (full[x, y, z])
                                hull.Box($"b{x},{y},{z}", a, b);
                            else if (y > 0 && full[x, y - 1, z] && random.Next(3) == 0)
                                hull.Add($"s{x},{y},{z}", (x + z) % 2 == 0 ? (new(1, 1, 0), b.X + a.Y) : (new(1, 1, 1), b.X + a.Y + a.Z), (-Vector3.UnitX, -a.X), (-Vector3.UnitY, -a.Y), (Vector3.UnitZ, b.Z), (-Vector3.UnitZ, -a.Z));
                        }
                bool wall = ship % 2 == 0;
                Vector3 from = wall ? new(20, -.8f, (float)random.NextDouble() * 6 - 3) : new((float)random.NextDouble() * 6 - 3, 20, (float)random.NextDouble() * 6 - 3);
                SurfaceHit<string> aim = hull.Cast(from, wall ? -Vector3.UnitX : -Vector3.UnitY, 40).MinBy(h => h.Distance);
                float turned = random.Next(4) * 90 + random.Next(2) * 20;
                var wrap = Lay(hull, aim.Position, aim.Normal, size, size, turned);
                // As in the game, where it stops whenever the frame has no more time: here after every single step.
                int cast = 0, before = 0;
                bool Pause() { pauses++; (longest, before) = (Math.Max(longest, cast - before), cast); return true; }
                SurfaceRays<string> counted = (from, direction, length) => { cast++; return hull.Cast(from, direction, length); };
                var paused = Lay(counted, aim.Position, aim.Normal, size, size, turned);
                while (!paused.Work(Pause)) { }
                bool alike = paused.SameAs(wrap) && paused.Rays == wrap.Rays && paused.Nodes().SequenceEqual(wrap.Nodes());
                int measured = wrap.Rays;
                bool[] left = wrap.LeaksAtAGlance();
                left[0] = false;
                glance = Math.Max(glance, wrap.Rays - measured);
                seen += wrap.Nodes().Count(n => !left[n.Face]);
                measured = wrap.Rays;
                wrap.FindLeaks();
                int leak = wrap.Rays - measured;
                var map = Cover(wrap, size, size);
                while (!paused.FindLeaks(Pause)) { }
                var covering = Cover(paused, size, size, false);
                while (!covering.Work(Pause)) { }
                same += alike && covering.SameAs(map) && paused.Faces.Select(f => f.Leaks).SequenceEqual(wrap.Faces.Select(f => f.Leaks)) ? 1 : 0;
                (rays, leaks, cover) = (Math.Max(rays, measured), Math.Max(leaks, leak), Math.Max(cover, wrap.Rays - measured - leak));
                (shown, nodes, faces) = (shown + wrap.Covered, nodes + wrap.NodeCount, faces + wrap.Faces.Count(f => f.Nodes > 0));
                masked += wrap.Faces.Count(f => f.Leaks);
                int wrongHere = 0;
                foreach (var (at, normal) in hull.Surface(.2f))
                {
                    int right = 0, wrongMoving = 0, wrongHidden = 0, wrongPlaced = 0;
                    foreach (WrapFace f in wrap.Faces)
                    {
                        if (f.Nodes == 0 || Vector3.Dot(normal, f.Normal) < .3f || f.Height(at) > f.High + .02f || f.Height(at) < f.Low - .02f) continue;
                        Vector2 p = f.Flat(at);
                        if (MathF.Abs(p.X) > size / 2 || MathF.Abs(p.Y) > size / 2) continue;
                        if (Near(p, f.Index)) { right++; continue; }
                        wrongMoving++;
                        if (!left[f.Index] && !f.Straight) wrongHidden++;       // straight ones show too much only where it belongs, seen from the front
                        if (!f.Leaks) wrongPlaced++;
                    }
                    if (right > 0) painted++;
                    if (wrongMoving > 0) moving++;
                    if (wrongHidden > 0) hidden++;
                    if (wrongPlaced > 0) { placed++; wrongHere++; }

                    bool Near(Vector2 p, int face)
                    {
                        for (int i = -1; i <= 1; i++)
                            for (int j = -1; j <= 1; j++)
                                if (map.PatchAt(p.X / size + i * .01f, p.Y / size + j * .01f) == face) return true;
                        return false;
                    }
                }
                worst = Math.Max(worst, wrongHere);
            }
            Console.WriteLine($"     {size} m: {faces / (float)ships:0.0} surfaces, {masked / (float)ships:0.0} masked, {100f * shown / nodes:0} % of the picture shown; wrong: {100f * moving / painted:0.0} % if everything showed while it moves, {100f * hidden / painted:0.0} % without doubles ({100f * seen / nodes:0} % shown), {100f * placed / painted:0.0} % placed (worst {worst} points); rays {rays} with {glance} for doubles + {leaks} + {cover}");
            report($"large: {size} m measured in {pauses / ships} steps of at most {longest} rays is the same as at once ({same} of {ships})", same == ships && pauses > ships * 100 && longest < 500);
            report($"large: {size} m while it moves: hardly any doubles", hidden < painted * .12f && seen > nodes * .4f);
            report($"large: {size} m over 2.5 m blocks shows nothing where it does not belong ({placed} of {painted} points)", placed <= painted / 1000);
        }
    }

    private static SurfaceWrap<string> Lay(Hull hull, Vector3 at, Vector3 normal, float width, float height, float degrees, Vector3? right = null)
    {
        var wrap = Lay(hull.Cast, at, normal, width, height, degrees, right);
        wrap.Work(() => false);
        return wrap;
    }

    /// <summary>Only begun.</summary>
    private static SurfaceWrap<string> Lay(SurfaceRays<string> cast, Vector3 at, Vector3 normal, float width, float height, float degrees, Vector3? right = null)
    {
        Vector3 x = right ?? Vector3.Normalize(Vector3.Cross(normal, MathF.Abs(normal.Y) > .9f ? Vector3.UnitX : Vector3.UnitY));
        Vector3 y = Vector3.Cross(normal, x);
        (float sin, float cos) = MathF.SinCos(degrees * MathF.PI / 180f);
        return SurfaceWrap<string>.Begin(cast, at, normal, x * cos + y * sin, y * cos - x * sin, width, height);
    }

    /// <summary>As the plugin does it.</summary>
    private static CoverageMap<string> Cover(SurfaceWrap<string> wrap, float width, float height, bool atOnce = true)
    {
        var map = CoverageMap<string>.Begin((x, y) => wrap.At(new(x * width, y * height)) is var (b, f) && b != null ? (b, f) : default,
            wrap.Nodes().Select(n => (n.At.X / width, n.At.Y / height, n.Block!, n.Face)));
        if (atOnce)
            map.Work(() => false);
        return map;
    }

    private static IEnumerable<Vector2> Points(float width, float height)
    {
        for (int i = -20; i <= 20; i++)
            for (int j = -20; j <= 20; j++)
                yield return new(i / 20f * .489f * width, j / 20f * .489f * height);
    }

    /// <summary>
    /// The faces are the picture moved and turned; every point lies on a surface that can be seen; neighbours in the picture are neighbours on
    /// the hull unless a corner separates them; and no two points of the picture lie in the same place.
    /// </summary>
    private static bool Sound(Hull hull, SurfaceWrap<string> wrap, float width, float height, float slack = 0.005f)
    {
        foreach (WrapFace f in wrap.Faces)
            if (MathF.Abs(f.X.Length() - 1f) > 1e-4f || MathF.Abs(f.Y.Length() - 1f) > 1e-4f || Vector3.Distance(Vector3.Cross(f.X, f.Y), f.Normal) > 1e-3f)
                return Bad("a face is stretched or mirrored");
        var laid = new List<(Vector2 P, Vector3 At, int Face)>();
        foreach (Vector2 p in Points(width, height))
            if (wrap.At(p) is var (block, face) && block != null)
            {
                Vector3 at = wrap.Faces[face].At(p);
                if (wrap.Faces[face] is { Depth: > 0f and var depth } deep)
                {
                    // It shows on what is seen from its front, anywhere in its depth.
                    bool IsSeen(float x, float y)
                    {
                        var seen = hull.Cast(at + deep.X * x + deep.Y * y + deep.Normal * (depth + slack), -deep.Normal, (depth + slack) * 2f);
                        return seen.Count > 0 && seen.MinBy(h => h.Distance) is var first && Vector3.Dot(first.Normal, deep.Normal) > .4f && first.Block == block;
                    }
                    if (!IsSeen(0, 0) && !IsSeen(slack, 0) && !IsSeen(-slack, 0) && !IsSeen(0, slack) && !IsSeen(0, -slack) && !IsSeen(.007f, .011f))        // the last one: where it looks again at a seam
                        return Bad($"{p} on the deep face {deep.Normal} at {at}: nothing of {block} is seen there, but {string.Join(" ", hull.Cast(at + deep.Normal * (depth + slack), -deep.Normal, (depth + slack) * 2f).Select(h => $"{h.Block} {h.Distance - depth - slack:0.000} {Vector3.Dot(h.Normal, deep.Normal):0.00}"))}");
                }
                else if (!hull.Seen(at, wrap.Faces[face].Normal, slack))
                    return Bad($"{p} on face {face} {wrap.Faces[face].Normal} at {at} is inside the hull, draped {wrap.Draped}, above {hull.Cast(at + new Vector3(0,3,0), -Vector3.UnitY, 4).Aggregate("", (s, h) => s + h.Position + h.Normal + h.Block)}");
                laid.Add((p, at, face));
            }
        float step = MathF.Min(width, height) / 20f * .489f * 2f;
        foreach (var a in laid)
            foreach (var b in laid)
            {
                float flat = Vector2.Distance(a.P, b.P), real = Vector3.Distance(a.At, b.At);
                WrapFace on = wrap.Faces[a.Face];
                if (real > flat * (MathF.Max(on.Scale.X, on.Scale.Y) + MathF.Max(MathF.Abs(on.Shear.X), MathF.Abs(on.Shear.Y))) + .002f && a.Face == b.Face)
                    return Bad($"{a.P} and {b.P} are further apart than in the picture");
                // Two sheets may touch where a corner separates them, by one step of the search.
                if (a.Face != b.Face && Vector3.Dot(wrap.Faces[a.Face].Normal, wrap.Faces[b.Face].Normal) > .999f && real < step * .3f && flat > width / 4f + step * 3f)
                    return Bad($"{a.P} and {b.P} lie on top of each other");
            }
        return true;

        static bool Bad(string why) { Console.WriteLine($"       {why}"); return false; }
    }
}
