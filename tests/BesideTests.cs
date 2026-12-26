using System.Numerics;
using System.Text.Json;
using SE2DecalStudio;
using SE2DecalStudio.Content;

/// <summary>Blocks that come beside a decal later: a ship that it is placed onto, or something built there.</summary>
internal static class BesideTests
{
    public static void Run(Action<string, bool> report)
    {
        Boxes(report);
        Search(report);
        Lines(report);
        Ship(report);
        Coverage(report);
        Saved(report);
        Threads(report);
    }

    private static void Boxes(Action<string, bool> report)
    {
        // Straight on a wall whose surface is z = 0, 2 m x 1 m, from 0.1 m before it to 0.2 m behind.
        var box = BoxReach.Of([0, 0, .1f], [0, 0, 0, 1], [2, 1, .3f]);
        report("beside: a box goes into the surface", Vector3.Distance(box.Inward, -Vector3.UnitZ) < 1e-5f && box.Bounds is var (min, max) && MathF.Abs(min.Z + .2f) < 1e-5f && MathF.Abs(max.Z - .1f) < 1e-5f);
        report("... a block in it is found where it is", box.Reach(new(.5f, 0, 0), new(.75f, .25f, .25f)) is var (x1, y1, x2, y2) && Near(x1, .25f) && Near(x2, .375f) && Near(y1, 0) && Near(y2, .25f));
        report("... one that only touches it is not", box.Reach(new(1, 0, 0), new(1.25f, .25f, .25f)) == null && box.Reach(new(0, 0, .1f), new(.25f, .25f, .35f)) == null && box.Reach(new(0, 0, -.45f), new(.25f, .25f, -.2f)) == null);
        report("... nor one before, behind or beside it", box.Reach(new(0, 0, .2f), new(1, 1, 1)) == null && box.Reach(new(0, 0, -2), new(1, 1, -1)) == null && box.Reach(new(0, 2, 0), new(1, 3, .1f)) == null);
        report("... and one larger than all of it fills it", box.Reach(new(-9), new(9)) is (-.5f, -.5f, .5f, .5f));

        // Against many points, for boxes turned in any way: none that lies in both is missed.
        var random = new Random(3);
        bool all = true;
        int met = 0;
        for (int n = 0; n < 400; n++)
        {
            Quaternion turn = Quaternion.Normalize(new(R(), R(), R(), R()));
            var turned = BoxReach.Of([R(), R(), R()], [turn.X, turn.Y, turn.Z, turn.W], [1 + R() * .5f, 1 + R() * .5f, .3f]);
            Vector3 from = new Vector3(R(), R(), R()), to = from + new Vector3(.5f);
            var reach = turned.Reach(from, to);
            for (int i = 0; i < 60; i++)
            {
                Vector3 at = new Vector3((random.NextSingle() - .5f) * turned.Size.X, (random.NextSingle() - .5f) * turned.Size.Y, random.NextSingle() * turned.Size.Z) * .98f;
                Vector3 p = turned.Position + turned.Right * at.X + turned.Up * at.Y + turned.Inward * (at.Z + .002f);
                var (low, high) = turned.Bounds;
                all &= Within(p, low, high, .001f);
                if (!Within(p, from, to, -.002f))
                    continue;
                met++;
                (float u, float v) = (at.X / turned.Size.X, at.Y / turned.Size.Y);
                all &= reach is var (a, b, c, d) && u >= a - 1e-4f && u <= c + 1e-4f && v >= b - 1e-4f && v <= d + 1e-4f;
            }
        }
        report($"beside: 400 turned boxes, {met} points that lie in both: none is missed", all && met > 200);
        float R() => random.NextSingle() * 2f - 1f;
        static bool Near(float a, float b) => MathF.Abs(a - b) < 1e-5f;
        static bool Within(Vector3 p, Vector3 min, Vector3 max, float more) => p.X >= min.X - more && p.Y >= min.Y - more && p.Z >= min.Z - more && p.X <= max.X + more && p.Y <= max.Y + more && p.Z <= max.Z + more;
    }

