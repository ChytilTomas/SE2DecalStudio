using System.Numerics;
using SE2DecalStudio;

/// <summary>What the preview shows while the aim moves slowly: parts of the picture must not come and go.</summary>
internal static class SteadyTests
{
    private const float Reach = 0.03f;      // as the wrap reach of the settings

    public static void Run(Action<string, bool> report)
    {
        Slits(report);
        Frames(report);
        Ends(report);
        foreach (var (name, hull) in new[] { ("a door with panels", Door(.05f)), ("deep panels", Door(.08f)), ("trims", Door(.035f)), ("a corner", new Hull().Box("a", new(-3, -3, -1), new(.4f, 3, 0)).Box("b", new(.4f, -3, -1), new(3, 3, .25f))) })
            foreach (float size in new[] { .5f, 1f })
            {
                var (blinks, shown, boxes, missing) = Sweep(hull, size);
                report($"steady: {name}, {size:0.0} m: {blinks} blinks of {shown} seen, {boxes} times another number of surfaces, {missing:0.0} % bare at rest", blinks * 200 <= shown);
            }
    }

    /// <summary>The frame of a real door is a row of narrow slants, with lamps in grooves and a button panel beside it: there the first tests, on plain steps, saw nothing.</summary>
    private static void Frames(Action<string, bool> report)
    {
        Hull hull = FramedDoor();
        foreach (float size in new[] { .5f, 1f, 1.6f })
        {
            var (blinks, shown, boxes, missing) = Sweep(hull, size, -1.25f);
            report($"steady: a door frame with slants, {size:0.0} m: {blinks} blinks of {shown} seen, {boxes} times another number of surfaces, {missing:0.0} % bare", blinks * 100 <= shown && missing < 1f);
        }
        SurfaceHit<string> Aim(Hull on, float x, (Vector3, Vector3)? last = null) => on.Cast(new Vector3(x, .05f, 2f), -Vector3.UnitZ, 5f).MinBy(h => h.Distance) is var hit
            ? AimSlit.Over(new Vector3(x, .05f, 2f), -Vector3.UnitZ, hit, on.Cast, 5f, AimSlit.Radius(1f, 1f), last) ?? hit : default;
        (Vector3, Vector3)? before = null;
        report("aim: moved over a frame of narrow slants the picture does not tip over", Enumerable.Range(0, 60).All(i =>
        {
            SurfaceHit<string> hit = Aim(hull, -1.1f + i * .01f, before);
            before = (hit.Position, hit.Normal);
            return hit.Normal.Z > .99f;
        }));
        report("... on a slope of block size it does", Aim(new Hull().Add("slope", (new(-1, 0, 1), 0), (Vector3.UnitX, .25f), (-Vector3.UnitZ, 0), (Vector3.UnitY, 3), (-Vector3.UnitY, 3)).Box("floor", new(-3, -3, -1), new(3, 3, 0)), .12f).Normal.Z < .8f);
        report("... and a pole in front of a wall can still be aimed at", Aim(new Hull().Box("wall", new(-3, -3, -1), new(3, 3, 0)).Box("pole", new(-.02f, -3, .5f), new(.02f, 3, .54f)), 0f).Block == "pole");
    }

