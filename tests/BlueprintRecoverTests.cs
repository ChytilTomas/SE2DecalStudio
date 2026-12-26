using System.Text;
using SE2DecalStudio;
using SE2DecalStudio.Content;
using static BlueprintTests;

/// <summary>Phase 7.1: ships that came without their decals. What is offered for them, and what never is. On temporary folders only.</summary>
internal static class BlueprintRecoverTests
{
    private static BareShip Bare(Dictionary<Cell, string> blocks, int number, string name = "Ship", bool suggested = true) =>
        new(number, name, [1, 2, 3], Plan(blocks).Fingerprint, suggested, suggested ? 35 : null);

    private static (BareShip, ShipPlan) Living(Dictionary<Cell, string> blocks, int number, string name = "Ship") => (Bare(blocks, number, name), Plan(blocks));

    public static void Run(Action<string, bool> check, string temp)
    {
        Saves(check);
        Dismissing(check, Path.Combine(temp, "Dismissed"));
        string own = Path.Combine(temp, "Blueprints"), workshop = Path.Combine(temp, "UGCContentCache", "Steam");
        var logged = new List<string>();
        BlueprintScan Scan() => new(() => [(own, RecoverySource.Blueprint), (workshop, RecoverySource.Workshop), (Path.Combine(temp, "nowhere"), RecoverySource.Blueprint)], logged.Add);
        string Put(string where, string folder, byte[]? decals, string? info, int day = 1)
        {
            string at = Directory.CreateDirectory(Path.Combine(where, folder)).FullName;
            File.WriteAllText(Path.Combine(at, "grid.json.vrb"), "the ship");
            if (info != null)
                File.WriteAllText(Path.Combine(at, ".container-info"), info);
            if (decals != null)
            {
                File.WriteAllBytes(Path.Combine(at, SaveScan.FileName), decals);
                File.SetLastWriteTimeUtc(Path.Combine(at, SaveScan.FileName), new DateTime(2026, 12, day, 0, 0, 0, DateTimeKind.Utc));
            }
            return at;
        }
        static string Info(string title) => "{\"$Bundles\":{},\"$Value\":{\"Meta\":{\"UserInfo\":{\"DisplayName\":{\"RawText\":\"shown\"}},\"BaseMetadata\":{\"Id\":null,\"Title\":" + System.Text.Json.JsonSerializer.Serialize(title) + "}}}}";

        // ---- Finding blueprints
        Dictionary<Cell, string> hull = Hull(1, 20), other = Hull(2, 20);
        byte[] three = Pack(Ship(hull, 0, Decal(2), Decal(5, 1), Wrapped(9)));
        Put(own, "Blue Fighter", three, Info("DS Test"), 10);
        Put(own, "Plain", null, Info("DS Plain"));
        Put(own, "Empty", WorldFile.Make(SavedWorld.Empty), Info("Empty"));
        string broken = Put(own, "Broken", three[..^1], Info("Broken"));
        Put(workshop, "3438342527", Pack(Ship(other, 0, Decal(3, 2))), Info("From somebody"), 5);
        string State() => string.Join("|", Directory.GetFiles(temp, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal).Select(f => $"{f} {File.GetLastWriteTimeUtc(f).Ticks} {Convert.ToHexString(File.ReadAllBytes(f)).GetHashCode()}"));
        string before = State();
        BlueprintScan scan = Scan();
        List<DecoratedBlueprint> found = scan.Find();
        check("blueprints: those with decals, by the title that the game shows, with the date of the decals and where they are", found.Count == 2
            && found.Single(b => b.Title == "DS Test") is { Source: RecoverySource.Blueprint, Time.Day: 10, Ships: [{ BlockCount: 120, Kinds: [], Blocks: [] }] } && found.Single(b => b.Title == "From somebody") is { Source: RecoverySource.Workshop, Time.Day: 5 });
        check("blueprints: a decal file that is damaged is left out", logged.Count == 1 && logged[0].Contains("Broken") && logged[0].Contains("damaged"));
        check("blueprints: and that is not said again while it stays the same", scan.Find().Count == 2 && logged.Count == 1);
        check("blueprints: nothing is changed in them", State() == before);
        // Of the same size and date it is taken for the same file: what is known of it stays.
        File.WriteAllBytes(Path.Combine(broken, SaveScan.FileName), three);
        check("blueprints: a file that was changed is read again", scan.Find().Count == 3);
        Directory.Delete(broken, true);
        check("blueprints: one that was deleted is gone", scan.Find().Count == 2);

        string titles = Path.Combine(temp, "Titles");
        string TitleOf(string? info) => BlueprintScan.TitleOf(Put(titles, "Its folder", null, info));
        check("title: without a file the folder's name", TitleOf(null) == "Its folder");
        check("title: what the game shows, else its other name, else the folder's", TitleOf(Info("Miner \"N-M1\" {x}")) == "Miner \"N-M1\" {x}" && TitleOf(Info(" ")) == "shown" && TitleOf("{\"$Value\":{\"Meta\":{\"BaseMetadata\":null}}}") == "Its folder");
        check("title: a file that makes no sense does no harm", new[] { "", "{", "[]", "7", "{\"$Value\":[]}", "{\"$Value\":{\"Meta\":{\"BaseMetadata\":{\"Title\":7}}}}", new string('[', 5000) }.All(i => TitleOf(i) == "Its folder"));
        check("title: nor one that is far too large", TitleOf(Info(new string('x', 5 << 20))) == "Its folder");
        check("title: one line", TitleOf(Info("a\nb\tc")) == "abc");
        check("title: not too long, whoever made the blueprint", TitleOf(Info(new string('x', 5000))) == new string('x', 99) + "…" && TitleOf(Info(new string('x', 100))) == new string('x', 100));
        check("title: and not cut in the middle of a sign", BlueprintScan.Tidy("abc\U0001F680def", 5) == "abc…" && BlueprintScan.Tidy("abc\U0001F680", 5) == "abc\U0001F680" && BlueprintScan.Tidy("\U0001F680bcdef", 5) == "\U0001F680bc…");
        check("title: nothing is nothing", BlueprintScan.Tidy(null) == "" && BlueprintScan.Tidy(" \r\n ") == "");

        // ---- Which ship they fit
        List<RecoveryEntry> Match(params (BareShip, ShipPlan)[] ships) => Scan().Match(ships, Scan().Find());
        string untouched = State();
        RecoveryEntry one = Match(Living(hull, 8375, "Bare")).Single();
        check("match: a ship that is built the same is offered all decals of the blueprint, with its name", one is { WorldName: "DS Test", Source: RecoverySource.Blueprint, Lost: 0, Cut.Count: 0, World: { Decals.Count: 3, Pictures.Count: 2 }, Ship: { Number: 8375, Suggested: true } }
            && one.World.Decals.All(d => d.Grid == 8375) && one.World.Ships[8375].Name == "Bare" && one.World.Grids[8375] is [1, 2, 3]);
        check("match: the decals are new ones, the blueprint keeps its own", one.World.Decals.Select(d => d.Mark).Distinct(ReferenceEqualityComparer.Instance).Count() == 3 && State() == untouched);
        check("match: another ship is offered nothing, also with blocks in the same places", Match(Living(Hull(3, 20), 1)).Count == 0 && Match(Living(Hull(1, 60).ToDictionary(b => b.Key, _ => "same/00"), 1)).Count == 0);
        check("match: a ship without blocks, or none at all, is offered nothing", Match(Living([], 1)).Count == 0 && Match().Count == 0 && Scan().Match([Living(hull, 1)], []).Count == 0);
        Dictionary<Cell, string> changed = new(hull) { [new(2, 0, 0)] = "other/00", [new(3, 0, 0)] = "other/00", [new(5, 0, 0)] = "other/00" };
        RecoveryEntry cut = Match(Living(changed, 7)).Single();
        check("match: of a ship that was changed what still fits, and it says what does not", cut is { World.Decals: [{ Gone.Length: 1 }, { Gone.Length: 0 }], Lost: 1, Elsewhere: 0 } && cut.Cut.SetEquals([0]));
        Dictionary<Cell, string> longer = new(hull);
        foreach (var (cell, kind) in Hull(77, 8))
            longer.Add(cell with { X = cell.X + 20 }, kind);
        check("match: a ship that was built on is still the same", Match(Living(longer, 7)).Single() is { World.Decals.Count: 3, Lost: 0, Cut.Count: 0 });
        check("match: half of a ship is another one", Match(Living(hull.Where(b => b.Key.X < 10).ToDictionary(), 7)).Count == 0);
        check("match: one of the Workshop says so", Match(Living(other, 7)).Single() is { Source: RecoverySource.Workshop, WorldName: "From somebody" });

        RecoveryEntry[] two = [.. Match(Living(hull, 11), Living(other, 12), Living(hull, 13))];
        check("match: each ship gets its own", two.Select(e => (e.Ship!.Number, e.WorldName)).SequenceEqual([(11, "DS Test"), (12, "From somebody"), (13, "DS Test")])
            && two.SelectMany(e => e.World.Decals).Select(d => d.Mark).Distinct(ReferenceEqualityComparer.Instance).Count() == 7 && two.Select(e => e.ContentId).Distinct().Count() == 3);

        Dictionary<Cell, string> small = Hull(5, 4), smallChanged = new(small) { [new(3, 5, 0)] = "other/00" };
        Put(own, "Small", Pack(Ship(small, 0, Decal(1))), Info("Small"), 1);
        check("match: a small ship has to be exactly the same: many are nearly", small.Count == 24 && Match(Living(small, 7)).Single().WorldName == "Small" && Match(Living(smallChanged, 7)).Count == 0);

        Dictionary<Cell, string> wheel = Hull(4, 1, 3), docked = Hull(6, 30);
        SavedDecal onWheel = Decal(0, 2) with { Blocks = [[0, 0, 0], [0, 1, 0]] };
        Put(own, "Car", Pack(Ship(Hull(9, 20), 0, Decal(2)), Ship(wheel, 20, onWheel), Ship(docked, 50, Decal(3, 1), Decal(4, 1))), Info("Car"), 1);
        check("match: a large ship that was docked is known by itself, with its own decals, and how many more there are", Match(Living(docked, 7)).Single() is { WorldName: "Car", World.Decals.Count: 2, Lost: 0, Elsewhere: 2 });
        check("match: a small part is not, it proves nothing alone", Match(Living(wheel, 7)).Count == 0);

        // ---- Several blueprints for one ship
        string many = Path.Combine(temp, "Many");
        var all = new BlueprintScan(() => [(many, RecoverySource.Blueprint)], logged.Add);
        string Names(string ship, Dictionary<Cell, string> blocks) => string.Join(", ", all.Match([Living(blocks, 7, ship)], all.Find()).Select(e => e.WorldName));
        Put(many, "1", Pack(Ship(longer, 0, Decal(2))), Info("Longer"), 28);
        Put(many, "2", Pack(Ship(hull, 0, Decal(2))), Info("Old"), 1);
        Put(many, "3", Pack(Ship(hull, 0, Decal(5))), Info("New"), 20);
        Put(many, "4", Pack(Ship(hull, 0, Decal(8))), Info("Mine"), 5);
        check($"several: exactly the same ship first, then the one with the ship's name, then the newest ({Names("Mine", hull)})", Names("Mine", hull) == "Mine, New, Old");
        check("several: the same decals only once", all.Match([Living(hull, 7)], all.Find()).Select(e => e.ContentId).Distinct().Count() == 3);
        for (int i = 0; i < 12; i++)
            Put(many, "m" + i, Pack(Ship(hull, 0, Decal(2 + i, 3))), Info("More " + i), 2);
        check("several: at most eight", all.Match([Living(hull, 7)], all.Find()).Count == 8);

        // Of a large ship only some blocks are compared one by one: here none of those is another one.
        Dictionary<Cell, string> large = Hull(1, 120), nearly = large.Keys.Select(c => new Dictionary<Cell, string>(large) { [c] = "other/00" }).First(s => Plan(s).Sketch().AsSpan().SequenceEqual(Plan(large).Sketch()));
        string big = Path.Combine(temp, "Large");
        Put(big, "1", Pack(Ship(large, 0, Decal(2))), Info("Same"), 1);
        Put(big, "2", Pack(Ship(nearly, 0, Decal(5))), Info("Nearly"), 28);
        Put(big, "3", Pack(Ship(Hull(9, 120), 0, Decal(2))), Info("Another ship"), 28);
        var told = new List<string>();
        var few = new BlueprintScan(() => [(big, RecoverySource.Blueprint)], told.Add);
        List<DecoratedBlueprint> some = few.Find();
        File.Delete(some.Single(b => b.Title == "Another ship").File);
        string order = string.Join(", ", few.Match([Living(large, 7)], some).Select(e => e.WorldName));
        check($"several: one that is only nearly the same comes after the same one, also if only the fingerprint tells ({order})", order == "Same, Nearly");
        check("several: that of another ship is not even opened", some.Count == 3 && told.Count == 0);
        File.Delete(some.Single(b => b.Title == "Same").File);
        check("several: one that is gone meanwhile does not stop the others", few.Match([Living(large, 7)], some).Single().WorldName == "Nearly" && told.Count == 1);
        Put(big, "4", Pack(Ship(large, 0, Decal(2))), Info("Fourth"), 1);
        var anew = new BlueprintScan(() => [(big, RecoverySource.Blueprint)], told.Add);
        using (new FileStream(some.Single(b => b.Title == "Nearly").File, FileMode.Open, FileAccess.Read, FileShare.None))
            check("several: nor does one that something else is using", anew.Find().Single().Title == "Fourth");
        check("several: which is found the next time", anew.Find().Count == 2);

        // ---- Many versions of a blueprint
        string versions = Path.Combine(temp, "Versions");
        var series = new BlueprintScan(() => [(versions, RecoverySource.Blueprint)], logged.Add);
        for (int i = 0; i < 30; i++)
        {
            // Built on a little from version to version, the decals stayed.
            var built = new Dictionary<Cell, string>(hull);
            for (int x = 0; x < i; x++)
                built.Add(new(100 + x, 0, 0), "new/00");
            Put(versions, "v" + i, Pack(Ship(built, 0, Decal(2), Decal(5, 1))), Info("Miner v" + i), 1 + i % 28);
        }
        List<DecoratedBlueprint> known = series.Find();
        // Only the one that is most like the ship is opened again: the others could not even be.
        foreach (string folder in Directory.GetDirectories(versions).Where(f => Path.GetFileName(f) != "v0"))
            Directory.Delete(folder, true);
        check("versions: of those with the same decals only the best one is opened", known.Count == 30 && series.Match([Living(hull, 7)], known).Single() is { WorldName: "Miner v0", World.Decals.Count: 2 } && logged.Count == 1);
        // The same decals, but in one of them another block was under the first when it was saved.
        Dictionary<Cell, string> under = new(hull) { [new(2, 0, 0)] = "other/00", [new(3, 0, 0)] = "other/00" }, beside = new(hull) { [new(12, 1, 0)] = "other/00", [new(13, 1, 0)] = "other/00", [new(14, 1, 0)] = "other/00" };
        Put(versions, "v0", Pack(Ship(under, 0, Decal(2), Decal(5, 1))), Info("Under"), 5);
        Put(versions, "v1", Pack(Ship(beside, 0, Decal(2), Decal(5, 1))), Info("Beside"), 5);
        string both = string.Join(", ", series.Match([Living(hull, 7)], series.Find()).Select(e => $"{e.WorldName}: {e.World.Decals.Count} of {e.World.Decals.Count + e.Lost}"));
        check($"versions: with other blocks under them they are not the same ({both})", both == "Under: 1 of 2, Beside: 2 of 2");

        // ---- What is on the ship already
        SavedDecal[] now = [.. one.World.Decals];
        SavedDecal elsewhere = Decal(2, grid: 1);
        DecalFit[]? Judged(RecoveryEntry entry, params SavedDecal[] here) => BlueprintScan.Judge(entry, here)?.Select(f => f.Fit).ToArray();
        check("judge: a ship without decals can have all of them, whatever is on others", Judged(one, elsewhere) is [DecalFit.Fits, DecalFit.Fits, DecalFit.Fits] && Judged(cut) is [DecalFit.Partly, DecalFit.Fits]);
        check("judge: never the same decal twice", Judged(one, now[1], elsewhere) is [DecalFit.Fits, DecalFit.Here, DecalFit.Fits] && Judged(one, now[1] with { Gone = [0] }) is [_, DecalFit.Here, _]);
        check("judge: with all of them there nothing is offered", Judged(one, now) == null && Judged(one, [.. now.Select(d => d.Anew([]))]) == null);
        check("judge: nor for a ship with other decals: one of these can have been moved", Judged(one, now[0] with { Position = [9, 9, 9] }) == null && Judged(one, Decal(12, 3, grid: 8375)) == null && Judged(one, now[1], Decal(12, 3, grid: 8375)) == null);
        check("judge: only for decals of a blueprint", BlueprintScan.Judge(one with { Ship = null }, []) == null);

        // ---- Large
        var time = System.Diagnostics.Stopwatch.StartNew();
        for (int i = 0; i < 40; i++)
            Put(many, "large" + i, Pack(Ship(Hull(100 + i, 300), 0, [.. Enumerable.Range(0, 30).Select(x => Decal(x * 3, x % 4))])), Info("Large " + i), 2);
        long made = time.ElapsedMilliseconds;
        List<DecoratedBlueprint> lots = all.Find();
        long read = time.ElapsedMilliseconds - made;
        int fits = all.Match(Enumerable.Range(0, 20).Select(i => Living(Hull(100 + i % 2, 300), 1000 + i)), lots).Count;
        check($"large: {lots.Count} blueprints are read in {read} ms, 20 ships compared with them in {time.ElapsedMilliseconds - made - read} ms", fits == 20 && time.ElapsedMilliseconds - made < 5000);
        check("nothing else went wrong", logged.Count == 1);
    }

