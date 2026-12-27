using SE2DecalStudio;

// "dotnet run -c Release" runs everything; with names it runs only those groups: phases text pictures caching cleanup worker saving sizes library icons designs wrap wrap-large parts steady clear beside loading window window-library window-saved window-again window-recover files worlds ships recovery scan blueprints blueprint-files blueprint-attacks blueprint-slow blueprint-limits blueprint-recover moved
Console.OutputEncoding = System.Text.Encoding.UTF8;
int bad = 0;
void Report(string name, bool ok) { if (!ok) bad++; Console.WriteLine($"{(ok ? "ok  " : "FAIL")} {name}"); }

// Measuring, not checking: see PictureBench.cs. Only when asked for.
if (args is [var bench, ..] && bench.StartsWith("bench-"))
{
    if (bench == "bench-pictures") PictureBench.Pictures(args[1..]);
    else if (bench == "bench-wrapped") PictureBench.Wrapped();
    else if (bench == "bench-text") PictureBench.Text();
    else if (bench == "bench-maps") MapBench.Run();
    else if (bench == "bench-sample") PictureBench.Sample(args[1]);
    else if (bench == "bench-compare") PictureBench.Compare(args[1]);
    else if (bench == "bench-cut") CutBench.Run();
    else if (bench == "bench-sharpen") CutBench.Sharpen(args[1], args[2], args.Length > 3 ? int.Parse(args[3]) : 0);
    else if (bench == "bench-ahead") LoadingTests.Measure(args[1]);
    else if (bench == "bench-bc7") PictureBench.Compression(args[1]);
    return 0;
}

string temp = Directory.CreateTempSubdirectory("decal-tests-").FullName;
try
{
    foreach (var (group, run) in new (string, Action)[]
    {
        ("cleanup", () => ContentTests.Cleanup(Report)), ("text", () => ContentTests.Text(Report)), ("pictures", () => ContentTests.Pictures(Report, temp)),
        ("caching", () => ContentTests.Caching(Report, temp)), ("worker", () => ContentTests.Worker(Report)), ("saving", () => ContentTests.Saving(Report)),
        ("sizes", () => ContentTests.Sizes(Report)), ("library", () => ContentTests.Library(Report, temp)), ("icons", () => ContentTests.Icons(Report)), ("designs", () => ContentTests.Designs(Report, temp)),
        ("wrap", () => WrapTests.Run(Report)),
        ("wrap-large", () => WrapTests.Large(Report)),
        ("parts", () => PartTests.Run(Report)),
        ("steady", () => SteadyTests.Run(Report)),
        ("clear", () => ClearTests.Run(Report)), ("beside", () => BesideTests.Run(Report)), ("loading", () => LoadingTests.Run(Report)),
        ("window", () => WindowTests.Run(Report, temp, args.FirstOrDefault(a => a.StartsWith("draw="))?[5..], 0)),
        ("window-library", () => WindowTests.Run(Report, temp, args.FirstOrDefault(a => a.StartsWith("draw="))?[5..], 1)),
        ("window-saved", () => WindowTests.Run(Report, temp, args.FirstOrDefault(a => a.StartsWith("draw="))?[5..], 2)),
        ("window-again", () => WindowTests.Run(Report, temp, args.FirstOrDefault(a => a.StartsWith("draw="))?[5..], 3)),
        ("window-recover", () => WindowTests.Run(Report, temp, args.FirstOrDefault(a => a.StartsWith("draw="))?[5..], 4)),
        ("files", () => SafetyTests.Files(Report)), ("worlds", () => SafetyTests.Worlds(Report)), ("ships", () => SafetyTests.Ships(Report)),
        ("recovery", () => SafetyTests.Recovery(Report, temp)), ("scan", () => SafetyTests.Scan(Report, temp)),
        ("blueprints", () => BlueprintTests.Ships(Report)), ("blueprint-files", () => BlueprintTests.Files(Report)), ("blueprint-attacks", () => BlueprintTests.Attacks(Report)), ("blueprint-slow", () => BlueprintTests.Slow(Report)),
        ("blueprint-recover", () => BlueprintRecoverTests.Run(Report, temp)),
        ("blueprint-limits", () => BlueprintTests.Limits(Report)),
        ("pieces", () => PieceTests.Pieces(Report)), ("originals", () => PieceTests.Originals(Report, temp)), ("textures", () => PieceTests.Textures(Report)),
        ("memory", () => MemoryTests.Run(Report)), ("stress", () => StressTests.Run(Report)), ("stress-large", () => StressTests.Large(Report)),
        ("moved", () => MovedTests.Run(Report)), ("near", () => NearTests.Run(Report)),
        ("holograms", () => HologramTests.Run(Report)),
    })
        if (args.Length == 0 || args.Contains(group)) run();
}
finally { Directory.Delete(temp, true); }
if (args.Length > 0 && !args.Contains("phases")) return Finish();
int Finish() { Console.WriteLine(bad == 0 ? "ALL OK" : $"{bad} FAILED"); return bad; }

// ---- SurfaceFit: height range and which surface is followed
void T(string name, float reach, Func<float,float,float[]> f, float lo, float hi, int? n = null) {
  var r = SurfaceFit.Measure(1, 1, reach, (x, y) => f(x, y));
  bool ok = MathF.Abs(r.Low-lo)<0.011f && MathF.Abs(r.High-hi)<0.011f && (n==null || n==r.Followed);
  if (!ok) bad++;
  Console.WriteLine($"{(ok?"ok  ":"FAIL")} {name}: {r.Low:0.000}..{r.High:0.000} n={r.Followed} expected {lo:0.000}..{hi:0.000} n={n}");
}
float Cyl(float x, float r) => MathF.Sqrt(MathF.Max(0, r*r-x*x)) - r;
T("flat", .5f, (x,y)=>[0f], 0, 0, 81);
T("flat, unordered back face behind", .5f, (x,y)=>[-.25f, 0f], 0, 0, 81);
T("cylinder r=1", .5f, (x,y)=>[Cyl(x,1)], Cyl(.5f,1), 0, 81);
T("cylinder r=0.625", .5f, (x,y)=>[Cyl(x,.625f)], Cyl(.5f,.625f), 0, 81);
T("cylinder r=0.4, wall touching its edge (5 cm): followed", .5f, (x,y)=>MathF.Abs(x)<.4f?[Cyl(x,.4f),-.45f]:[-.45f], -.45f, 0, 81);
T("cylinder r=0.25, wall 0.23 behind its edge: wall ignored", .5f, (x,y)=>MathF.Abs(x)<.25f?[Cyl(x,.25f),-.48f]:[-.48f], Cyl(.125f,.25f), 0, 27);
T("pipe 0.4 in front over part of it: pipe ignored", .5f, (x,y)=>x>.2f&&x<.3f?[.4f,0f]:[0f], 0, 0, 81);
T("panel ends, nothing behind", .5f, (x,y)=>x<.2f?[0f]:[], 0, 0, 54);
T("45 degree slope away", .5f, (x,y)=>[x>0?-x:0f], -.5f, 0, 81);
T("step down 0.4 = edge, not followed", .5f, (x,y)=>[x>.2f?-.4f:0f], 0, 0, 54);
T("small 0.1 step is followed", .5f, (x,y)=>[x>.2f?-.1f:0f], -.1f, 0, 81);
T("aimed below ridge", .5f, (x,y)=>[x>0?x:0f], 0, .5f, 81);

