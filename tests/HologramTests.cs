using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using SE2DecalStudio.Content;

/// <summary>Phase 7.3: decals that wait at a hologram until its blocks are built.</summary>
internal static class HologramTests
{
    private static readonly Dictionary<string, byte[]> Pictures = BlueprintTests.Assets.ToDictionary(a => a.Id, a => a.Png);
    private static readonly Func<object, bool> None = _ => false;

    /// <summary>A hologram and the ship that is built from it.</summary>
    private sealed class Yard(HologramPlan plan, Dictionary<Cell, string> hologram)
    {
        public readonly HologramPlan Plan = plan;
        public readonly Dictionary<Cell, string> Hologram = hologram, Ship = [];

        public Yard(int seed, int length, params SavedDecal[] decals) : this(new HologramPlan { Number = 60 }, BlueprintTests.Hull(seed, length)) =>
            Plan.Add(ShipDecals.Of(decals, Pictures), Hologram.GetValueOrDefault, []);

        public void Build(params int[] cells)
        {
            foreach (Cell cell in cells.Select(At))
                if (Hologram.Remove(cell, out string? kind))
                {
                    Ship[cell] = kind;
                    Plan.Built(cell, kind, 61);
                }
        }

        public DecalStep? Look(Func<object, bool>? unwanted = null)
        {
            Plan.Look(Hologram.GetValueOrDefault);
            return Plan.Ready(Ship.GetValueOrDefault, unwanted ?? None);
        }
    }

    private static Cell At(int x) => new(x, 0, 0);
    private static string Text(DecalStep? step) => step == null ? "none" : string.Join(" ", step.Come.Select(Text)) + (step.Back.Count > 0 ? $" back {string.Join(" ", step.Back.Select(b => string.Join(",", b.Blocks)))}" : "");
    private static string Text(SavedDecal d) => $"{d.Blocks[0][0]}{(d.Gone.Length > 0 ? "-" + string.Join("", d.Gone) : "")}@{d.Grid}";

    public static void Run(Action<string, bool> report)
    {
        void Is(string name, string is_, string wanted) => report(is_ == wanted ? name : $"{name}: {is_}, expected {wanted}", is_ == wanted);
        Building(Is);
        Undo(Is);
        Saving(Is);
        AtRandom(Is);
        Large(Is);
    }

    /// <summary>1000 decals on 20 blocks each, on a ship of 12 000: what one built block costs, without asking the game.</summary>
    private static void Large(Action<string, string, string> Is)
    {
        Dictionary<Cell, string> hologram = BlueprintTests.Hull(3, 2000);
        var random = new Random(3);
        SavedDecal[] decals = [.. Enumerable.Range(0, 1000).Select(i => BlueprintTests.Decal(random.Next(1900), i % 4) is var d && random.Next(1900) is var x
            ? d with { Blocks = [.. Enumerable.Range(0, 20).Select(n => new[] { x + n / 4, n % 4, 0 })] } : d)];
        var plan = new HologramPlan { Number = 1, Ship = 2 };
        plan.Add(ShipDecals.Of(decals, Pictures), hologram.GetValueOrDefault, []);
        double worst = 0, best = double.MaxValue;
        for (int i = 0; i < 12; i++)
        {
            long at = System.Diagnostics.Stopwatch.GetTimestamp();
            hologram.Remove(At(i), out string? kind);
            plan.Built(At(i), kind!, 2);
            plan.Look(hologram.GetValueOrDefault);
            plan.Ready(_ => null, None);
            plan.OnPlanned(None);
            plan.ToSave();
            double took = System.Diagnostics.Stopwatch.GetElapsedTime(at).TotalMilliseconds;
            (worst, best) = (Math.Max(worst, took), Math.Min(best, took));
        }
        Is($"1000 large decals: one built block costs {best:0.0} ms, {worst:0.0} at worst", best < 25 ? "fine" : "SLOW", "fine");
    }

