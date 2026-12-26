using System.Text;
using SE2DecalStudio.Content;

/// <summary>Phase 5.1: missing is not empty, worlds are not mixed up, copies survive. On temporary folders only.</summary>
internal static class SafetyTests
{
    private static readonly DecalAsset[] Assets = Enumerable.Range(0, 4).Select(i =>
    {
        var pixels = new byte[40 * 20 * 4];
        new Random(i).NextBytes(pixels);
        return DecalAsset.Of(new Raster(40, 20, pixels));
    }).ToArray();

    public static SavedDecal Decal(int grid, int x, int asset = 0, int blocks = 2) => new()
    {
        Grid = grid, Asset = Assets[asset].Id, Name = $"d{x}", Position = [x, 0, 0], Orientation = [0, 0, 0, 1], Size = [1, 0.5f, 0.3f], Front = 0.1f, FalloffZ = 0.1f, FalloffAngle = 0.5f,
        Blocks = Enumerable.Range(0, blocks).Select(b => new[] { x, b, 0 }).ToArray(),
    };

    public static SavedWorld World(params SavedDecal[] decals) =>
        new(decals, decals.Select(d => d.Grid).Distinct().ToDictionary(g => g, g => new double[] { g, 0, 0 }), decals.Select(d => d.Asset).Distinct().ToDictionary(a => a, a => Assets.First(x => x.Id == a).Png));

    /// <summary>A ship of 10 x 3 x 1 blocks. Its kind of block is part of the name.</summary>
    private static Dictionary<Cell, string> Hull(string kind) =>
        (from x in Enumerable.Range(0, 10) from y in Enumerable.Range(0, 3) select new Cell(x, y, 0)).ToDictionary(c => c, c => $"{kind}{(c.X + c.Y) % 2}");

    private static SavedWorld WithShips(SavedWorld world, string kind = "a") => world with
    {
        Ships = world.Decals.GroupBy(d => d.Grid).ToDictionary(g => g.Key, g => SavedShip.Of($"Ship {g.Key}", 30,
            g.SelectMany(d => d.Blocks).Select(b => new Cell(b[0], b[1], b[2])).Distinct().ToDictionary(c => c, c => Hull(kind)[c]),
            Hull(kind).OrderBy(h => h.Key.Scatter).Take(ShipCheck.MarkCount).ToDictionary())),
    };

    private static ILookup<int, ShipNow> Now(params (int Grid, Dictionary<Cell, string> Kinds)[] ships) => ships.ToLookup(s => s.Grid, s => new ShipNow($"Ship {s.Grid}", [s.Grid, 0, 0], s.Kinds));

    private static byte[] File(SavedWorld world) => WorldFile.Make(world);