    private static readonly (float, float, float, float)[] Everywhere = [(-.5f, -.5f, .5f, .5f)];

    private static OverlapSearch Find(int side, Func<float, float, bool> covered, IReadOnlyList<(float, float, float, float)>? where = null, Func<float, float, float, float, bool>? shows = null, Func<bool>? pause = null)
    {
        var search = new OverlapSearch(side, where ?? Everywhere, shows ?? ((_, _, _, _) => true), covered);
        while (!search.Work(pause ?? (() => false))) { }
        return search;
    }

    private static void Search(Action<string, bool> report)
    {
        report("beside: nothing there, nothing cut", Find(1024, (_, _) => false).Area == null);
        report("... all covered, all cut", Find(256, (_, _) => true).Area is { } all && Wrong(all, (_, _) => true, 0) == (0, 0));
        var shapes = new (string Name, Func<float, float, bool> On)[]
        {
            ("the floor along the lower edge", (_, y) => y < -.4013f), ("a slope", (x, y) => y < x * .37f - .2f), ("a block in the middle", (x, y) => MathF.Abs(x - .1f) < .0713f && MathF.Abs(y) < .0911f),
            ("a turned block", (x, y) => MathF.Abs(x + y) < .1f && MathF.Abs(x - y) < .1f), ("steps", (x, y) => y < MathF.Floor(x * 8f) / 16f), ("two that meet at a corner", (x, y) => x > .013f == y > .017f),
        };
        foreach (int side in new[] { 256, 1024 })
            foreach (var (name, on) in shapes)
            {
                OverlapSearch found = Find(side, on);
                // Missed: where it would show on the other block. More: where the decal's own part is lost.
                var (missed, more) = Wrong(found.Area!, on, 2f / side);
                report($"beside: {name}, {side} cells: found to two cells ({missed} of 40000 points missed, {more} too many, {found.Looks} looks)", missed == 0 && more == 0 && found.Looks < 9000);
            }
        OverlapSearch strip = Find(1024, (_, y) => y < -.45f, [(-.5f, -.5f, .5f, -.44f)]);
        report($"beside: only where a block can be is looked at: {strip.Looks} looks", strip.Looks < 1200 && Wrong(strip.Area!, (_, y) => y < -.45f, 2f / 1024) == (0, 0));
        report("... and only where the picture has something", Find(1024, (_, _) => true, null, (x1, _, _, _) => x1 >= 0f) is { Area: { } half } && half.At(.2f, 0) && !half.At(-.2f, 0));
        int calls = 0;
        OverlapSearch slow = Find(512, shapes[1].On, null, null, () => { calls++; return true; });
        report("... little by little it comes to the same", calls > 1000 && slow.Area!.SameAs(Find(512, shapes[1].On).Area!));

        // Points of a fine lattice that are wrong and not close to an edge.
        static (int Missed, int More) Wrong(ClearArea area, Func<float, float, bool> on, float near)
        {
            int missed = 0, more = 0;
            for (int i = 0; i < 40000; i++)
            {
                float x = (i % 200 + .5f) / 200f - .5f, y = (i / 200 + .5f) / 200f - .5f;
                bool wanted = on(x, y);
                if (area.At(x, y) == wanted || new[] { (near, 0f), (-near, 0f), (0f, near), (0f, -near), (near, near), (near, -near), (-near, near), (-near, -near) }.Any(d => on(x + d.Item1, y + d.Item2) != wanted))
                    continue;
                (missed, more) = wanted ? (missed + 1, more) : (missed, more + 1);
            }
            return (missed, more);
        }
    }