    private static void Building(Action<string, string, string> Is)
    {
        SavedDecal first = BlueprintTests.Decal(1), second = BlueprintTests.Decal(4, 1);
        var yard = new Yard(1, 8, first, second);
        Is("hologram: nothing shows while nothing is built", Text(yard.Look()), "none");
        yard.Build(1, 4, 7);
        Is("  nor while one of its blocks is missing", Text(yard.Look()), "none");
        yard.Build(2);
        DecalStep step = yard.Look()!;
        Is("  the last block brings it, onto the ship", Text(step), "1@61");
        Is("  as a decal of its own, with its picture", $"{!ReferenceEquals(step.Come[0].Mark, first.Mark)} {step.OntoOther} {string.Join(" ", step.Pictures.Keys) == first.Asset}", "True True True");
        Is("  once", Text(yard.Look()), "none");
        yard.Hologram.Remove(At(5));
        Is("  a block is taken out of the hologram: the other decal is cut there", Text(yard.Look()), "4-1@61");

        yard = new Yard(1, 8, first);
        yard.Hologram.Remove(At(1)); yard.Hologram.Remove(At(2));
        Is("all blocks are taken out: nothing ever shows", $"{Text(yard.Look())} {yard.Plan.Holds} {yard.Plan.ToSave() == null}", "none False True");

        yard = new Yard(1, 8, first);
        yard.Build(1); yard.Ship.Remove(At(1)); yard.Build(2);
        Is("a block that was built and is gone again counts as gone", Text(yard.Look()), "1-0@61");
        yard = new Yard(1, 8, first);
        yard.Build(1); yard.Build(2); yard.Ship[At(1)] = yard.Ship[At(2)] = "other";
        Is("other blocks in the same place get nothing", Text(yard.Look()), "none");
        yard = new Yard(1, 8, first);
        yard.Hologram[At(1)] = yard.Hologram[At(2)] = "other"; yard.Build(1, 2);
        Is("  nor if they came into the hologram instead", Text(yard.Look()), "none");
        yard = new Yard(1, 8, first);
        yard.Hologram.Remove(At(1)); yard.Hologram.Remove(At(2)); yard.Ship[At(1)] = yard.Ship[At(2)] = BlueprintTests.Hull(1, 8)[At(1)];
        yard.Plan.Ship = 61;
        Is("  nor the same ones that were placed by hand", Text(yard.Look()), "none");

        yard = new Yard(1, 8, first, second);
        object mark = yard.Plan.Order[0];
        yard.Build(1, 2, 4, 5);
        Is("removed by the player before it shows", Text(yard.Look(m => ReferenceEquals(m, mark))), "4@61");
        Is("  taken back", $"{yard.Plan.Holds} {Text(yard.Look())}", "True 1@61");
        yard = new Yard(1, 8, BlueprintTests.Decal(20), first with { Asset = "unknown" });
        Is("a decal on none of the blocks, and one without its picture, do not wait", yard.Plan.Order.Count + "", "0");

        SavedDecal old = BlueprintTests.Decal(1, 2);
        var plan = new HologramPlan { Number = 60, Ship = 61 };
        Dictionary<Cell, string> hull = BlueprintTests.Hull(1, 8);
        Is("order: how many wait", plan.Add(ShipDecals.Of([first], Pictures), hull.GetValueOrDefault, [old.Mark]) + " " + plan.Add(ShipDecals.Of([second, first], Pictures), hull.GetValueOrDefault, [old.Mark]), "1 2");
        Is("  above what was there, in the order they came", $"{plan.Order.Count} {ReferenceEquals(plan.Order[0], old.Mark)} {plan.Order.Distinct(ReferenceEqualityComparer.Instance).Count()}", "4 True 4");
        Is("a copy of the hologram gets what is still in it", string.Join(" ", new Yard(1, 8, first, second).Plan.OnPlanned(None).Decals.Select(d => d.Blocks[0][0])), "1 4");
    }