    public static void Files(Action<string, bool> check)
    {
        SavedWorld two = WithShips(World(Decal(1, 1), Decal(1, 4, 1))) with { Origin = Origin("A") };
        byte[] file = File(two);
        check("file: missing, empty, with decals and cut off are told apart",
            DecalFile.Examine(null).State == DecalFileState.Missing && DecalFile.Examine(File(SavedWorld.Empty)).State == DecalFileState.Empty
            && DecalFile.Examine(file) is { State: DecalFileState.HasDecals, World.Decals.Count: 2 } && DecalFile.Examine([]).State == DecalFileState.Damaged);
        byte[] newer = (byte[])file.Clone();
        newer[8] = 2;
        check("file: one of a newer version is not called damaged", DecalFile.Examine(newer).State == DecalFileState.OtherVersion);
        check("file: \"no decals, but that is not settled\" survives saving", DecalFile.Examine(File(SavedWorld.Empty with { Unsettled = true })) is { State: DecalFileState.Empty, World.Unsettled: true } && !WorldFile.Read(File(SavedWorld.Empty), out _).Unsettled);
        check("file: cut off anywhere is damaged, never empty", Enumerable.Range(0, file.Length).All(n => DecalFile.Examine(file[..n]).State == DecalFileState.Damaged));
        check("file: an empty one that is cut off is damaged too", Enumerable.Range(0, File(SavedWorld.Empty).Length).All(n => DecalFile.Examine(File(SavedWorld.Empty)[..n]).State == DecalFileState.Damaged));
        var random = new Random(3);
        bool found = true;
        for (int i = 0; i < 500; i++)
        {
            byte[] bad = (byte[])file.Clone();
            int at = random.Next(12, bad.Length);
            bad[at] ^= (byte)random.Next(1, 256);
            found &= DecalFile.Examine(bad).State == DecalFileState.Damaged;
        }
        check("file: 500 times one wrong byte is always noticed", found);
        SavedWorld read = WorldFile.Read(file, out _);
        check("file: where it is from and its ships come back", read.Origin == two.Origin || (read.Origin!.World == two.Origin!.World && read.Origin.Seed == 5 && read.Origin.Folder == "A") && read.Ships[1].Marks.Length == ShipCheck.MarkCount
            && read.Ships[1].KindsUnderDecals().Count == 4);
        check("file: decals of which none can be used are not \"no decals\"", DecalFile.Examine(Raw("[{\"Grid\":1,\"Asset\":\"x\"}]")).State == DecalFileState.Damaged);
        check("file: one of the last version, without checksum, is read", DecalFile.Examine(Raw("[]")).State == DecalFileState.Empty);
        check("file: decals that cannot be read again are not written", Throws(() => WorldFile.Make(World(Decal(1, 1) with { Size = [0, 1, 1] }))));

        static byte[] Raw(string decals)
        {
            byte[] json = Encoding.UTF8.GetBytes($"{{\"Pictures\":[],\"Decals\":{decals},\"Grids\":{{}}}}");
            return [.. "SE2DECAL"u8, .. BitConverter.GetBytes(1), .. BitConverter.GetBytes(json.Length), .. json];
        }
    }

    private static bool Throws(Action action)
    {
        try { action(); return false; }
        catch (Exception) { return true; }
    }