    /// <summary>What a single line through a box means: o the own block, x a new one, small where the line comes out.</summary>
    private static void Lines(Action<string, bool> report)
    {
        static Crossing In(float at, bool own, bool faint = false) => new(at, own, true, faint);
        static Crossing Out(float at, bool own, bool faint = false) => new(at, own, false, faint);
        void Is(string name, DepthSearch.Finding wanted, params Crossing[] line)
        {
            var found = DepthSearch.Judge([.. line.Reverse()], .46f, true).Found;
            report($"beside: {name}{(found == wanted ? "" : $" IS {found}")}", found == wanted);
        }
        var (nothing, other, both) = (DepthSearch.Finding.Nothing, DepthSearch.Finding.Other, DepthSearch.Finding.Both);
        Is("an empty line", nothing);
        Is("only the own block", nothing, In(.2f, true), Out(.4f, true));
        Is("only a new one, as seen from the front", other, In(.1f, false));
        Is("... or from behind", other, Out(.1f, false));
        Is("... but not where it is too steep to show anything", nothing, Out(.1f, false, true));
        Is("a new one that hides the own", other, In(.1f, false), Out(.3f, false), In(.2f, true));
        Is("... also if it begins before the box", other, In(-1f, false), Out(.3f, false), In(.2f, true));
        Is("... also if that begins where the next one ends", other, In(-1f, false), Out(-.2f, false), In(-.2f, false), Out(.3f, false), In(.2f, true));
        Is("... measured a little sooner", other, In(-1f, false), In(.0995f, false), Out(.1f, false), Out(.3f, false), In(.2f, true));
        Is("... but a new one before the box does not matter", nothing, In(-1f, false), Out(-.5f, false), In(.2f, true));
        Is("armour behind a thin wall that the game made one shape with it", nothing, In(.2f, true), Out(.4f, false));
        Is("... or ends right at it", other, In(.1f, false), Out(.2f, false), In(.2f, true));
        Is("a new one before it, with air between", both, Out(.1f, false), In(.2f, true));
        Is("... too close to tell them apart", other, Out(.19f, false), In(.2f, true));
        Is("... of several layers", both, Out(.05f, false), In(.05f, false), Out(.1f, false), In(.2f, true));
        Is("... too steep to show anything", nothing, Out(.1f, false, true), In(.2f, true));
        Is("a new one in the same plane beside or behind it", nothing, In(.2f, true), In(.2005f, false), Out(.4f, false), Out(.4f, true));
        Is("... also if it is measured a little before", nothing, In(.1995f, false), In(.2f, true), Out(.4f, false), Out(.4f, true));
        Is("a new one that lies against its back", nothing, In(.2f, true), Out(.25f, true), In(.25f, false));
        Is("... that is seen under it", both, In(.2f, true), Out(.25f, true), In(.35f, false));
        report("beside: a thin box has no slices: what is before the own block is cut there", DepthSearch.Judge([Out(.01f, false), In(.03f, true)], .06f, false).Found == other && DepthSearch.Judge([In(.03f, true), Out(.04f, true), In(.055f, false)], .06f, false).Found == nothing);
        report("beside: both boxes meet by at least two pixels", DepthSearch.Overlap(1024, 1536) == 3 && DepthSearch.Overlap(1024, 256) == 16 && DepthSearch.Overlap(256, 4096) == 2 && DepthSearch.Overlap(256, 8) == 16);
    }

    /// <summary>A block: everything behind all of its planes.</summary>
    private sealed record Solid(bool Own, params (Vector3 Normal, float Level)[] Planes)
    {
        public static Solid Box(bool own, Vector3 min, Vector3 max) => new(own, (Vector3.UnitX, max.X), (-Vector3.UnitX, -min.X), (Vector3.UnitY, max.Y), (-Vector3.UnitY, -min.Y), (Vector3.UnitZ, max.Z), (-Vector3.UnitZ, -min.Z));
        public bool Has(Vector3 p, float more = 0f) => Planes.All(q => Vector3.Dot(p, q.Normal) <= q.Level + more);

        /// <summary>Where a line comes in or goes out, as a ray from that side finds it.</summary>
        public IEnumerable<Crossing> On(Vector3 start, Vector3 way, float length)
        {
            float from = float.NegativeInfinity, to = float.PositiveInfinity, into = 0f, outOf = 0f;
            foreach (var (normal, level) in Planes)
            {
                float towards = Vector3.Dot(way, normal), above = Vector3.Dot(start, normal) - level;
                if (MathF.Abs(towards) < 1e-6f)
                {
                    if (above > 0f)
                        yield break;
                    continue;
                }
                float at = -above / towards;
                if (towards < 0f && at > from)
                    (from, into) = (at, -towards);
                if (towards > 0f && at < to)
                    (to, outOf) = (at, towards);
            }
            if (from >= to)
                yield break;
            if (from >= 0f && from <= length)
                yield return new(from, Own, true, into < .1f);
            if (to >= 0f && to <= length)
                yield return new(to, Own, false, outOf < .1f);
        }
    }