// ---- DecalLedger: fixed cases
{
    var w = new World();
    var (g, a, b, c) = (w.Grid(3), 0, 1, 2);
    int d1 = w.Place(g, a), d2 = w.Place(g, a, b);
    w.RemoveBlock(g, w.Blocks[g][a]);
    Report("block removed: its own decal goes, one that spans another block stays", !w.Alive(d1) && w.Alive(d2));
    w.RemoveBlock(g, w.Blocks[g].Last());
    Report("removing an uncovered block changes nothing", w.Alive(d2) && w.Ledger.Count == 1);
    w.RemoveBlock(g, w.Blocks[g][0]);
    Report("last covered block removed: the spanning decal goes", !w.Alive(d2) && w.Clean);
}
{
    var w = new World();
    var (g, other) = (w.Grid(4), w.Grid(2));
    w.Place(g, 0); w.Place(g, 1, 2); int keep = w.Place(other, 0);
    w.DeleteGrid(g);
    Report("grid deleted: all its decals go before its render root, others stay", w.Alive(keep) && w.Ledger.Count == 1);
    w.Ledger.Clear();
    Report("clear leaves nothing alive or watched", w.Clean);
    w.Ledger.Clear();
    Report("second clear does nothing", w.Clean);
}
{
    var w = new World();
    var g = w.Grid(1);
    int d = w.Place(g);
    w.RemoveBlock(g, w.Blocks[g][0]);
    Report("decal with unknown block survives block removal, goes with the grid", w.Alive(d));
    w.DeleteGrid(g);
    Report("... and is gone with it", w.Clean);
}
{
    var w = new World();
    var g = w.Grid(2);
    for (int i = 0; i < 10_000; i++) { w.Place(g, 0, 1); w.Ledger.RemoveFirst(_ => true, out _); }
    Report("10,000 x place and remove: none left, none watched", w.Clean && w.Ledger.Created == 10_000);
}

{
    var w = new World();
    var g = w.Grid(3);
    int one = w.Place(g, 0), two = w.Place(g, 0, 1);
    var (gone, kept) = w.Ledger.OwnerRemoved(w.Blocks[g][0]);
    Report("removal reports which decals went and which only lost a part", gone.SequenceEqual([one]) && kept.SequenceEqual([two]));
}

// ---- CoverageMap: which part of the decal is cut when a block goes
{
    // 3 x 3 blocks of 0.5 m under a 1 m decal, off centre, as in the reported case; a second layer lies behind.
    var front = new object[3, 3]; var behind = new object();
    for (int i = 0; i < 9; i++) front[i / 3, i % 3] = $"block {i}";
    int Line(float v) => v < -.3f ? 0 : v < .2f ? 1 : 2;
    var map = new CoverageMap<object>((x, y) => front[Line(y), Line(x)]);
    Report($"3 x 3 blocks: all nine found, {map.Samples} rays", map.Blocks.Count == 9 && map.Samples < 3000);
    Report("nothing is cut before a block goes", !map.HasCuts && !map.CutTexels(512, 512).Contains(true));
    Report("a block the decal is not on changes nothing", !map.Remove(behind) && !map.HasCuts);
    Report("the same block counts once", map.Remove(front[2, 0]) && !map.Remove(front[2, 0]));
    bool[] cut = map.CutTexels(512, 512);
    int wrong = 0;
    for (int row = 0; row < 512; row++)
        for (int col = 0; col < 512; col++)
        {
            float x = (col + .5f) / 512 - .5f, y = .5f - (row + .5f) / 512;
            if (MathF.Abs(x + .3f) < .009f || MathF.Abs(y - .2f) < .009f) continue;     // within one cell of the edge
            if (cut[row * 512 + col] != (x < -.3f && y > .2f)) wrong++;
        }
    Report($"upper left block gone: exactly its part is cut, at the texture's top left ({wrong} texels wrong)", wrong == 0 && cut[0] && !cut[511] && !cut[511 * 512]);
    for (int i = 0; i < 9; i++) map.Remove(front[i / 3, i % 3]);
    Report("all blocks gone: nothing of the decal is left", !map.CutTexels(512, 512).Contains(false));
}
{
    object a = "a", b = "b";
    // A sloped seam between two blocks, with a gap that rays slip through, and a hole in one block.
    var map = new CoverageMap<object>((x, y) => MathF.Abs(x - y * .5f) < .004f ? null
        : MathF.Abs(x + .3f) < .05f && MathF.Abs(y) < .05f ? null : x < y * .5f ? a : b);
    map.Remove(a);
    bool[] cut = map.CutTexels(256, 256);
    int wrong = 0;
    for (int row = 0; row < 256; row++)
        for (int col = 0; col < 256; col++)
        {
            float x = (col + .5f) / 256 - .5f, y = .5f - (row + .5f) / 256;
            if (MathF.Abs(x - y * .5f) > .02f && cut[row * 256 + col] != (x < y * .5f)) wrong++;
        }
    Report($"sloped seam with a gap and a hole: cut along the seam ({wrong} texels wrong)", wrong == 0);
    map.Remove(b);
    Report("... and the gap goes with them, no thin line stays", !map.CutTexels(256, 256).Contains(false));
}
{
    var map = new CoverageMap<object>((_, _) => "only");
    Report("one block: the 81 coarse rays are enough", map.Samples == 81 && map.Blocks.Count == 1);
    Report("no block at all: no blocks, nothing cut", new CoverageMap<object>((_, _) => null) is { HasCuts: false, Blocks.Count: 0 });
}