    private static void Undo(Action<string, string, string> Is)
    {
        SavedDecal first = BlueprintTests.Decal(1);
        var yard = new Yard(1, 8, first);
        string kind = yard.Hologram[At(1)];
        yard.Hologram.Remove(At(1)); yard.Look();
        yard.Hologram[At(1)] = kind; yard.Plan.Back(new HashSet<Cell> { At(1) }, yard.Hologram.GetValueOrDefault);
        yard.Build(2);
        Is("undo of taking a block out: it is waited for again", Text(yard.Look()), "none");
        yard.Build(1);
        Is("  and then the decal is whole", Text(yard.Look()), "1@61");
        yard = new Yard(1, 8, first);
        yard.Hologram.Remove(At(1)); yard.Hologram.Remove(At(2)); yard.Look();
        yard.Hologram[At(1)] = kind; yard.Build(1);
        Is("the player puts another block of the kind there and builds it: it is not the one that was taken out", Text(yard.Look()), "none");

        yard = new Yard(1, 8, first);
        yard.Hologram.Remove(At(1)); yard.Build(2);
        Is("it already shows, cut", Text(yard.Look()), "1-0@61");
        yard.Hologram[At(1)] = kind; yard.Plan.Back(new HashSet<Cell> { At(1) }, yard.Hologram.GetValueOrDefault);
        Is("  the block comes back into the hologram: nothing yet", Text(yard.Look()), "none");
        yard.Build(1);
        Is("  and is built: the missing part comes", Text(yard.Look()), " back 0");
        Is("  once", Text(yard.Look()), "none");

        yard = new Yard(1, 8, first);
        yard.Plan.Look(null);
        Is("the hologram is removed", $"{yard.Plan.Holds} {yard.Plan.ToSave() == null}", "False True");
        yard.Plan.Number = 70; yard.Plan.Back(null, yard.Hologram.GetValueOrDefault);
        Is("  and back with a new number", $"{yard.Plan.ToSave()?.Number} {yard.Plan.ToSave()?.Decals.Count}", "70 1");
        yard.Build(1, 2);
        Is("  its decal comes all the same", Text(yard.Look()), "1@61");
    }

    private static SavedWorld Again(SavedWorld world) => DecalFile.Examine(WorldFile.Make(world)).World!;