    /// <summary>Where a wall with details ends: the hull goes on behind the floor, and what is hidden there must not take the picture.</summary>
    private static void Ends(Action<string, bool> report)
    {
        const float floor = -.4f;
        Hull door = new Hull().Box("leaf", new(-.8f, -3, -1), new(.8f, 3, 0)).Box("frame", new(-3, -3, -1), new(-.8f, 3, .1f)).Box("frame", new(.8f, -3, -1), new(3, 3, .1f))
            .Box("panel", new(-.65f, -.3f, -.5f), new(-.05f, 1, .05f)).Box("panel", new(.05f, -.3f, -.5f), new(.65f, 1, .05f)).Box("floor", new(-3, -1.4f, -1.5f), new(3, floor, 3));
        foreach (float size in new[] { .6f, 1f, 2f })
            foreach (float x in new[] { .3f, -.5f, .9f })
            {
                float y = floor + size * .2f, front = door.Cast(new(x, y, 2), -Vector3.UnitZ, 5f).Min(h => 2f - h.Distance);
                SurfaceWrap<string> wrap = Lay(door, new(x, y, front), size);
                bool hidden = wrap.Nodes().Any(n => wrap.Faces[n.Face].Straight && y + n.At.Y < floor - .01f);
                int below = wrap.Nodes().Count(n => y + n.At.Y < floor - .03f), folded = wrap.Nodes().Count(n => wrap.Faces[n.Face].Normal.Y > .99f);
                report($"ends: the foot of a door, {size:0.0} m at {x:0.0}: {folded} points on the floor, {below} below its line", !hidden && wrap.Draped && folded == below && below >= wrap.NodeCount / 5);
            }

        // As in the game: the floor ends flush with the wall below the door, and armor has no sides between its blocks. Aimed at from every height, so that points lie right above and below the line.
        foreach (bool merged in new[] { false, true })
        {
            Hull foot = new Hull().Box("leaf", new(-.8f, floor, -1), new(.8f, 3, -.15f)).Box("rail", new(-.8f, floor, -1), new(.8f, floor + .07f, -.18f)).Box("panel", new(-.65f, floor + .1f, -.5f), new(.65f, 1, -.1f))
                .Box("frame", new(-3, floor, -1), new(-.8f, 3, .005f)).Box("frame", new(.8f, floor, -1), new(3, 3, .005f));
            foot = merged ? foot.Box("armor", new(-3, -3, -3), new(3, floor, 3)) : foot.Box("below", new(-3, -3, -3), new(3, floor, 0)).Box("floor", new(-3, floor - 1, 0), new(3, floor, 3));
            var aims = (from size in new[] { .7f, 1f, 1.6f } from x in new[] { .3f, -.5f, 1.4f } from step in Enumerable.Range(0, 60) select (Size: size, At: new Vector2(x, floor + .11f + step * .0037f * size))).ToArray();
            int folds = aims.Count(a =>
            {
                float front = foot.Cast(new(a.At, 2), -Vector3.UnitZ, 5f).Min(h => 2f - h.Distance);
                SurfaceWrap<string> wrap = Lay(foot, new(a.At, front), a.Size);
                int below = wrap.Nodes().Count(n => a.At.Y + n.At.Y < floor - .03f), folded = wrap.Nodes().Count(n => wrap.Faces[n.Face].Normal.Y > .99f);
                return !wrap.Nodes().Any(n => wrap.Faces[n.Face].Normal.Y < .9f && wrap.Faces[n.Face].At(n.At).Y < floor - .01f) && folded >= below && wrap.Covered >= wrap.NodeCount * .9f;
            });
            report($"ends: from the foot of a door onto {(merged ? "armor in one piece" : "a floor of its own")}: {folds} of {aims.Length} aims", folds >= aims.Length * .98f);
        }

        // On the door itself it stays on the door, with its frame. Only where most of the picture is on the wall is it folded as on any wall.
        Hull own = new Hull().Box("leaf", new(-.6f, floor, -1), new(.6f, 1.6f, -.1f)).Box("frame", new(-1.2f, floor, -1), new(-.6f, 2, 0)).Box("frame", new(.6f, floor, -1), new(1.2f, 2, 0)).Box("frame", new(-1.2f, 1.6f, -1), new(1.2f, 2, 0))
            .Box("sill", new(-1.2f, floor - .3f, -3), new(1.2f, floor, 1)).Box("wall", new(-9, floor, -1), new(-1.2f, 9, 0)).Box("wall", new(1.2f, floor, -1), new(9, 9, 0)).Box("wall", new(-1.2f, 2, -1), new(1.2f, 9, 0))
            .Box("floor", new(-9, floor - 1, -3), new(-1.2f, floor, 9)).Box("floor", new(1.2f, floor - 1, -3), new(9, floor, 9)).Box("floor", new(-1.2f, floor - 1, 1), new(1.2f, floor, 9));
        foreach (var (name, x, size, sill, stays) in new[] { ("on the leaf", .1f, 1f, false, true), ("half on its frame", .55f, 1f, false, true), ("small, on the leaf", 0f, .5f, false, true), ("on the wall beside it", 2.2f, 1f, false, false), ("on the frame only", 1f, .5f, false, false), ("a large one on the wall", 0f, 7f, false, false), ("with a step of its own", .1f, 1f, true, true) })
        {
            // The floor is another block; the step belongs to the door or is a floor too.
            string? BlockOf(string s) => s == "leaf" ? "frame" : null;
            SurfaceRays<string> cast = (from, way, length) => own.Cast(from, way, length).Select(h => h with { Block = h.Block == "sill" ? sill ? "frame" : "floor" : h.Block }).ToArray();
            var aim = new Vector3(x, floor + size * .2f, 0);
            aim.Z = cast(aim with { Z = 2 }, -Vector3.UnitZ, 5f).Min(h => 2f - h.Distance);
            SurfaceWrap<string> wrap = SurfaceWrap<string>.Measure(cast, aim, Vector3.UnitZ, Vector3.UnitX, Vector3.UnitY, size, size, BlockOf);
            int away = wrap.Nodes().Count(n => n.Block == "floor"), step = wrap.Nodes().Count(n => n.Block == "frame" && wrap.Faces[n.Face].Normal.Y > .9f), front = wrap.Nodes().Count(n => wrap.Faces[n.Face].Straight);
            // What a mask asks between the nodes must say the same.
            bool same = !stays || Enumerable.Range(0, 900).All(i => wrap.At(new Vector2(i % 30 / 29f - .5f, i / 30 / 29f - .5f) * size * .98f).Block != "floor");
            report($"moving: {name}: {front} points on the door or wall, {away} on the floor, {step} on its own step", same && front > wrap.NodeCount / 2 && (away == 0) == stays && (step > 0) == sill && wrap.Covered == wrap.Nodes().Count());
        }

        Hull room = new Hull().Box("wall", new(-9, -9, -1), new(9, 9, 0)).Box("panel", new(-1, -1.5f, 0), new(1, 1, .1f)).Box("left", new(-6, -9, -1), new(-4, 9, 9))
            .Box("floor", new(-9, -4, -1), new(9, -2, 9)).Box("box", new(-3.9f, -2, .02f), new(-2.4f, -.5f, 1.5f));
        SurfaceWrap<string> star = Lay(room, new(.2f, .4f, .1f), 10f);
        SurfaceHit<string>[] corner = [.. new[] { 1f, 0f, -1f }.Select(up => star.At(new(-4.4f, up - .4f)) is (_, >= 0 and var face) ? new SurfaceHit<string>(star.Faces[face].At(new(-4.4f, up - .4f)), star.Faces[face].Normal, 0f, "") : default)];
        report($"ends: a wall beside a corner goes on right at the corner, also behind a block that stands before it: {string.Join(", ", corner.Select(c => $"{c.Position.Z:0.00} m"))}",
            corner.All(c => c.Normal.X > .99f && MathF.Abs(c.Position.Z - .2f) < .12f));
        report("ends: the sides of that block stay free", star.Nodes().All(n => n.Block != "box" || star.Faces[n.Face].Normal.Z > .99f));
        report("ends: the floor before the wall is not left out", star.Nodes().Count(n => n.Block == "floor") > star.NodeCount / 5);

        static SurfaceWrap<string> Lay(Hull hull, Vector3 at, float size) => SurfaceWrap<string>.Measure(hull.Cast, at, Vector3.UnitZ, Vector3.UnitX, Vector3.UnitY, size, size);
    }