// ---- PreviewAdjust: size and rotation
bool Near(float a, float b, float e = 1e-3f) => MathF.Abs(a - b) <= e;
{
    var p = new PreviewAdjust();
    p.Start(2f, .5f);
    int before = p.Version;
    p.Scale(3);
    Report("scaling keeps the shape and reports a change", Near(p.Width / p.Height, 4f) && Near(p.Width, 2f * 1.331f) && p.Version != before);
    p.Scale(200);
    Report("growing stops when the longer side is full, same shape", Near(p.Width, 10f) && Near(p.Width / p.Height, 4f));
    p.Scale(-500);
    Report("shrinking stops when the shorter side is smallest, same shape", Near(p.Height, .1f) && Near(p.Width / p.Height, 4f));
    p.Reset();
    float h = p.Height;
    p.Stretch(2);
    Report("width only leaves the height alone", p.Height == h && Near(p.Width, 2f * 1.21f));
    p.Rotate(-15f);
    Report("turning below 0 wraps to 345", Near(p.Rotation, 345f));
    for (int i = 0; i < 24; i++) p.Rotate(15f);
    Report("24 x 15 degrees comes back", Near(p.Rotation, 345f, .01f));
    p.Start(2f, .5f);
    Report("starting again keeps the size and is upright", p.Rotation == 0f && Near(p.Width, 2f * 1.21f) && p.Height == h);
    p.Start(1f, 1f);
    Report("a new size in the settings file takes over", p is { Width: 1f, Height: 1f, Rotation: 0f });
    p.Start(40f, 20f);
    p.Scale(1);
    bool notLarger = p.Width == 40f;
    p.Scale(-1);
    Report("a larger size from the settings file only shrinks", notLarger && p.Width < 40f && Near(p.Width / p.Height, 2f));

    var r = new Random(1);
    string? wrong = null;
    p.Start(1.5f, 1f);
    for (int i = 0; i < 100_000 && wrong == null; i++)
    {
        float shape = p.Width / p.Height;
        switch (r.Next(4))
        {
            case 0: p.Scale(r.Next(-5, 6)); if (!Near(p.Width / p.Height, shape, shape * 1e-3f)) wrong = "scaling changed the shape"; break;
            case 1: p.Stretch(r.Next(-5, 6)); break;
            case 2: p.Rotate(r.Next(-400, 400) * .7f); break;
            case 3 when r.Next(50) == 0: p.Reset(); break;
        }
        if (!(p.Width is >= .0999f and <= 10.001f && p.Height is >= .0999f and <= 10.001f && p.Rotation is >= 0f and < 360f))
            wrong = $"out of range: {p.Width} x {p.Height}, {p.Rotation}";
    }
    Report($"100,000 random steps: {wrong ?? "always in range, shape kept"}", wrong == null);
}

// ---- Arrow keys: direction and key repeat
{
    Report("facing the surface: right is right, up is up", PreviewAdjust.ScreenAxes(1, 0, 0, 1) == ((1, 0), (0, 1)));
    Report("upside down: both reversed", PreviewAdjust.ScreenAxes(-1, 0, 0, -1) == ((-1, 0), (0, -1)));
    Report("camera on its side: axes swapped", PreviewAdjust.ScreenAxes(0, 1, -1, 0) == ((0, 1), (-1, 0)));
    Report("steep view of a floor still gives two different axes", PreviewAdjust.ScreenAxes(.7f, .7f, -.05f, .1f) == ((1, 0), (0, 1)));
    bool ok = true;
    for (int i = 0; i < 3600 && ok; i++)
    {
        float a = i * MathF.PI / 1800f;
        var (right, up) = PreviewAdjust.ScreenAxes(MathF.Cos(a), MathF.Sin(a), -MathF.Sin(a), MathF.Cos(a));
        ok = right.X * up.X + right.Y * up.Y == 0 && right.X * MathF.Cos(a) + right.Y * MathF.Sin(a) > .7f && -up.X * MathF.Sin(a) + up.Y * MathF.Cos(a) > .7f;
    }
    Report("any camera roll: both within 45 degrees of what the player sees", ok);

    var key = new KeyRepeat();
    int tap = 0, held = 0;
    for (int i = 0; i < 10; i++) if (key.Step(i < 5, i / 60.0)) tap++;
    for (int i = 0; i < 60; i++) if (key.Step(true, 1 + i / 60.0)) held++;
    Report($"a tap moves once, a second of holding {held} times", tap == 1 && held is >= 9 and <= 12);
}