    private static WorldOrigin Origin(string folder, int? seed = 5, Guid? world = null, Guid? game = null) =>
        new() { World = world ?? Guid.NewGuid(), Game = game ?? Guid.NewGuid(), Seed = seed, Name = folder, Folder = folder, Saved = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc) };

    public static void Worlds(Action<string, bool> check)
    {
        WorldOrigin a = Origin("A"), now = Origin("A", game: a.Game) with { World = Guid.Empty };
        bool Never(string f, Guid w) => false;
        bool Still(string f, Guid w) => f == "A" && w == a.World;
        check("world: opened again it is the same", WorldOrigin.Enter(a, now, Still) is { Earlier: [] } same && same.World == a.World && same.To(a) == WorldRelation.Same);
        check("world: the game's id may change", WorldOrigin.Enter(a, now with { Game = Guid.NewGuid() }, Still).World == a.World);
        check("world: without a file it gets a new number", WorldOrigin.Enter(null, now, Still).World is var n && n != Guid.Empty && n != a.World);
        WorldOrigin renamed = WorldOrigin.Enter(a, now with { Folder = "B" }, Never);
        check("world: in a renamed folder it is the same", renamed.World == a.World && renamed.Folder == "B");
        WorldOrigin copy = WorldOrigin.Enter(a, now with { Folder = "A - Copy" }, Still);
        check("world: a duplicate is another world that knows where it is from", copy.World != a.World && copy.Earlier.SequenceEqual([a.World]) && copy.To(a) == WorldRelation.Copy && a.To(copy) == WorldRelation.Copy);
        WorldOrigin other = WorldOrigin.Enter(a, now with { Folder = "C" }, Still);
        check("world: two duplicates are copies of each other, not the same", other.To(copy) == WorldRelation.Copy && other.World != copy.World);
        WorldOrigin workshop = WorldOrigin.Enter(a, now with { Seed = 77, Game = Guid.NewGuid() }, Still);
        check("world: with another seed it is another one, also in a folder of that name", workshop.World != a.World && workshop.To(a) == WorldRelation.Copy);
        WorldOrigin strange = Origin("A", seed: 9);
        check("world: one of the same name that has nothing to do with it", strange.To(a) == WorldRelation.Unrelated && a.To(strange) == WorldRelation.Unrelated);
        check("world: nothing known on either side is not a match", (a with { World = Guid.Empty, Game = Guid.Empty, Seed = null }).To(a with { World = Guid.Empty, Game = Guid.Empty, Seed = null }) == WorldRelation.Unrelated);
        check("world: saved without the plugin under a new name, the seed still shows it", (now with { World = Guid.NewGuid(), Game = Guid.NewGuid(), Folder = "D" }).To(a) == WorldRelation.Copy);

        DateTime t = new(2026, 12, 23, 12, 0, 0, DateTimeKind.Utc);
        var autosave = new LoadDecision.Facts { Own = DecalFileState.Missing, IsCopyOfMain = true, OpenedSaved = t, Main = DecalFileState.HasDecals, MainSaved = t.AddMinutes(-9), MainRelation = WorldRelation.Same, Checked = 10, Fitting = 10 };
        LoadAction Do(LoadDecision.Facts f) => LoadDecision.Make(f).Action;
        check("decide: an autosave without decals gets those of the main save", Do(autosave) == LoadAction.UseMain && LoadDecision.Make(autosave).Reason != null);
        check("decide: not if they were placed later", LoadDecision.Make(autosave with { MainSaved = t.AddMinutes(9) }) is { Action: LoadAction.Hold, Offer: true });
        check("decide: not from another world", LoadDecision.Make(autosave with { MainRelation = WorldRelation.Unrelated }) is { Action: LoadAction.Hold, Offer: true });
        check("decide: not if they do not fit the ships", LoadDecision.Make(autosave with { Fitting = 4 }) is { Action: LoadAction.Hold, Offer: true } && Do(autosave with { Fitting = 5 }) == LoadAction.UseMain);
        check("decide: a main save where they were removed on purpose brings nothing back", LoadDecision.Make(autosave with { Main = DecalFileState.Empty, Copies = 3 }) is { Action: LoadAction.StartEmpty, Offer: false });
        check("decide: a damaged main save is not \"no decals\"", LoadDecision.Make(autosave with { Main = DecalFileState.Damaged }) is { Action: LoadAction.Hold, Offer: true });
        check("decide: a save without decals on purpose stays that way", new[] { DecalFileState.HasDecals, DecalFileState.Damaged, DecalFileState.Missing }.All(m =>
            LoadDecision.Make(autosave with { Own = DecalFileState.Empty, Main = m, Copies = 5 }) is { Action: LoadAction.UseOwn, Offer: false, Reason: null }));
        check("decide: a save without decals that was never settled asks again", LoadDecision.Make(autosave with { Own = DecalFileState.Empty, OwnUnsettled = true }) is { Action: LoadAction.StartEmpty, Offer: true });
        check("decide: its own decals come first", Do(autosave with { Own = DecalFileState.HasDecals }) == LoadAction.UseOwn);
        check("decide: its own from another world only if they fit", Do(autosave with { Own = DecalFileState.HasDecals, OwnFromElsewhere = true }) == LoadAction.UseOwn
            && Do(autosave with { Own = DecalFileState.HasDecals, OwnFromElsewhere = true, Fitting = 0 }) == LoadAction.Hold);
        check("decide: damaged and newer ones are kept, not used", Do(autosave with { Own = DecalFileState.Damaged }) == LoadAction.Hold && Do(autosave with { Own = DecalFileState.OtherVersion }) == LoadAction.Hold);
        var plain = new LoadDecision.Facts { Own = DecalFileState.Missing, OpenedSaved = t };
        check("decide: a world that never had decals says nothing", LoadDecision.Make(plain) is { Action: LoadAction.StartEmpty, Offer: false, Reason: null });
        check("decide: a lost file with recovery copies tells the player, and restores nothing", LoadDecision.Make(plain with { Copies = 2 }) is { Action: LoadAction.StartEmpty, Offer: true });
        check("decide: if loading was not noticed, the main save's file counts", Do(autosave with { IsCopyOfMain = false, OpenedSaved = null }) == LoadAction.UseMain);
    }

    public static void Ships(Action<string, bool> check)
    {
        SavedWorld world = WithShips(World(Decal(1, 1), Decal(1, 4), Decal(2, 2)));
        DecalFit[] Fits(SavedWorld w, WorldRelation r, ILookup<int, ShipNow> ships, params SavedDecal[] here) => ShipCheck.Judge(w, r, ships, here).Select(f => f.Fit).ToArray();
        var both = Now((1, Hull("a")), (2, Hull("a")));
        check("ships: unchanged, all fit", Fits(world, WorldRelation.Copy, both).All(f => f == DecalFit.Fits));
        check("ships: one that is there already", Fits(world, WorldRelation.Same, both, Decal(1, 4)).SequenceEqual([DecalFit.Fits, DecalFit.Here, DecalFit.Fits]));
        check("ships: the same picture somewhere else is not there already", Fits(world, WorldRelation.Same, both, Decal(1, 5)).All(f => f == DecalFit.Fits));
        check("ships: a deleted ship", Fits(world, WorldRelation.Same, Now((1, Hull("a")))).SequenceEqual([DecalFit.Fits, DecalFit.Fits, DecalFit.ShipGone]));
        check("ships: another ship with that number gets nothing", Fits(world, WorldRelation.Same, Now((1, Hull("b")), (2, Hull("a")))).SequenceEqual([DecalFit.OtherShip, DecalFit.OtherShip, DecalFit.Fits]));
        Dictionary<Cell, string> built = Hull("a");
        built.Remove(new(1, 0, 0));
        built[new(4, 0, 0)] = built[new(4, 1, 0)] = "slope";
        FitResult[] changed = ShipCheck.Judge(world, WorldRelation.Same, Now((1, built), (2, Hull("a"))), []);
        check("ships: a missing block is left out, replaced blocks do not count", changed[0] is { Fit: DecalFit.Partly, Gone: [0] } && changed[1].Fit == DecalFit.BlocksGone && changed[2].Fit == DecalFit.Fits);
        check("ships: what is gone is added to the decal, which is a new one", world.Decals[0].Anew(changed[0].Gone) is var anew && anew.Gone is [0] && !ReferenceEquals(anew.Mark, world.Decals[0].Mark));
        SavedWorld old = World(Decal(1, 1), Decal(1, 15));
        check("ships: an old file of this world can only be compared by where blocks are", Fits(old, WorldRelation.Same, both).SequenceEqual([DecalFit.Fits, DecalFit.BlocksGone]));
        check("ships: an old file of a copy is not trusted", Fits(old, WorldRelation.Copy, both).All(f => f == DecalFit.Unknown));
        check("ships: of two with one number the right one", ShipCheck.Judge(world, WorldRelation.Same, new[] { (1, new ShipNow("x", [1, 0, 0], Hull("b"))), (1, new ShipNow("y", [500, 0, 0], Hull("a"))) }.ToLookup(s => s.Item1, s => s.Item2), [])[0].Fit == DecalFit.Fits);
        Dictionary<int, HashSet<Cell>> wanted = ShipCheck.Wanted([world, old]);
        check("ships: it is said which of the two it was", ShipCheck.Judge(world, WorldRelation.Same, new[] { (1, new ShipNow("x", [1, 0, 0], Hull("b"))), (1, new ShipNow("y", [500, 0, 0], Hull("a"))) }.ToLookup(s => s.Item1, s => s.Item2), [])[0].At is [500, 0, 0]);
        check("ships: everything that is compared is asked for", wanted[1].IsSupersetOf(Hull("a").Keys.OrderBy(c => c.Scatter).Take(24)) && wanted[1].Contains(new(15, 1, 0)) && wanted[2].Contains(new(2, 1, 0)));
        var larger = Hull("a");
        for (int x = 10; x < 40; x++) for (int y = 0; y < 3; y++) larger[new(x, y, 0)] = "new";
        check("ships: one that grew to four times the size is still the same", Fits(world, WorldRelation.Copy, Now((1, larger), (2, Hull("a")))).All(f => f == DecalFit.Fits));
    }

    public static void Recovery(Action<string, bool> check, string temp)
    {
        var logged = new List<string>();
        var limits = new RecoveryLimits();
        string root = Path.Combine(temp, "Recovery");
        var store = new RecoveryStore(root, () => limits, logged.Add);
        WorldOrigin a = Origin("A"), b = Origin("B", 6);
        string[] Pictures() => Directory.GetFiles(Path.Combine(root, "Pictures"));
        List<RecoveryHeader> Of(WorldOrigin w) => store.List().Where(h => h.Origin.World == w.World).ToList();
        SavedWorld first = WithShips(World(Decal(1, 1), Decal(1, 4, 1)));

        check("recovery: a copy is made", store.Keep(first, a, RecoveryReason.Saved) && Of(a) is [{ Decals: 2, Origin: { Seed: 5, Name: "A" } }] && Pictures().Length == 2);
        SavedWorld opened = store.Open(Of(a)[0], out int lost);
        check("recovery: everything comes back, pictures too", lost == 0 && opened.ContentId() == first.ContentId() && opened.Pictures.All(p => p.Value.SequenceEqual(first.Pictures[p.Key])) && opened.Ships[1].Marks.Length == 24 && opened.Grids.Count == 1);
        for (int i = 0; i < 20; i++)
            store.Keep(first with { Grids = new Dictionary<int, double[]> { [1] = [i, 0, 0] } }, a, RecoveryReason.Saved);
        check("recovery: saving 20 times without a change makes no more", Of(a).Count == 1);
        check("recovery: a world without decals makes none", !store.Keep(SavedWorld.Empty, a, RecoveryReason.Saved) && Of(a).Count == 1);
        store.Keep(World(Decal(1, 1), Decal(1, 4, 1), Decal(1, 7, 2)), a, RecoveryReason.Saved);
        check("recovery: equal pictures are on the disk once", Of(a).Count == 2 && Pictures().Length == 3);
        store.Keep(first, b, RecoveryReason.Saved);
        check("recovery: also for another world, which has its own list", Pictures().Length == 3 && Of(b).Count == 1 && Of(a).Count == 2);
        store.Keep(first, a, RecoveryReason.Saved);
        check("recovery: an older state that is back is the newest, still once", Of(a).Count == 2 && Of(a)[0].Decals == 2);

        store.Keep(World(Decal(1, 9, 3)), a, RecoveryReason.BeforeRecovery);
        for (int i = 0; i < 25; i++)
            store.Keep(World(Decal(1, 1), Decal(2, i)), a, RecoveryReason.Saved);
        check("recovery: ten for each world, the newest ones", Of(a) is { Count: 10 } ten && ten.Take(9).All(h => h.Reason == RecoveryReason.Saved) && store.Open(ten[0], out _).Decals[1].Name == "d24");
        check("recovery: the last one made for safety stays among them", Of(a)[^1] is { Reason: RecoveryReason.BeforeRecovery, Decals: 1 });
        check("recovery: another world loses nothing by that", Of(b).Count == 1);
        check("recovery: pictures nobody needs are gone, all others are there", Pictures().Length == 3 && store.List().All(h => { store.Open(h, out int l); return l == 0; }));

        store.Keep(World(Decal(6, 1)), a, RecoveryReason.BeforeLoss);
        for (int i = 0; i < 25; i++)
            store.Keep(World(Decal(6, 2), Decal(2, i)), a, i == 3 ? RecoveryReason.BeforeRecovery : RecoveryReason.Saved);
        check("recovery: one for each kind of safety stays", Of(a) is { Count: 10 } kinds && kinds.Count(h => h.Reason == RecoveryReason.BeforeLoss) == 1 && kinds.Count(h => h.Reason == RecoveryReason.BeforeRecovery) == 1);

        limits = new(3);
        store.Keep(World(Decal(5, 1)), a, RecoveryReason.Saved);
        check("recovery: a lower limit counts from the next copy", Of(a).Count == 3);
        limits = new(0, 1);
        store.Keep(World(Decal(5, 2)), a, RecoveryReason.Saved);
        check("recovery: whatever the limits, every world keeps its newest", Of(a) is [{ Decals: 1 }] && store.Open(Of(a)[0], out _).Decals[0].Name == "d2" && Of(b).Count == 1);
        limits = new();

        // ---- What can go wrong
        store.Keep(World(Decal(5, 3)), a, RecoveryReason.Saved);
        string newest = Of(a)[0].Path;
        byte[] whole = System.IO.File.ReadAllBytes(newest);
        System.IO.File.WriteAllBytes(newest, whole[..(whole.Length - 40)]);
        check("recovery: a copy that is cut off is refused", Throws(() => store.Open(Of(a)[0], out _)));
        check("recovery: then the same decals get a new, whole copy", store.Keep(World(Decal(5, 3)), a, RecoveryReason.Saved) && store.Open(Of(a)[0], out _).Decals.Count == 1);
        System.IO.File.WriteAllText(Path.Combine(Path.GetDirectoryName(newest)!, "20990101-000000-0000000.decals"), "SE2DEC");
        check("recovery: rubbish in the folder hides nothing", Of(a).Count >= 2 && logged.Any(l => l.Contains("cannot be read")));
        int before = Pictures().Length;
        System.IO.File.WriteAllBytes(Path.Combine(root, "Pictures", "unknown-0123456789abcdef.png"), [1]);
        store.Keep(World(Decal(5, 4)), a, RecoveryReason.Saved);
        check("recovery: while a copy cannot be read, no picture is deleted that it may need", Pictures().Length == before + 1);
        System.IO.File.WriteAllText(newest + ".123.tmp", "half");
        check("recovery: a write that was interrupted leaves no copy that counts", Of(a).All(h => !h.Path.EndsWith(".tmp")));
        System.IO.File.WriteAllBytes(Pictures().First(p => Path.GetFileName(p).StartsWith(Assets[0].Id)), [1, 2, 3]);
        store.Open(Of(a)[0], out lost);
        check("recovery: a decal whose picture is damaged is left out and counted", lost == 1);
        check("recovery: the next copy repairs the picture", store.Keep(World(Decal(5, 5)), a, RecoveryReason.Saved) && store.Open(Of(a)[0], out lost).Decals.Count == 1 && lost == 0);
        check("recovery: a missing picture stops the copy instead of making a poor one", Throws(() => store.Keep(World(Decal(5, 6)) with { Pictures = new Dictionary<string, byte[]>() }, a, RecoveryReason.Saved)));
        string blocked = Path.Combine(temp, "blocked");
        System.IO.File.WriteAllText(blocked, "a file where the folder should be");
        check("recovery: a disk that refuses is reported", Throws(() => new RecoveryStore(blocked, () => limits, logged.Add).Keep(first, a, RecoveryReason.Saved)));
        WorldOrigin c = Origin("C", 7);
        Parallel.For(0, 24, i => new RecoveryStore(root, () => limits, _ => { }).Keep(World(Decal(1, i % 8), Decal(3, i % 8, i % 4)), c, RecoveryReason.Saved));
        check("recovery: many at once do not harm each other", Of(c) is { Count: 8 } all && all.All(h => store.Open(h, out int l).Decals.Count == 2 && l == 0));
    }

    public static void Scan(Action<string, bool> check, string temp)
    {
        string saves = Path.Combine(temp, "SaveGames");
        var store = new RecoveryStore(Path.Combine(temp, "ScanRecovery"), () => new(), _ => { });
        WorldOrigin a = Origin("A"), copy = a.Copied("A - Copy"), strange = Origin("Strange", 99);
        void Put(string folder, SavedWorld world) { Directory.CreateDirectory(Path.Combine(saves, folder)); System.IO.File.WriteAllBytes(Path.Combine(saves, folder, SaveScan.FileName), File(world)); }
        SavedWorld D(int x, WorldOrigin? o, int day) => World(Decal(1, x)) with { Origin = o == null ? null : o with { Saved = new DateTime(2026, 12, day, 0, 0, 0, DateTimeKind.Utc) } };
        Put("A", D(1, a, 20));
        Put("A/.backups/1", D(2, a, 10));
        Put("A/.backups/2", D(3, null, 1));             // from before Phase 5.1
        Put("A/.backups/3", SavedWorld.Empty);
        Put("A/.autosaves/7", D(4, a, 21));
        Put("A/.backups/4", D(9, strange, 5));          // put there by hand
        Put("A - Copy", D(5, copy, 15));
        Put("Strange", D(6, strange, 16));
        Put("Old", D(7, null, 1));
        store.Keep(D(1, a, 20), a with { Saved = new DateTime(2026, 12, 20, 0, 0, 0, DateTimeKind.Utc) }, RecoveryReason.Saved);
        store.Keep(D(8, a, 2), a with { Saved = new DateTime(2026, 12, 2, 0, 0, 0, DateTimeKind.Utc) }, RecoveryReason.Saved);
        store.Keep(D(6, strange, 16), strange, RecoveryReason.Saved);
        string State() => string.Join("|", Directory.GetFiles(saves, "*", SearchOption.AllDirectories).Order().Select(f => $"{f} {System.IO.File.GetLastWriteTimeUtc(f).Ticks} {Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.IO.File.ReadAllBytes(f)))}"));
        string before = State();
        var log = new List<string>();
        List<RecoveryEntry> found = SaveScan.Find(saves, a, store, log.Add);
        string Names(IEnumerable<RecoveryEntry> list) => string.Join(" ", list.Select(e => $"{e.World.Decals[0].Name}:{e.Source}:{e.Relation}"));
        check($"scan: everything of this world, newest first, equal ones once ({Names(found.Where(e => e.Time.Year == 2026 && e.World.Decals[0].Name != "d3"))})",
            Names(found.Where(e => e.World.Decals[0].Name != "d3")) == "d4:Autosave:Same d1:Copy:Same d5:OtherSave:Copy d2:GameBackup:Same d8:Copy:Same");
        check("scan: an old file counts in its own folder only", found.Count(e => e.World.Decals[0].Name == "d3") == 1 && !found.Any(e => e.World.Decals[0].Name == "d7"));
        check("scan: nothing of another world, wherever it lies", !found.Any(e => e.World.Decals[0].Name is "d6" or "d9"));
        check("scan: seen from the copy, the original is another save", SaveScan.Find(saves, copy, store, log.Add) is var seen && seen.Single(e => e.World.Decals[0].Name == "d5") is { Source: RecoverySource.MainSave, Relation: WorldRelation.Same }
            && seen.Where(e => e.World.Decals[0].Name is "d1" or "d8").All(e => e.Relation == WorldRelation.Copy) && !seen.Any(e => e.World.Decals[0].Name is "d2" or "d4"));
        check("scan: an unrelated world sees nothing of it", Names(SaveScan.Find(saves, Origin("A", 1234), store, log.Add).Where(e => e.World.Decals[0].Name != "d3")) == "");
        check("scan: the saves are not touched", State() == before);
        check("scan: a scenario of the game is no folder of a save", !SaveScan.IsFolder("$Content:CRF") && !SaveScan.IsFolder("") && !SaveScan.IsFolder("../x") && SaveScan.IsFolder("Concordia Research Facility 8") && SaveScan.IsFolder("A - Copy (2)"));
        check("scan: without a folder of saves the copies still show", SaveScan.Find(null, a, store, log.Add).Count == 2 && SaveScan.Find(Path.Combine(temp, "nowhere"), a, store, log.Add).Count == 2);
    }
}