    private static void Saving(Action<string, string, string> Is)
    {
        SavedDecal below = BlueprintTests.Decal(1, 2, 0, 61), above = BlueprintTests.Decal(1, 3, 0, 61);
        var plan = new HologramPlan { Number = 60, Ship = 61 };
        Dictionary<Cell, string> hologram = BlueprintTests.Hull(1, 8), ship = [];
        plan.Add(ShipDecals.Of([BlueprintTests.Decal(1), BlueprintTests.Wrapped(4)], Pictures), hologram.GetValueOrDefault, [below.Mark]);
        hologram.Remove(At(1), out string? built); ship[At(1)] = built!; plan.Built(At(1), built!, 61);
        SavedWorld world = SavedWorld.Empty with { Decals = [below, above], Pictures = Pictures, Holograms = [plan.ToSave()!] };
        SavedWorld read = Again(world);
        Is("saved and loaded", $"{read.Decals.Count} {read.Holograms.Count}: {read.Holograms[0].Number} {read.Holograms[0].Ship} {read.Holograms[0].Decals.Count}", "2 1: 60 61 2");
        Is("  with the pictures of those that wait", read.Pictures.Count + "", "4");
        Is("  and what lies on what", $"{read.Holograms[0].Order.Count} {ReferenceEquals(read.Holograms[0].Order[0], read.Decals[0].Mark)} {ReferenceEquals(read.Holograms[0].Order[1], read.Holograms[0].Decals[0].Decal.Mark)}", "3 True True");
        Is("  every part of a decal", JsonSerializer.Serialize(read.Holograms[0].Decals, WorldFile.Json) == JsonSerializer.Serialize(world.Holograms[0].Decals, WorldFile.Json) ? "same" : "OTHER", "same");
        Is("a world without holograms is written as before", WorldFile.Make(world with { Holograms = [] }).Length < WorldFile.Make(world).Length && !System.Text.Encoding.UTF8.GetString(WorldFile.Make(world with { Holograms = [] })).Contains("ologram") ? "yes" : "NO", "yes");
        Is("only decals that wait", $"{Again(world with { Decals = [], Holograms = [plan.ToSave()! with { Order = [] }] }).Holograms.Count}", "1");
        Is("one without its picture is left out, the others stay", Again(world with { Pictures = Pictures.Where(p => p.Key != BlueprintTests.Assets[0].Id).ToDictionary() }).Holograms[0].Decals.Count + "", "1");

        HologramPlan loaded = HologramPlan.From(read.Holograms[0], read.Pictures);
        // Meanwhile, without the plugin: one more was built, one taken out.
        hologram.Remove(At(2), out built); ship[At(2)] = built!;
        loaded.Look(hologram.GetValueOrDefault, ship.GetValueOrDefault);
        DecalStep? step = loaded.Ready(ship.GetValueOrDefault, None);
        Is("built while the plugin was off", Text(step), "1@61");
        Is("  it lies above the one below, and under the newer one", $"{step!.Order.ToList().FindIndex(m => ReferenceEquals(m, read.Decals[0].Mark))} {step.Order.Any(m => ReferenceEquals(m, read.Decals[1].Mark))} {step.Order.ToList().FindIndex(m => ReferenceEquals(m, step.Come[0].Mark))}", "0 False 1");
        Is("  the other one still waits", loaded.ToSave()?.Decals.Count + "", "1");
        loaded = HologramPlan.From(read.Holograms[0], read.Pictures);
        loaded.Look(null, null);
        Is("the hologram and its ship are gone", $"{Text(loaded.Ready(_ => null, None))} {loaded.Holds} {loaded.ToSave() == null}", "none False True");

        var yard = new Yard(1, 8, BlueprintTests.Decal(1));
        string byHand = yard.Hologram[At(1)];
        yard.Hologram.Remove(At(1)); yard.Look();
        read = Again(SavedWorld.Empty with { Pictures = Pictures, Holograms = [yard.Plan.ToSave()!] });
        yard = new Yard(HologramPlan.From(read.Holograms[0], read.Pictures), yard.Hologram);
        yard.Ship[At(1)] = byHand;
        yard.Plan.Look(yard.Hologram.GetValueOrDefault, yard.Ship.GetValueOrDefault);
        yard.Build(2);
        Is("taken out before saving, the same block placed by hand, loaded: it is still cut there", Text(yard.Look()), "1-0@61");

        // Whatever is in the file about holograms must not be a danger to the decals that show.
        string With(Action<JsonArray> change)
        {
            DecalFile file = DecalFile.Examine(Changed(WorldFile.Make(world), json => change(json["Holograms"]!.AsArray())));
            return $"{file.State} {file.World?.Decals.Count} {string.Join(" ", file.World?.Holograms.Select(h => $"{h.Decals.Count}/{h.Order.Count}") ?? [])}";
        }
        Is("the file is taken apart and put together right", With(_ => { }), "HasDecals 2 2/3");
        Is("damaged: a hologram that is nothing", With(h => h[0] = null), "HasDecals 2 ");
        Is("  one without decals, and one without an order", With(h => { JsonNode other = h[0]!.DeepClone(); h[0]!["Decals"] = null; other["Order"] = null; h.Add(other); }), "HasDecals 2 ");
        Is("  a decal that is nothing: the other one stays", With(h => h[0]!["Decals"]![0] = null), "HasDecals 2 1/2");
        Is("  a decal without its box", With(h => h[0]!["Decals"]![0]!["Decal"]!["Size"] = new JsonArray(0, 0, 0)), "HasDecals 2 1/3");
        Is("  kinds of blocks that are too few", With(h => h[0]!["Decals"]![0]!["Kinds"] = new JsonArray()), "HasDecals 2 1/3");
        Is("  an order of what is not there", With(h => h[0]!["Order"] = new JsonArray(-9, int.MinValue, 7, int.MaxValue, -1, 1)), "HasDecals 2 2/2");
        SavedDecal broken = BlueprintTests.Decal(3) with { Size = [0, 0, 0] };
        Is("one that cannot be used does not keep the others from being saved", Again(world with { Holograms = [world.Holograms[0] with { Decals = [new(broken, new string?[broken.Blocks.Length]), .. world.Holograms[0].Decals] }] }).Holograms[0].Decals.Count + "", "2");
    }