// ---- DecalUp: upright for the engineer
{
    System.Numerics.Vector3 V(float x, float y, float z) => System.Numerics.Vector3.Normalize(new(x, y, z));
    var (forward, up, right) = (V(0, 0, -1), V(0, 1, 0), V(1, 0, 0));
    bool Is(System.Numerics.Vector3 a, System.Numerics.Vector3 b) => (a - b).Length() < 1e-3f;
    Report("wall in front and walls at the side: the engineer's up",
        Is(DecalUp.For(forward, up, -forward), up) && Is(DecalUp.For(forward, up, right), up) && Is(DecalUp.For(forward, up, -right), up) && Is(DecalUp.For(forward, up, V(.5f, 0, 1)), up));
    Report("floor: forward, ceiling: backward", Is(DecalUp.For(forward, up, up), forward) && Is(DecalUp.For(forward, up, -up), -forward));
    Report("slope going up ahead, and one going down ahead", Is(DecalUp.For(forward, up, V(0, 1, 1)), V(0, 1, -1)) && Is(DecalUp.For(forward, up, V(0, 1, -1)), V(0, -1, -1)));

    var r = new Random(2);
    System.Numerics.Vector3 Any() => V((float)r.NextDouble() - .5f, (float)r.NextDouble() - .5f, (float)r.NextDouble() - .5f);
    bool ok = true;
    for (int i = 0; i < 100_000 && ok; i++)
    {
        // Any engineer, any surface that faces them at least a little, then a slightly different surface.
        var f = Any(); var u = System.Numerics.Vector3.Normalize(System.Numerics.Vector3.Cross(System.Numerics.Vector3.Cross(f, Any()), f));
        var n = Any();
        if (System.Numerics.Vector3.Dot(n, f) > .8f) continue;
        var a = DecalUp.For(f, u, n); var b = DecalUp.For(f, u, System.Numerics.Vector3.Normalize(n + Any() * .001f));
        ok = MathF.Abs(a.Length() - 1f) < 1e-3f && MathF.Abs(System.Numerics.Vector3.Dot(a, n)) < 1e-3f && (a - b).Length() < .02f;
    }
    Report("any surface: along it, and never jumps", ok);
    var gridForward = V(0, 0, -1);
    Report("surface aligned: grid up on walls, grid forward on floor, roof and 45 degree slope",
        Is(DecalUp.OfGrid(right), up) && Is(DecalUp.OfGrid(V(1, 0, 1)), up) && Is(DecalUp.OfGrid(up), gridForward) && Is(DecalUp.OfGrid(-up), gridForward) && Is(DecalUp.OfGrid(V(1, 1, 0)), gridForward));
    Report("... from a wall over the edge onto a slope: no quarter turn, still in line",
        Is(DecalUp.OfGridNear(V(1, 1, 0), DecalUp.Tilt(up, right, V(1, 1, 0))), V(-1, 1, 0)));
    bool inLine = true;
    for (int i = 0; i < 100_000 && inLine; i++)
    {
        var n = Any(); var before = System.Numerics.Vector3.Normalize(System.Numerics.Vector3.Cross(n, Any()));
        var after = DecalUp.OfGridNear(n, before); var g = DecalUp.OfGrid(n);
        float along = MathF.Abs(System.Numerics.Vector3.Dot(after, g));
        inLine = System.Numerics.Vector3.Dot(after, before) > .7f && (along < 2e-3f || along > .999f) && MathF.Abs(System.Numerics.Vector3.Dot(after, n)) < 1e-3f;
    }
    Report("... any surface: in line with the grid, never more than 45 degrees away", inLine);
    // Whatever the view and however the body is turned below it: no visible surface makes the picture jump.
    bool steady = true;
    for (int i = 0; i < 200_000 && steady; i++)
    {
        float yaw = (float)r.NextDouble() * 6.28f, pitch = ((float)r.NextDouble() - .5f) * 3.1f;
        var ahead = V(MathF.Sin(yaw), 0, -MathF.Cos(yaw));
        var look = System.Numerics.Vector3.Normalize(ahead * MathF.Cos(pitch) + up * MathF.Sin(pitch));
        var n = Any();
        if (System.Numerics.Vector3.Dot(n, look) > -.15f) continue;     // faces away or is seen edge-on
        var h = DecalUp.Heading(up, System.Numerics.Vector3.Cross(ahead, up), forward);
        var a = DecalUp.For(h, up, n); var b = DecalUp.For(h, up, System.Numerics.Vector3.Normalize(n + Any() * .001f));
        steady = Is(h, ahead) && (a - b).Length() < .03f;
    }
    Report("looking anywhere, also behind the seat: no visible surface makes it jump", steady);
    {
        // A wrapped decal whose middle goes over the edge between a wall and the roof or floor, for someone who looks at it from any side.
        var roof = up; float worst = 1f, jumped = 1f; bool uprightAgain = true, neverDown = true;
        for (int degrees = -78; degrees <= 78; degrees++)
        {
            float yaw = degrees * MathF.PI / 180f;
            var wall = right; var ahead = V(-MathF.Cos(yaw), 0, MathF.Sin(yaw));        // 0: straight at the wall
            var onWall = DecalUp.OfGridNear(wall, DecalUp.For(ahead, up, wall));
            var over = DecalUp.Tilt(onWall, wall, roof);
            var onRoof = DecalUp.OverEdge(roof, DecalUp.For(ahead, up, roof), over, out _);
            worst = MathF.Min(worst, System.Numerics.Vector3.Dot(onRoof, over));
            jumped = MathF.Min(jumped, System.Numerics.Vector3.Dot(DecalUp.OfGridNear(roof, DecalUp.For(ahead, up, roof), over), over));
            var back = DecalUp.OverEdge(wall, DecalUp.For(ahead, up, wall), DecalUp.Tilt(onRoof, roof, wall), out bool done);
            worst = MathF.Min(worst, System.Numerics.Vector3.Dot(back, onWall));
            uprightAgain &= done;
        }
        Report($"wrapped over an edge and back: it keeps its direction ({worst:0.000}; before {jumped:0.000})", worst > .9999f && jumped < .1f && uprightAgain);
        // Over the roof to the other side of the ship, turning round on the way: never upside down there.
        var now = -V(1, 0, 0); bool carried = true;
        for (int degrees = 0; degrees <= 180; degrees += 2)
        {
            float yaw = degrees * MathF.PI / 180f; var ahead = V(-MathF.Cos(yaw), 0, MathF.Sin(yaw)); var upright = DecalUp.For(ahead, up, roof);
            if (carried) { now = DecalUp.OverEdge(roof, upright, now, out bool done); carried = !done; }
            else now = DecalUp.OfGridNear(roof, upright, now);
            neverDown &= System.Numerics.Vector3.Dot(now, upright) > .16f;
        }
        var other = DecalUp.OverEdge(-right, up, DecalUp.Tilt(now, roof, -right), out _);
        Report("... over the roof to the other side: upright there", neverDown && Is(other, up));
        // A corner slope between them faces three ways.
        var corner = System.Numerics.Vector3.Normalize(V(1, 1, 1)); var tilted = DecalUp.Tilt(up, right, corner);
        Report("... onto a corner slope: as it came, and in line again behind it", Is(DecalUp.OverEdge(corner, DecalUp.For(-right, up, corner), tilted, out _), tilted)
            && Is(DecalUp.OverEdge(right, up, DecalUp.Tilt(tilted, corner, right), out _), up));
    }
    Report("over a 90 degree edge and back: the same direction", Is(DecalUp.Tilt(DecalUp.Tilt(up, right, up), up, right), up));
}