    private static Hull FramedDoor()
    {
        Hull hull = new Hull().Box("behind", new(-1, -3, -1.2f), new(1, 3, -.9f)).Box("left", new(-.75f, -3, -1), new(-.005f, 3, 0)).Box("right", new(.005f, -3, -1), new(.75f, 3, 0));
        foreach (int side in new[] { -1, 1 })
        {
            Vector3 outwards = Vector3.UnitX * side;
            void Slant(float x1, float x2, float top, Vector3 slant, float offset) =>
                hull.Add("frame", (outwards, x2), (-outwards, -x1), (Vector3.UnitZ, top), (-Vector3.UnitZ, 1), (Vector3.UnitY, 3), (-Vector3.UnitY, 3), (outwards * slant.X + Vector3.UnitZ * slant.Z, offset));
            // From the leaf outwards: a steep edge, a flat one, a groove with a lamp, a slant up to the wall.
            Slant(.70f, .74f, .04f, new(-1, 0, 1), -.69f);
            Slant(.74f, .77f, .06f, new(-.4f, 0, 1), -.256f);
            Slant(.77f, .79f, .03f, new(0, 0, 1), .03f);
            Slant(.79f, .87f, .13f, new(-1, 0, 1), -.74f);
            Slant(.87f, 3f, .13f, new(0, 0, 1), .13f);
        }
        return hull.Box("panel", new(-1.2f, -.1f, .1f), new(-1.1f, .1f, .17f));
    }

    private static void Slits(Action<string, bool> report)
    {
        Hull hull = Door(.05f);
        SurfaceHit<string>? Aim(float x, Vector3 way) => hull.Cast(new Vector3(x, .05f, 0) - way * 2f, way, 5f).MinBy(h => h.Distance) is var hit
            ? AimSlit.Over(new Vector3(x, .05f, 0) - way * 2f, way, hit, hull.Cast, 5f, .12f) : null;
        report("gap: between two leaves the aim stays on them", Aim(0f, -Vector3.UnitZ) is { Position.Z: > -1e-3f, Block: "left" or "right" });
        report("... also from the side", Aim(0f, Vector3.Normalize(new(.02f, .3f, -1))) is { Position.Z: > -1e-3f });
        report("... on a leaf nothing changes", Aim(-.7f, -Vector3.UnitZ) == null && Aim(.4f, -Vector3.UnitZ) == null);
        report("... nor beside a step or a handle", Aim(-.645f, -Vector3.UnitZ) == null && Aim(-.655f, -Vector3.UnitZ) == null && Aim(-.035f, -Vector3.UnitZ) == null);
        var wide = new Hull().Box("behind", new(-1, -1, -1), new(1, 1, -.5f)).Box("a", new(-1, -1, -1), new(-.03f, 1, 0)).Box("b", new(.03f, -1, -1), new(1, 1, 0));
        report("... and an opening of 6 cm can be aimed into", wide.Cast(new(0, 0, 1), -Vector3.UnitZ, 3f).MinBy(h => h.Distance) is var deep && AimSlit.Over(new(0, 0, 1), -Vector3.UnitZ, deep, wide.Cast, 3f, .02f) == null);
    }