    /// <summary>A picture on a ship, and that ship placed onto another one. What the renderer then paints is worked out as its shader does: everything in the box, on both sides of a surface.</summary>
    private static void Ship(Action<string, bool> report)
    {
        float half = MathF.Sqrt(.5f);
        Vector3 right = Vector3.UnitX;
        // The deck of the other ship, y = 0, of blocks beside and below each other.
        Solid[] deck = [.. from x in Enumerable.Range(-3, 6) from z in Enumerable.Range(-4, 9) from y in new[] { 0, 1 } select Solid.Box(false, new(x, -.25f * (y + 1), z), new(x + 1, -.25f * y, z + 1))];

        // As in the test in the game: the lower side of the ship leans over, 45 degrees, and its lowest edge stands on the deck. The box reaches 0.23 m before it.
        Vector3 up = new(0, half, half), outward = new(0, -half, half);
        Solid[] hull = [new(true, (outward, 0f), (Vector3.UnitY, 1.4f), (-Vector3.UnitY, 0f), (-Vector3.UnitZ, 1f), (right, 1.8f), (-right, 1.8f))];
        Test("a picture under an overhang that stands on a deck", up * .9f, up, outward, hull, 1, (0f, 1.4f / half));
        Test("... with another part of the ship at a second depth", up * .9f, up, outward, [.. hull, new(true, (outward, .1f), (-outward, 0f), (up, 1.2f), (-up, 0f), (right, 1.8f), (-right, 0f))], 2, (0f, 1.4f / half));
        // The lower side is bent: the upper half leans over less, so that there is no single depth.
        Vector3 bent = Vector3.Normalize(outward + up * .15f);
        Test("... with a side that is bent, over many depths", up * .9f, up, outward, [new(true, (outward, 0f), (bent, Vector3.Dot(up * .1f, bent)), (Vector3.UnitY, 1.4f), (-Vector3.UnitY, 0f), (-Vector3.UnitZ, 1f), (right, 1.8f), (-right, 1.8f))], 1, (0f, 1.4f / half));
        // Steps in a wall that a deck reaches in front of: more depths than there are shallow boxes would be, if each took only one.
        Test("... with five steps", up * .9f, up, outward, [.. hull, .. Enumerable.Range(1, 5).Select(i => new Solid(true, (outward, .012f * i), (-outward, 0f), (up, 1.7f - i * .1f), (-up, -.1f), (right, 1.8f - i * .3f), (-right, 1.8f - i * .3f)))], 1, (0f, 1.4f / half));
        // The other way round: leaning back, so that only the end of the picture is on the deck.
        Vector3 back = new(0, half, -half), slope = new(0, half, half);
        Test("a picture on a slope that ends on a deck", back * .9f, back, slope, [new(true, (slope, 0f), (Vector3.UnitY, 1.4f), (-Vector3.UnitY, 0f), (-Vector3.UnitZ, 2f), (right, 1.8f), (-right, 1.8f))], 0, (0f, 1.4f / half));
        // On top of a thin wing, a hand above the deck.
        Test("a picture on a wing just above a deck", new(0, .15f, 0), -Vector3.UnitZ, Vector3.UnitY, [Solid.Box(true, new(-1.8f, .1f, -1), new(1.8f, .15f, 1))], 1, (-1f, 1f));
        // Standing on it, and beside a block of the same height: nothing to do.
        Test("a picture on a wall", new(0, .7f, 1), Vector3.UnitY, Vector3.UnitZ, [Solid.Box(true, new(-1.8f, 0, 0), new(1.8f, 1.4f, 1))], 0, (-.7f, .7f));

        void Test(string name, Vector3 aim, Vector3 up, Vector3 outward, Solid[] ship, int slices, (float From, float To) lies)
        {
            const float size = 4f, front = .23f, depth = .46f;
            var box = new BoxReach(aim + outward * front, Vector3.Cross(up, outward), up, new(size, size, depth));
            Solid[] all = [.. ship, .. deck];
            float middle = Vector3.Dot(aim, up);
            (float from, float to) = name.Contains("wing") || name.Contains("wall") ? lies : (lies.From - middle, lies.To - middle);
            // Made when nothing was beside the ship: beyond its edge the last block goes on, up to the end of a square of 1/8 of the picture.
            var map = new CoverageMap<string>((x, y) => MathF.Abs(x * size) < 1.8f && y * size > from - .2f && y * size < to ? ("hull", 0) : default, [(0f, 0f, "hull", 0)]);
            CutMap before = map.Cuts(0, true);
            int most = 0;
            var found = new DepthSearch(map.FineIn(0, size), Everywhere, map.Shown(0, true), depth, 3, DepthSearch.Overlap(map.FineIn(0, size), 400), (x, y) =>
            {
                var line = all.SelectMany(s => s.On(At(x, y) - box.Inward * DepthSearch.Lead, box.Inward, depth + DepthSearch.Lead)).Select(c => c with { At = c.At - DepthSearch.Lead }).ToList();
                most = Math.Max(most, line.Count);
                return DepthSearch.Judge(line, depth, true);
            });
            while (!found.Work(() => true)) { }
            map.SetOthers(0, found.Area, found.Gone);
            const int n = 400;
            var deep = map.Cuts(0, true).Texels(n, n, true);
            var parts = found.Slices.Select(s => (s, Cut: map.Cuts(0, true, s.Keep).Texels(n, n, true))).ToArray();
            var old = before.Texels(n, n, true);
            int was = 0, still = 0, own = 0, lost = 0, near = 0, step = 0;
            for (int i = 0; i < n * n; i++)
            {
                (float x, float y) = ((i % n + .5f) / n - .5f, .5f - (i / n + .5f) / n);
                Vector3 start = At(x, y);
                foreach (Solid solid in all)
                    foreach (Crossing c in solid.On(start, box.Inward, depth))
                    {
                        // Only what can be seen: there is air right before it.
                        Vector3 point = start + box.Inward * (c.At + (c.Front ? -.004f : .004f));
                        if (c.Faint || all.Any(s => s.Has(point)))
                            continue;
                        bool first = !old[i] && Shows(c.At, 0f, depth, .015f), now = !deep[i] && Shows(c.At, 0f, depth, .015f) || parts.Any(p => !p.Cut[i] && Shows(c.At, p.s.From, p.s.To, Slice.Fade));
                        if (!solid.Own)
                            (was, still) = (was + (first ? 1 : 0), still + (now ? 1 : 0));
                        else if (c.Front && first)
                        {
                            own++;
                            if (!now && point.Y > .035f && MathF.Abs(x) * size < 1.785f)     // not where the ship ends beside it
                            {
                                // Where the ship itself has a step, both shallow boxes keep clear of the other's part: one pixel at the most.
                                if (slices == 2 && MathF.Abs(x) * size < size / n)
                                    step++;
                                else
                                    lost++;
                            }
                            else if (!now)
                                near++;
                        }
                    }
            }
            float each = size * size / (n * n);
            report($"beside: {name}: {was * each:0.00} m² of it were on the deck, now {still * each:0.0000}; of {own * each:0.0} m² on the ship {lost} points are lost, {step} at a step, and {near * each:0.000} m² right at the deck ({string.Join(" ", found.Slices.Select(s => $"{s.From:0.000}..{s.To:0.000}"))} shallow, {found.Looks} looks, {found.Left} left)",
                still == 0 && lost == 0 && own > 5000 && found.Slices.Count >= Math.Min(slices, 1) && found.Slices.Count <= Math.Max(slices, 1) * 2 && (slices > 0 || found.Slices.Count == 0) && found.Left == 0 && near * each < .15f && was > 0 == (slices > 0 || name.Contains("slope")));
            if (slices > 0)
                report("... whoever points there still finds the decal", !map.IsCut(-.1f, (from + .12f) / size) && found.Area!.At(-.1f, (from + .12f) / size) || name.Contains("wing"));

            Vector3 At(float x, float y) => box.Position + box.Right * (x * size) + box.Up * (y * size);
            static bool Shows(float at, float from, float to, float fade) => MathF.Min(at - from, to - at) > fade * .1f;
        }
    }