// ---- PreviewInput: what the game must not get in decal mode (its real key bindings)
{
    HashSet<string> captured = ["LMB", "RMB", "MMB", "Wheel", "Esc", "Left"], modifiers = ["Ctrl", "Alt"];
    HashSet<string> withCtrl = ["Z", "Y"];
    bool Kept(params string[] inputs) => PreviewInput.KeepFromGame<string>(inputs, captured, modifiers, withCtrl, inputs.Contains("Ctrl"));
    Report("mouse, wheel, Ctrl and Alt alone are kept from the game",
        Kept("LMB") && Kept("Wheel") && Kept("Esc") && Kept("Ctrl") && Kept("Alt"));
    Report("sprinting (Shift) and the paint gun's wheel (R) stay with the game, Shift+wheel does not", !Kept("Shift") && !Kept("R") && Kept("Wheel", "Shift"));
    Report("... also a wheel or click with modifiers, such as copying", Kept("RMB", "Shift") && Kept("Wheel", "Ctrl") && Kept("Wheel", "Ctrl", "Shift") && Kept("RMB", "Alt") && Kept("Left", "Shift"));
    Report("undo and redo are the preview's own, Z and Y without Ctrl are not", Kept("Z", "Ctrl") && Kept("Y", "Ctrl") && !Kept("Z") && !Kept("Y", "Shift") && PreviewInput.KeepFromGame<string>(["Z"], captured, modifiers, withCtrl, true));
    Report("cut, save, exit, walking stay with the game",
        !Kept("X", "Ctrl") && !Kept("F5", "Shift") && !Kept("F4", "Alt") && !Kept("Shift", "G") && !Kept("W") && !Kept());
}

// ---- A placed decal that is picked up: its rotation, content and size
{
    var random = new Random(7);
    float worst = 0f;
    for (int i = 0; i < 500; i++)
    {
        System.Numerics.Vector3 V() => System.Numerics.Vector3.Normalize(new((float)random.NextDouble() - .5f, (float)random.NextDouble() - .5f, (float)random.NextDouble() - .5f));
        System.Numerics.Vector3 normal = V(), up = System.Numerics.Vector3.Normalize(System.Numerics.Vector3.Cross(normal, V()));
        float turn = (float)random.NextDouble() * 360f;
        // Like the game's DecalPlacementParameters.GetTransform: around the direction into the surface.
        System.Numerics.Vector3 top = System.Numerics.Vector3.Transform(up, System.Numerics.Quaternion.CreateFromAxisAngle(-normal, turn * MathF.PI / 180f));
        float off = MathF.Abs(DecalUp.Turned(up, normal, top) - turn);
        worst = MathF.Max(worst, MathF.Min(off, 360f - off));
    }
    Report($"picked up: the same rotation again (worst {worst:0.000} deg)", worst < 0.06f);
    Report("picked up: clockwise as seen from outside, whole degrees stay whole", DecalUp.Turned(System.Numerics.Vector3.UnitY, System.Numerics.Vector3.UnitZ, System.Numerics.Vector3.UnitX) == 90f
        && DecalUp.Turned(System.Numerics.Vector3.UnitY, System.Numerics.Vector3.UnitZ, System.Numerics.Vector3.UnitY) == 0f && DecalUp.Turned(System.Numerics.Vector3.UnitY, System.Numerics.Vector3.UnitZ, System.Numerics.Vector3.Normalize(new(-0.0001f, 1f, 0f))) == 0f);
}

// ---- Where a placed decal was aimed at, to change it
{
    void Aims()
    {
        var r = new Random(5);
        float worstTop = 0, worstPlace = 0; bool own = true, kept = true;
        for (int i = 0; i < 2000; i++)
        {
            var turn = System.Numerics.Quaternion.Normalize(new(r.NextSingle() - .5f, r.NextSingle() - .5f, r.NextSingle() - .5f, r.NextSingle() - .5f));
            System.Numerics.Vector3 normal = System.Numerics.Vector3.Transform(System.Numerics.Vector3.UnitZ, turn), top = System.Numerics.Vector3.Transform(System.Numerics.Vector3.UnitY, turn);
            System.Numerics.Vector3 place = new(r.NextSingle() * 50, r.NextSingle() * 50, r.NextSingle() * 50), at = place + normal * .15f;
            var saved = new SE2DecalStudio.Content.SavedDecal { Asset = "p", Position = [at.X, at.Y, at.Z], Orientation = [turn.X, turn.Y, turn.Z, turn.W], Size = [2, 1, .3f], Front = .15f };
            var (p, n, t) = saved.AimedAt();
            worstPlace = MathF.Max(worstPlace, System.Numerics.Vector3.Distance(p, place) + System.Numerics.Vector3.Distance(n, normal));
            // Upright for the player in some other way: the number shown differs, the top must not.
            var up = System.Numerics.Vector3.Normalize(System.Numerics.Vector3.Cross(normal, new(.3f, .5f, .8f)));
            float turned = DecalUp.Turned(up, n, t);
            var back = DecalUp.TurnedBack(t, n, turned);
            var again = System.Numerics.Vector3.Transform(back, System.Numerics.Quaternion.CreateFromAxisAngle(n, -turned * MathF.PI / 180f));
            worstTop = MathF.Max(worstTop, System.Numerics.Vector3.Distance(again, top));
            var exact = saved with { Aim = [1, 2, 3, n.X, n.Y, n.Z, t.X, t.Y, t.Z] };
            own &= exact.IsUsable && exact.AimedAt() == (new System.Numerics.Vector3(1, 2, 3), n, t);
            kept &= (saved with { Aim = [1, 2, 3, 4, 5, 6, 7, 8, 9] }).AimedAt() == (p, n, t) && (saved with { Aim = [1] }).AimedAt() == (p, n, t);
        }
        Report($"edit: one from before Phase 6 starts where it is ({worstPlace * 1000:0.000} mm), its top exactly as it was ({worstTop * 57.3f:0.0000} deg)", worstPlace < .0001f && worstTop < .0001f);
        Report("edit: what was aimed at is used if it was saved, and not if it makes no sense", own && kept);
        var file = new MemoryStream();
        var one = new SE2DecalStudio.Content.SavedDecal { Asset = "p", Position = [1, 2, 3], Orientation = [0, 0, 0, 1], Size = [1, 1, .3f] };
        string without = System.Text.Json.JsonSerializer.Serialize(one, SE2DecalStudio.Content.WorldFile.Json);
        SE2DecalStudio.Content.WorldFile.Write(file, new([one with { Aim = [1, 2, 3, 0, 0, 1, 0, 1, 0] }], new Dictionary<int, double[]>(), new Dictionary<string, byte[]> { ["p"] = [1] }));
        var read = SE2DecalStudio.Content.WorldFile.Read(file.ToArray(), out int skipped);
        Report("edit: it is in the save, and older decals are written as before", skipped == 0 && read.Decals[0].Aim is { Length: 9 } && !without.Contains("Aim"));
    }
    Aims();
}