    /// <summary>A frame, two leaves with a gap between, on each a raised panel, and a handle.</summary>
    private static Hull Door(float step) => new Hull()
        .Box("behind", new(-1, -3, -1.2f), new(1, 3, -.9f))
        .Box("frame", new(-3, -3, -1), new(-.8f, 3, .1f)).Box("frame", new(.8f, -3, -1), new(3, 3, .1f))
        .Box("left", new(-.8f, -3, -1), new(-.005f, 3, 0)).Box("right", new(.005f, -3, -1), new(.8f, 3, 0))
        .Box("left", new(-.65f, -1, -.5f), new(-.15f, 1, step)).Box("right", new(.15f, -1, -.5f), new(.65f, 1, step))
        .Box("left", new(-.1f, -.2f, -.5f), new(-.04f, .2f, step));

    /// <returns>How often a point of the hull lost its piece and got it back within a few steps; how many were seen.</returns>
    private static (int Blinks, int Shown, int Boxes, float Missing) Sweep(Hull hull, float size, float start = -.55f)
    {
        var points = hull.Surface(.037f).Where(p => MathF.Abs(p.At.X) < 1.6f && MathF.Abs(p.At.Y) < .6f && p.At.Z > -.02f && p.Normal.Z > .9f).ToArray();
        const int Steps = 60;
        var seen = new bool[Steps][];
        int boxes = 0, last = -1, bare = 0, inside = 0;
        (Vector3, Vector3)? before = null;
        for (int s = 0; s < Steps; s++)
        {
            Vector3 from = new(start + s * .012f, .05f + s * .003f, 1f);
            var hit = hull.Cast(from, -Vector3.UnitZ, 3f).MinBy(h => h.Distance);
            hit = AimSlit.Over(from, -Vector3.UnitZ, hit, hull.Cast, 3f, AimSlit.Radius(size, size), before) ?? hit;
            before = (hit.Position, hit.Normal);
            var wrap = SurfaceWrap<string>.Measure(hull.Cast, hit.Position, hit.Normal, Vector3.UnitX, Vector3.UnitY, size, size);
            bool[] doubles = wrap.LeaksAtAGlance();
            WrapFace[] shown = wrap.Faces.Where(f => f.Index == 0 || (f.Nodes > 0 && !doubles[f.Index])).ToArray();
            seen[s] = points.Select(p => shown.Any(f => On(f, p.At, p.Normal, size))).ToArray();
            boxes += last >= 0 && shown.Length != last ? 1 : 0;
            last = shown.Length;
            for (int i = 0; i < points.Length; i++)
                if (MathF.Abs(points[i].At.X - from.X) < size * .4f && MathF.Abs(points[i].At.Y - from.Y) < size * .4f)
                {
                    inside++;
                    bare += seen[s][i] ? 0 : 1;
                }
        }
        int blinks = 0, count = 0;
        for (int i = 0; i < points.Length; i++)
            for (int s = 1; s < Steps; s++)
            {
                count += seen[s][i] ? 1 : 0;
                if (seen[s][i] == seen[s - 1][i])
                    continue;
                for (int t = s + 1; t < Math.Min(s + 8, Steps); t++)
                    if (seen[t][i] == seen[s - 1][i])
                    {
                        blinks++;
                        break;
                    }
            }
        return (blinks, count, boxes, 100f * bare / Math.Max(inside, 1));
    }

    private static bool On(WrapFace face, Vector3 at, Vector3 normal, float size)
    {
        float height = face.Height(at);
        if (face.Depth > 0f)
            return Vector3.Dot(normal, face.Normal) > .44f && MathF.Abs(height) < face.Depth + Reach * .7f && MathF.Abs(face.Flat(at).X) < size / 2 && MathF.Abs(face.Flat(at).Y) < size / 2;
        Vector2 flat = face.Flat(at);
        return Vector3.Dot(normal, face.Normal) > .5f && height < face.High + Reach * .7f && height > face.Low - Reach * .7f && MathF.Abs(flat.X) < size / 2 && MathF.Abs(flat.Y) < size / 2;
    }
}