    private static void Coverage(Action<string, bool> report)
    {
        CoverageMap<string> Map() => new((x, _) => (x < 0 ? "a" : "b", x < 0 ? 0 : 1), []);
        CoverageMap<string> map = Map();
        ClearArea area = Find(256, (x, _) => x < -.3f).Area!;
        report("beside: cut out of one surface", map.SetOthers(0, area, area) && map.OthersIn(0)?.Area == area && map.OthersIn(1) == null && map.HasOthersIn(0) && !map.HasOthersIn(1) && map.IsCut(-.4f, 0) && !map.IsCut(-.2f, 0) && map.Cuts(0, true).Texels(100, 100)[50 * 100 + 5]);
        report("... the same again changes nothing", !map.SetOthers(0, Find(256, (x, _) => x < -.3f).Area, area));
        report("... it is not saved and does not count as a screen", !map.HasClear && !map.HasClearIn(0) && map.SaveClear(2) == null && !map.HasCuts);
        report("... and gone again when the block is", map.SetOthers(0, null, null) && !map.SetOthers(0, null, null) && !map.HasOthersIn(0) && map.SameAs(Map()) && map.Cuts(0, true).Texels(100, 100).SequenceEqual(Map().Cuts(0, true).Texels(100, 100)));
        ClearArea wide = area.Widened(2), rest = area.Inverted();
        report("beside: a wider area and the rest of one", wide.At(-.295f, 0) && !wide.At(-.28f, 0) && wide.With(area).SameAs(wide) && !rest.At(-.31f, 0) && rest.At(-.29f, 0) && rest.With(area).SameAs(new ClearArea(256).Inverted()));
        report("... and where that is", rest.Rest() == (-.5f, -.5f, -.296875f, .5f) && area.Rest() == (-.296875f, -.5f, .5f, .5f) && area.With(rest).Rest() == default);
        report("... across words and corners as counted one by one", Enumerable.Range(0, 40).All(i => { var dot = new ClearArea(256); float x = (i * 6.5f + .5f) / 256f - .5f, y = (i * 6 + .5f) / 256f - .5f; dot.Add([new(x, y)]); ClearArea w = dot.Widened(2); return Enumerable.Range(-4, 9).All(dx => Enumerable.Range(-4, 9).All(dy => MathF.Abs(x + dx / 256f) >= .5f || MathF.Abs(y + dy / 256f) >= .5f || w.At(x + dx / 256f, y + dy / 256f) == (Math.Abs(dx) <= 2 && Math.Abs(dy) <= 2))); }));
        map.KeepClear(0, [new(-.1f, -.1f), new(-.05f, -.1f), new(-.05f, .1f)], 1f);
        string? lamp = map.SaveClear(1)![0];
        report("beside: together with a lamp both are cut", map.SetOthers(0, area, area) && map.IsCut(-.4f, 0) && map.IsCut(-.055f, 0) && !map.IsCut(-.2f, 0));
        report("... only the lamp is saved, and it stays", map.SaveClear(1)![0] == lamp && map.SetOthers(0, null, null) && map.IsCut(-.055f, 0) && !map.IsCut(-.4f, 0));
    }