    private static void Saves(Action<string, bool> check)
    {
        SavedWorld some = SafetyTests.World(SafetyTests.Decal(3, 1)), noted = WorldFile.Read(WorldFile.Make(some with { LastShip = 8374, Suggested = [8375, 8380] }), out _);
        check("save: which ships there were, and which are not decided about", noted is { LastShip: 8374, Decals.Count: 1 } && noted.Suggested.SequenceEqual([8375, 8380]));
        SavedWorld bare = WorldFile.Read(WorldFile.Make(SavedWorld.Empty with { LastShip = -1 }), out _);
        check("save: also for a world without decals or ships", bare is { LastShip: -1, Suggested.Count: 0 });
        byte[] without = WorldFile.Make(some);
        check("save: a file that does not say it is read as not known", WorldFile.Read(without, out _) is { LastShip: null, Suggested.Count: 0 });
        check("save: and is the same as before, also in a blueprint", !Encoding.UTF8.GetString(without).Contains("LastShip") && !Encoding.UTF8.GetString(without).Contains("Suggested")
            && !Encoding.UTF8.GetString(Pack(Ship(Hull(1, 20), 0, Decal(2)))).Contains("LastShip"));
        check("save: a recovery copy is the same one, whatever was noted", some.ContentId() == (some with { LastShip = 5, Suggested = [6] }).ContentId());
    }