// ---- RemoveHold: Shift with a left click removes on a decal, places beside one
{
    var hold = new RemoveHold();
    bool Step(bool shift, bool onDecal, bool adjusts = false, bool click = false) => hold.Step(shift, onDecal, adjusts, click);
    Report("remove: Shift on a decal shows it at once, letting go ends it", !Step(true, true) && hold.On && hold.Marks && !Step(false, true) && !hold.On && !hold.Marks);
    Report("... Shift and click in the same moment removes, a click without Shift never does", Step(true, true, click: true) && hold.On && Step(true, true, click: true) && !Step(false, true, click: true) && !hold.On);
    Step(true, false);
    bool beside = !hold.On; Step(true, true);
    bool shown = hold.On; Step(true, false);
    Report("... goes on and off with the aim while Shift is held", beside && shown && !hold.On);
    Step(false, false);
    Report("... beside decals a click with Shift places", !Step(true, false, click: true) && !hold.On);
    Report("... and a second click on what it placed does not remove it", !Step(true, true, click: true) && !hold.On);
    Step(false, true);
    bool removed = Step(true, true, click: true);
    Report("... after removing one, a click beside decals does nothing until Shift is let go", removed && !Step(true, false, click: true) && hold.On && !hold.Marks);
    Report("... but the next decal can be removed", Step(true, true, click: true));
    Step(true, false, adjusts: true);
    Report("... turning the wheel brings the preview back", !hold.On);
    Step(false, true); Step(true, true); Step(true, true, adjusts: true);
    bool rotating = !hold.On; Step(true, true);
    Report("... also on a decal, until Shift is let go, and a click then places what is shown", rotating && !hold.On && !Step(true, true, click: true) && !hold.On);
    Step(false, true);
    Report("... never removes while the wheel turns", !Step(true, true, true, true) && !hold.On);
}

// ---- DecalHistory: undo and redo
{
    var there = new HashSet<string>();
    var broken = new HashSet<string>();
    Thing Make(string name) { there.Add(name); return new Thing(name, there, broken); }
    Thing Drop(string name) { there.Remove(name); return new Thing(name, there, broken); }
    bool Has(params string[] names) => there.SetEquals(names);

    var history = new DecalHistory(4);
    Report("undo: nothing at first", history.Undo() == null && history.Redo() == null);
    history.Did("a", [Make("a")], []);
    history.Did("b", [Make("b")], []);
    history.Did("no a", [], [Drop("a")]);
    bool back = history.Undo() is { What: "no a", Changed: 1, Failed: 0 } && Has("a", "b");
    bool gone = history.Undo() is { What: "b" } && Has("a") && history.Undo() is { What: "a" } && Has() && history.Undo() == null;
    Report("undo: removing and placing, the last one first", back && gone);
    Report("redo: the same way forward again", history.Redo() is { What: "a" } && Has("a") && history.Redo() != null && Has("a", "b") && history.Redo() != null && Has("b") && history.Redo() == null);
    history.Undo();
    history.Did("c", [Make("c")], []);
    Report("redo: nothing after something new", history.Redo() == null && Has("a", "b", "c"));
    history.Did("all", [], [Drop("a"), Drop("b"), Drop("c")]);
    Report("undo: removing all brings all back in one step", Has() && history.Undo() is { Changed: 3 } && Has("a", "b", "c") && history.Redo() is { Changed: 3 } && Has() && history.Undo() != null);
    broken.Add("c");
    history.Redo();
    Report("undo: what cannot come back does not stop the others", history.Undo() is { Changed: 2, Failed: 1 } && Has("a", "b"));
    history.Did("d", [Make("d")], []);
    there.Remove("d");      // with its ship
    Report("undo: passes over a step of which nothing is left", history.Undo() is { What: "c" or "b" or "a" });
    history.Clear();
    for (int i = 0; i < 9; i++)
        history.Did($"{i}", [Make($"{i}")], []);
    int undone = 0;
    while (history.Undo() != null) undone++;
    Report("undo: keeps the last steps only", undone == 4 && there.Contains("4") && !there.Contains("5"));
    history.Clear();
    Report("undo: nothing from another world", history.Undo() == null && history.Redo() == null && DecalHistory.Limit == 100);

    // What one step costs: a wrapped 3 m decal over a corner of half metre blocks.
    var map = new CoverageMap<string>((x, y) => (string.Intern($"{(int)MathF.Floor(x * 6)},{(int)MathF.Floor(y * 6 + x * .3f)}"), x < .1f ? 0 : 1));
    var file = new MemoryStream();
    var one = new SE2DecalStudio.Content.SavedDecal { Asset = "p", Position = [1, 2, 3], Orientation = [0, 0, 0, 1], Size = [1, 1, .3f], Cells = map.SaveCells(), Blocks = map.AllBlocks.Select(_ => new[] { 1, 2, 3 }).ToArray(), PatchOfBlock = map.Patches.ToArray(),
        Patches = [new([1, 2, 3], [0, 0, 0, 1], [1, 1, .1f], .05f, .1f, true), new([1, 2, 3], [0, 0, 0, 1], [1, 1, .1f], .05f, .1f, true)] };
    SE2DecalStudio.Content.WorldFile.Write(file, new([one], new Dictionary<int, double[]>(), new Dictionary<string, byte[]>()));
    Report($"undo: a step is small (a wrapped decal on {map.AllBlocks.Count} blocks: {file.Length / 1024f:0.0} KB)", file.Length < 20000);
}