    private static void Saved(Action<string, bool> report)
    {
        SavedDecal old = BlueprintTests.Decal(0);
        report("beside: files without it are as they were", old.Beside == null && old.IsUsable && !JsonSerializer.Serialize(old).Contains("Beside"));
        (Cell, Vector3, Vector3) Block(int x, int y, int z) => (new(x, y, z), new Vector3(x - .5f, y - .5f, z - .5f) * .25f, new Vector3(x + .5f, y + .5f, z + .5f) * .25f);
        var ship = new[] { Block(0, 0, 0), Block(1, 0, 0), Block(1, 1, 0), Block(1, 0, 1), Block(9, 9, 9), Block(1, 9, 0) };
        SavedDecal known = old.KnowBeside(ship);
        report("beside: what is in its box and carries nothing of it is found on its own ship", string.Join(" ", known.Beside!.Select(b => string.Join(",", b))) is "1,1,0 1,0,1" or "1,0,1" or "1,1,0");
        report("... it is the same decal", ReferenceEquals(known.Mark, old.Mark) && ReferenceEquals(known.Blocks, old.Blocks) && ReferenceEquals(known.KnowBeside([]), known));
        SavedDecal with = old with { Beside = [[5, 5, 5], [6, 5, 5]] };
        var moved = new Dictionary<Cell, Cell> { [new(0, 0, 0)] = new(10, 0, 0), [new(1, 0, 0)] = new(11, 0, 0), [new(5, 5, 5)] = new(15, 5, 5) };
        SavedDecal there = with.Moved(new Shift(Quaternion.Identity, new(2.5f, 0, 0)), moved)!;
        report("beside: it moves with the ship, without blocks that did not come along", there.Beside is [[15, 5, 5]]);
        SavedDecal again = JsonSerializer.Deserialize<SavedDecal>(JsonSerializer.Serialize(with))!;
        report("... and is saved", again.Beside is [[5, 5, 5], [6, 5, 5]] && again.IsUsable);
        report("... damaged ones are refused", !(old with { Beside = [[1, 2]] }).IsUsable && !(old with { Beside = [null!] }).IsUsable && !(old with { Beside = [.. Enumerable.Repeat(new[] { 1, 2, 3 }, SavedDecal.MaxBeside + 1)] }).IsUsable);
    }