    private static void Dismissing(Action<string, bool> check, string folder)
    {
        string path = Path.Combine(folder, "deeper", "dismissed.json");
        var logged = new List<string>();
        WorldOrigin world = new() { World = Guid.NewGuid(), Folder = "A" }, copy = world.Copied("B"), another = new() { World = Guid.NewGuid() };
        var dismissed = new Dismissed(path, logged.Add);
        check("dismissed: nothing at first, and no file for it", !dismissed.Contains(world, 5, "f") && !Directory.Exists(folder));
        dismissed.Add(world, 5, "f");
        dismissed.Add(world, 6, "g");
        bool Same(Dismissed d) => d.Contains(world, 5, "f") && d.Contains(world, 6, "g") && !d.Contains(world, 7, "f") && !d.Contains(another, 5, "f");
        check("dismissed: a ship of this world, no other one", Same(dismissed));
        check("dismissed: it is known the next time", Same(new Dismissed(path, logged.Add)) && Directory.GetFiles(Path.GetDirectoryName(path)!).Length == 1);
        check("dismissed: not another ship that got its number after an older save was opened", !dismissed.Contains(world, 5, "other"));
        dismissed.Add(world, 5, "h");
        check("dismissed: if that one is dismissed too, both are known", dismissed.Contains(world, 5, "h") && Same(dismissed));
        check("dismissed: in a copy of the world the same ship, but not another one that has its number there", dismissed.Contains(copy, 5, "f") && !dismissed.Contains(copy, 5, "other"));
        for (int i = 0; i < 1200; i++)
            if (i % 100 == 0 || i > 1190)
                dismissed.Add(another, i, "x");
        dismissed.Add(world, 5, "f");
        check("dismissed: twice is once", File.ReadAllText(path).Split("\"f\"").Length == 2);
        File.WriteAllText(path, "[" + string.Join(",", Enumerable.Range(0, 1000).Select(i => $"{{\"World\":\"{world.World}\",\"Number\":{i},\"Fingerprint\":\"f\"}}")) + "]");
        var full = new Dismissed(path, logged.Add);
        full.Add(world, 5000, "f");
        check("dismissed: the oldest go when there are too many", new Dismissed(path, logged.Add) is var read && !read.Contains(world, 0, "f") && read.Contains(world, 1, "f") && read.Contains(world, 5000, "f"));
        check("dismissed: so far without a complaint", logged.Count == 0);
        foreach (string bad in new[] { "", "{", "[{}]", "[null]", "{\"a\":1}", "null" })
        {
            File.WriteAllText(path, bad);
            var again = new Dismissed(path, logged.Add);
            check($"dismissed: a damaged file starts anew ({bad})", !again.Contains(world, 5, "f"));
            again.Add(world, 5, "f");
            check("dismissed: and works again", new Dismissed(path, logged.Add).Contains(world, 5, "f"));
        }
        File.WriteAllText(folder + "2", "a file where the folder should be");
        logged.Clear();
        var refused = new Dismissed(Path.Combine(folder + "2", "dismissed.json"), logged.Add);
        refused.Add(world, 5, "f");
        check("dismissed: a disk that refuses does no harm, it holds until the game is closed", refused.Contains(world, 5, "f") && logged.Count == 1);
    }
}