    /// <summary>The same file with another description, and a checksum that is right.</summary>
    private static byte[] Changed(byte[] file, Action<JsonNode> change)
    {
        int length = BinaryPrimitives.ReadInt32LittleEndian(file.AsSpan(12));
        JsonNode json = JsonNode.Parse(file.AsSpan(16, length))!;
        change(json);
        byte[] text = JsonSerializer.SerializeToUtf8Bytes(json), size = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(size, text.Length);
        byte[] all = [.. file[..12], .. size, .. text, .. file[(16 + length)..^32]];
        return [.. all, .. SHA256.HashData(all)];
    }

    /// <summary>In whatever order it is built, taken out, undone, saved and loaded: each decal comes once, on those of its blocks that were built.</summary>
    private static void AtRandom(Action<string, string, string> Is)
    {
        int wrong = 0, shown = 0, cut = 0;
        for (int seed = 0; seed < 400; seed++)
        {
            var random = new Random(seed);
            var yard = new Yard(seed, 12, [.. Enumerable.Range(0, 5).Select(i => BlueprintTests.Decal(random.Next(11), i % 4))]);
            var came = new Dictionary<int, SavedDecal>();
            SavedDecal[] all = [.. yard.Plan.ToSave()!.Decals.Select(d => d.Decal)];
            var names = all.Select((d, i) => (d.Name + d.Asset + i, i)).ToDictionary();
            HashSet<int> gone = [];
            foreach (int x in Enumerable.Range(0, 12).OrderBy(_ => random.Next()))
            {
                if (random.Next(5) == 0) { yard.Hologram.Remove(At(x)); gone.Add(x); }
                else yard.Build(x);
                if (random.Next(3) == 0) Take(yard.Look());
                if (random.Next(6) == 0 && yard.Plan.ToSave() is { } waits)
                {
                    SavedWorld read = Again(SavedWorld.Empty with { Pictures = Pictures, Holograms = [waits] });
                    var next = new Yard(HologramPlan.From(read.Holograms[0], read.Pictures), yard.Hologram);
                    foreach (var (cell, kind) in yard.Ship) next.Ship[cell] = kind;
                    next.Plan.Look(next.Hologram.GetValueOrDefault, next.Ship.GetValueOrDefault);
                    yard = next;
                }
            }
            Take(yard.Look());
            void Take(DecalStep? step)
            {
                foreach (SavedDecal decal in step?.Come ?? [])
                {
                    int which = Enumerable.Range(0, all.Length).FirstOrDefault(i => !came.ContainsKey(i) && all[i].Name == decal.Name && all[i].Asset == decal.Asset, -1);
                    if (which < 0) wrong++; else came[which] = decal;
                }
            }
            for (int i = 0; i < all.Length; i++)
            {
                int[] there = [.. all[i].Blocks.Select((b, n) => (b, n)).Where(b => !gone.Contains(b.b[0])).Select(b => b.n)];
                bool is_ = came.TryGetValue(i, out SavedDecal? decal);
                if (is_ != there.Length > 0 || (is_ && !decal!.Gone.Order().SequenceEqual(Enumerable.Range(0, decal.Blocks.Length).Except(there))))
                    wrong++;
                if (is_) { shown++; if (decal!.Gone.Length > 0) cut++; }
            }
        }
        Is($"in any order: {shown} decals came, {cut} of them cut", $"{wrong} wrong, {(shown > 1000 && cut > 100 ? "enough" : "TOO FEW")}", "0 wrong, enough");
    }
}