    private static void Threads(Action<string, bool> report)
    {
        var times = new int[5000];
        Crew.For(times.Length, i => Interlocked.Increment(ref times[i]));
        report("crew: each number once", times.All(t => t == 1));
        var inner = new int[12];
        Crew.For(12, i => Crew.For(300, _ => Interlocked.Increment(ref inner[i])), 3);
        report("... also from within", inner.All(t => t == 300));
        int at = 0, most = 0;
        Crew.For(60, _ =>
        {
            int now = Interlocked.Increment(ref at);
            lock (inner) most = Math.Max(most, now);
            Thread.Sleep(2);
            Interlocked.Decrement(ref at);
        }, 3);
        report($"... no more at once than asked for ({most})", most is >= 1 and <= 3);
        bool thrown = false;
        try { Crew.For(100, i => { if (i == 37) throw new InvalidDataException("37"); }); }
        catch (AggregateException ex) { thrown = ex.InnerException is InvalidDataException; }
        report("... an error comes to whoever asked, and the next work is done", thrown && Task.WaitAll([.. Enumerable.Range(0, 20).Select(_ => Crew.Run(() => { var sum = new int[200]; Crew.For(200, i => sum[i] = i); return sum.Sum(); }))], 20000));

        // What the game seems to do: all the threads that .NET lends are busy.
        ThreadPool.GetMinThreads(out int threads, out _);
        using var free = new ManualResetEventSlim();
        for (int i = 0; i < threads * 4; i++)
            ThreadPool.QueueUserWorkItem(_ => free.Wait());
        var clock = System.Diagnostics.Stopwatch.StartNew();
        int together = 0, highest = 0;
        Crew.Run(() =>
        {
            Crew.For(Crew.Size * 4, _ =>
            {
                int now = Interlocked.Increment(ref together);
                lock (inner) highest = Math.Max(highest, now);
                Thread.Sleep(20);
                Interlocked.Decrement(ref together);
            });
            return 0;
        }).Wait();
        free.Set();
        report($"crew: works side by side also when no other thread is free ({highest} of {Crew.Size})", highest == Crew.Size && clock.ElapsedMilliseconds < 2000);
    }
}