// ---- DecalWheel: what the paint gun's R wheel shows in decal mode
{
    var items = DecalWheel.Items(DecalOrientation.Engineer, DecalProjection.Flat, true, 2, 5);
    var inside = items.Single(i => i.Action == WheelAction.Remove).Inside!;
    Report("wheel: studio, colour, alignment, projection, reset, remove all, back to paint",
        items.Select(i => i.Action).SequenceEqual([WheelAction.Studio, WheelAction.Color, WheelAction.Align, WheelAction.Project, WheelAction.Reset, WheelAction.Remove, WheelAction.Paint]));
    Report("wheel: nothing on the first level removes decals; a return is one level deeper", inside.Count == 3 && inside[0].Action == WheelAction.Return
        && !items.Any(i => i.Action is WheelAction.RemoveHere or WheelAction.RemoveAll) && inside[1].Label.Contains("(2)") && inside[2].Label.Contains("(5)"));
    var edit = DecalWheel.Items(DecalOrientation.Engineer, DecalProjection.Flat, true, 2, 5, true);
    Report("wheel: while a decal is changed there is Apply and Cancel, and nothing that removes decals or ends the mode",
        edit.Select(i => i.Action).SequenceEqual([WheelAction.Studio, WheelAction.Color, WheelAction.Align, WheelAction.Project, WheelAction.Reset, WheelAction.Apply, WheelAction.CancelEdit])
        && edit.All(i => i.Label.Length <= DecalWheel.LongestLabel) && edit.All(i => i.Icon.Length == 0 || DecalWheel.Icons.Contains(i.Icon)));
    Report("wheel: alignment names the one it changes to",
        items[2].Label.Contains("Hull") && DecalWheel.Items(DecalOrientation.Surface, DecalProjection.Flat, true, 0, 0)[2].Label.Contains("Me"));
    var elsewhere = DecalWheel.Items(DecalOrientation.Engineer, DecalProjection.Flat, false, 0, 3)[5];
    Report("wheel: removing is off where there is nothing to remove",
        !DecalWheel.Items(DecalOrientation.Engineer, DecalProjection.Flat, true, 0, 0)[5].Enabled && elsewhere.Enabled && !elsewhere.Inside![1].Enabled && elsewhere.Inside[2].Enabled);
    Report("wheel: removing all asks, with the number and where they are", DecalWheel.RemoveQuestion(5, "DS Test") == "Remove all 5 decals on \"DS Test\"? You can undo this."
        && DecalWheel.RemoveQuestion(1, "") == "Remove the only decal on this grid? You can undo this." && DecalWheel.RemoveQuestion(18, null) == "Remove all 18 decals in this world? You can undo this.");
    Report("wheel: projection names the one it changes to", items[3].Label.Contains("Wrap") && DecalWheel.Items(DecalOrientation.Engineer, DecalProjection.Wrap, true, 0, 0)[3].Label.Contains("Flat"));
    Report("wheel: every icon exists", DecalWheel.Icons.All(id => SE2DecalStudio.Content.IconPack.Find(id) != null) && DecalWheel.Icons.Contains("cube-unfolded") && DecalWheel.Icons.Contains("projector"));
    Report("wheel: no name is too wide for its slice", new[] { DecalOrientation.Engineer, DecalOrientation.Surface }.SelectMany(o => new[] { DecalProjection.Flat, DecalProjection.Wrap }
        .SelectMany(p => DecalWheel.Items(o, p, true, 99, 999))).SelectMany(i => (i.Inside ?? []).Append(i)).All(i => i.Label.Length <= DecalWheel.LongestLabel));
    Report("wheel: colours are off for pictures", items[1].Enabled && !DecalWheel.Items(DecalOrientation.Engineer, DecalProjection.Flat, false, 0, 0)[1].Enabled);
    {
        var text = new SE2DecalStudio.Content.TextSpec { Text = "A", Color = 0x80112233, Outline = .1f, OutlineColor = 0xFF010203 };
        var request = new SE2DecalStudio.Content.ContentRequest { Text = text, Scale = 2f, LibraryPath = "x.decal" };
        var red = request.InColor(0xFFFF0000);
        Report("colour: only the fill changes, transparency, outline, scale and library stay", red.Text == text with { Color = 0x80FF0000 } && red.Icon == null
            && red.Color == 0x80FF0000 && red.Scale == 2f && red.LibraryPath == "x.decal");
        var state = new SE2DecalStudio.Ui.StudioState(_ => { }, _ => { });
        state.Changed(red);
        bool untouched = state.Text.Text == "TEXT";
        state.Changed(red with { LibraryPath = null });
        state.Changed(new SE2DecalStudio.Content.ContentRequest { Icon = new SE2DecalStudio.Content.IconSpec { Color = 0xFF00FF00 } });
        {
            var kept = new SE2DecalStudio.Ui.StudioState(_ => { }, _ => { }) { TextFile = "a", IconFile = "b", Picture = "c" };
            Action back = kept.Remember();
            (kept.TextFile, kept.IconFile, kept.Picture) = (null, "x", "y");
            kept.Moved(f => f + "2");
            kept.Forget(f => f == "b2");
            back();
            Report("studio: going back follows files that were renamed or deleted meanwhile", kept is { TextFile: "a2", IconFile: null, Picture: "c2" });
            Action hands = kept.Remember();
            kept.TextFile = "of the decal";
            for (int i = 0; i < 5; i++)
                kept.Remember()();
            kept.Moved(f => f + "3");
            bool followed = kept.TextFile == "of the decal3";
            hands();
            Report("studio: also what was in hand before a placed decal was changed, however often the studio was opened for that", followed && kept is { TextFile: "a23", Picture: "c23" });
        }
        Report("colour: the studio opens with it, but not for a saved decal", untouched && state.Text == red.Text && state.Icon.Color == 0xFF00FF00);
        Report("colour: a saved decal whose file is gone still counts as one from the library",
            new SE2DecalStudio.Content.ContentRequest { Text = text, Library = true }.InColor(0xFF0000).FromLibrary);
        Report("colour: a picture has none", new SE2DecalStudio.Content.ContentRequest { ImagePath = "a.png" }.Color == null);
    }
    Report("wheel: every icon exists and can be drawn", DecalWheel.Icons.Count() >= 8 && DecalWheel.Icons.All(id =>
        SE2DecalStudio.Content.IconPack.Find(id) is { } icon && SE2DecalStudio.Content.IconRaster.Square(icon.Path, 128, 0xFFFFFFFF).Width == 128));
}

// ---- DecalLedger: random play, checked after every step
int steps = 0, placed = 0;
string? failure = null;
for (int seed = 0; seed < 400 && failure == null; seed++)
{
    var r = new Random(seed);
    var w = new World();
    for (int step = 0; step < 300 && failure == null; step++, steps++)
    {
        var grids = w.Blocks.Keys.ToList();
        object? g = grids.Count == 0 ? null : grids[r.Next(grids.Count)];
        int n = g == null ? 0 : w.Blocks[g].Count;
        switch (r.Next(12))
        {
            case 0: w.Grid(r.Next(1, 12)); break;
            case 1 when g != null: w.DeleteGrid(g); break;
            case 2 or 3 when n > 0: w.RemoveBlock(g!, w.Blocks[g!][r.Next(n)]); break;
            case 4 when n > 1:      // split: part of the grid goes, as new blocks on a new grid
                foreach (object block in w.Blocks[g!].Take(n / 2).ToList()) w.RemoveBlock(g!, block);
                w.Grid(n / 2); break;
            case 5: w.Ledger.RemoveFirst(d => d % 3 == 0, out _); break;
            case 7 when g != null && n > 0 && w.Ledger.Count > 0:
                var before = w.Ledger.Decals.ToList();
                int at = r.Next(before.Count), changed = w.Change(before[at], g, Enumerable.Range(0, n).Where(_ => r.Next(3) == 0).ToArray());
                before[at] = changed;
                if (!w.Ledger.Decals.SequenceEqual(before)) failure = $"a changed decal has lost its place, seed {seed}, step {step}";
                break;
            case 6 when r.Next(8) == 0: w.Ledger.Clear(); break;
            case > 6 when g != null:
                w.Place(g, Enumerable.Range(0, n).Where(_ => r.Next(4) == 0).ToArray()); placed++; break;
        }
        failure ??= w.Problem();
        if (failure != null) failure = $"seed {seed} step {step}: {failure}";
    }
    w.Ledger.Clear();
    failure ??= w.Clean ? null : $"seed {seed}: not clean after clear";
}
Report($"random play, {steps} steps, {placed} decals placed: {failure ?? "every rule held"}", failure == null);

return Finish();

/// <summary>Stands in for the game: entities with removal events, and a renderer with the real one's two rules.</summary>
sealed class World
{
    private sealed record Decal(object Grid, HashSet<object> Blocks);   // independent bookkeeping, no ledger logic

    public readonly Dictionary<object, List<object>> Blocks = new();
    public readonly DecalLedger<object, int> Ledger;
    private readonly Dictionary<int, Decal> _alive = new();
    private readonly HashSet<object> _events = new();
    private string? _problem;
    private int _next;

    public World() => Ledger = new(
        o => { if (!_events.Add(o)) _problem = "owner watched twice"; },
        o => { if (!_events.Remove(o)) _problem = "owner released that was not watched"; },
        id => { if (!_alive.Remove(id)) _problem = $"decal {id} destroyed twice"; });

    public object Grid(int blocks)
    {
        var grid = new object();
        Blocks[grid] = Enumerable.Range(0, blocks).Select(_ => new object()).ToList();
        return grid;
    }

    public int Place(object grid, params int[] blocks)
    {
        var covered = blocks.Select(i => Blocks[grid][i]).ToHashSet();
        _alive.Add(++_next, new Decal(grid, covered));
        Ledger.Add(_next, grid, covered);
        return _next;
    }

    /// <summary>One decal instead of another, in its place.</summary>
    public int Change(int old, object grid, params int[] blocks)
    {
        var covered = blocks.Select(i => Blocks[grid][i]).ToHashSet();
        _alive.Add(++_next, new Decal(grid, covered));
        Ledger.Replace(old, _next, grid, covered);
        return _next;
    }

    // The game clears an entity's subscribers as it reports the removal.
    private void Leave(object owner) { if (_events.Remove(owner)) Ledger.OwnerRemoved(owner); }

    public void RemoveBlock(object grid, object block)
    {
        Blocks[grid].Remove(block);
        var expectGone = _alive.Where(d => d.Value.Blocks.Contains(block) && d.Value.Blocks.Count == 1).Select(d => d.Key).ToList();
        int expectLeft = _alive.Count - expectGone.Count;
        foreach (var d in _alive.Values) d.Blocks.Remove(block);
        Leave(block);
        if (expectGone.Any(_alive.ContainsKey) || _alive.Count != expectLeft) _problem ??= "wrong decals removed with a block";
    }

    public void DeleteGrid(object grid)
    {
        Leave(grid);
        if (_alive.Values.Any(d => d.Grid == grid)) _problem ??= "render root destroyed while a decal is attached";
        foreach (object block in Blocks[grid]) Leave(block);
        Blocks.Remove(grid);
    }

    public bool Alive(int id) => _alive.ContainsKey(id);
    public bool Clean => Problem() == null && _alive.Count == 0 && Ledger.Count == 0 && Ledger.Watched == 0 && _events.Count == 0;

    public string? Problem()
    {
        if (_problem != null) return _problem;
        if (!Ledger.Decals.ToHashSet().SetEquals(_alive.Keys)) return "ledger and renderer disagree";
        if (Ledger.Created - Ledger.Destroyed != Ledger.Count) return "totals do not add up";
        var needed = _alive.Values.SelectMany(d => d.Blocks.Append(d.Grid)).ToHashSet();
        return needed.SetEquals(_events) && Ledger.Watched == needed.Count ? null : "watched owners do not match live decals";
    }
}

/// <summary>For DecalHistory: is there or not, or can never come back.</summary>
internal sealed class Thing(string name, HashSet<string> there, HashSet<string> broken) : IUndoable
{
    public bool TakeAway() => there.Remove(name);
    public bool PutBack() => !broken.Contains(name) && there.Add(name);
}
