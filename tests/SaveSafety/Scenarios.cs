using Keen.VRage.Library.Threading;
using Keen.Game2.Simulation.RuntimeSystems.Saves;
using Keen.VRage.Core.Worlds;
using Keen.VRage.Library.Filesystem;
using Keen.VRage.Library.Filesystem.StorageManagers;
using SE2DecalStudio.Content;
using Meta = Keen.VRage.Core.Worlds.WorldSessionSaveGameMetaData;
using World = Keen.VRage.Library.Filesystem.StorageManagers.Container<Keen.VRage.Core.Worlds.WorldSessionSaveGameMetaData>;
static class Scenarios
{
    const string Ours = "decalstudio.vrb", Game = "sessioncomponents.vrb";
    static string _root = ""; static int _bad; internal static int Bad => _bad;
    internal static T W<T>(Keen.VRage.Library.Threading.Task<T> t) { if (!t.WaitBlocking(TimeSpan.FromSeconds(20), out T r)) throw new TimeoutException(); return r; }
    internal static void W(Keen.VRage.Library.Threading.Task t) { if (!t.WaitBlocking(TimeSpan.FromSeconds(20))) throw new TimeoutException(); }
    static string Dir(string w) => Path.Combine(_root, "AppData", "SaveGames", w);
    static byte[] File_(int n) { using var m = new MemoryStream(); byte[] png = new byte[100];
        WorldFile.Write(m, new SavedWorld(Enumerable.Range(0, n).Select(i => new SavedDecal { Grid = 1, Asset = "x", Name = "d" + i, Position = [0,0,0], Orientation = [0,0,0,1], Size = [1,1,1], Front = 1, FalloffZ = 1, FalloffAngle = 1 }).ToList(), new Dictionary<int,double[]>(), new Dictionary<string,byte[]>{["x"]=png})); return m.ToArray(); }
    static void Put(World c, string name, byte[] data) { IFileSystem fs = W(c.GetLocalFileSystemAsync()); if (fs.FileExists(name)) fs.DeleteFile(name); using Stream s = fs.Open(name, FileMode.Create, FileAccess.Write); s.Write(data); }
    internal static SavedWorld Decals(int n) => WorldFile.Read(File_(n), out _);
    static string Base() => ((RootFileSystem)typeof(StorageManager).GetField("_files", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(FileSystem.AppData)!).GetBasePath()!;     // as WorldStore.Saves does
    static WorldOrigin OriginIn(string folder) => DecalFile.Examine(File.ReadAllBytes(Path.Combine(Dir(folder), Ours))).World!.Origin!;
    static int _n;
    /// what WorldStore.Save does, without the game's session
    static void SavePlugin(string world, int decals, WorldOrigin origin, RecoveryStore copies) { World c = W(SaveHelper.GetOrCreateSaveAsync(new ContainerId(world))); origin = origin with { Saved = DateTime.UtcNow };
        if (DecalFile.Examine(DecalFile.Load(Path.Combine(Dir(world), Ours))).World is { Decals.Count: > 0 } old) copies.Keep(old, old.Origin ?? origin, RecoveryReason.BeforeReplacing);
        Put(c, Game, System.Text.Encoding.UTF8.GetBytes("game " + ++_n)); Put(c, Ours, WorldFile.Make(Decals(decals) with { Origin = origin })); W(c.CommitAsync(new Meta { DisplayName = world, SaveGameCreationTimeInTicks = DateTime.UtcNow.Ticks }));
        if (decals > 0) copies.Keep(Decals(decals), origin, RecoveryReason.Saved); Thread.Sleep(5); }
    /// opened by the game like a backup: our file in it, and when it was made
    static (DecalFile Own, DateTime Saved, string Id) Open(World parent, string slot) {
        World t = W(W(AppDataStorageManager.Instance.TryGetBackupAsync(parent, new BackupId(Path.Combine(".autosaves", Path.GetFileName(slot))) { ContainerId = parent.Id }))!.Value.PromoteToContainerAsync());
        IFileSystem fs = W(t.GetLocalFileSystemAsync()); byte[]? file = null; if (fs.FileExists(Ours)) { using Stream s = fs.OpenRead(Ours); using var m = new MemoryStream(); s.CopyTo(m); file = m.ToArray(); }
        var result = (DecalFile.Examine(file), new DateTime(t.Meta.SaveGameCreationTimeInTicks, DateTimeKind.Utc), t.Id.ToString()); W(t.RollbackAsync()); return result; }
    /// decals: null = plugin not there
    static void Save(string world, int? decals) { World c = W(SaveHelper.GetOrCreateSaveAsync(new ContainerId(world)));
        Put(c, Game, System.Text.Encoding.UTF8.GetBytes("game " + ++_n)); if (decals is { } d) Put(c, Ours, File_(d)); W(c.CommitAsync(new Meta { DisplayName = world })); Thread.Sleep(5); }
    static string Look(string folder) { string p = Path.Combine(folder, Ours); return File.Exists(p) ? WorldFile.Read(File.ReadAllBytes(p), out _).Decals.Count + " decals" : "no file"; }
    static IEnumerable<string> Sub(string w, string s) => Directory.Exists(Path.Combine(Dir(w), s)) ? Directory.GetDirectories(Path.Combine(Dir(w), s)).OrderBy(x => x.Length).ThenBy(x => x) : [];
    static string Backups(string w) => string.Join(", ", Sub(w, ".backups").Select(Look));
    internal static void Is(string what, string got, string want) { bool ok = got == want; if (!ok) _bad++; Console.WriteLine($"{(ok ? "ok  " : "BAD ")} {what}: {got}{(ok ? "" : $"   (expected {want})")}"); }
    static World Autosave(string world, int? decals)       // as WorldSessionComponent.WriteAutosaveAsync does
    {
        World parent = W(SaveHelper.TryGetSaveAsync(new ContainerId(world)))!.Value;
        World temp = W(SaveHelper.GetOrCreateSaveAsync(new ContainerId(AutosaveSlots.GetTempContainerName(world))));
        Put(temp, Game, System.Text.Encoding.UTF8.GetBytes("game " + ++_n)); if (decals is { } d) Put(temp, Ours, File_(d));
        W(temp.CommitAsync(new Meta { DisplayName = world, SaveGameCreationTimeInTicks = DateTime.UtcNow.Ticks }, true));
        W(AutosaveSlots.CreateAutosaveFromContainerAsync(parent, temp)); foreach (string f in Directory.GetFiles(Dir(AutosaveSlots.GetTempContainerName(world)))) File.Delete(f);   // the game deletes this folder
        return parent;
    }
    // Without watchers for changes made by others: there are none here.
    static object Native => typeof(Keen.VRage.Library.Utils.Singleton<>).MakeGenericType(typeof(FileSystem).Assembly.GetType("Keen.VRage.Library.Filesystem.NativeFileSystem")!)
        .GetProperty("Instance", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic)!.GetValue(null)!;
    internal static IFileSystem Files(string n) { Directory.CreateDirectory(Path.Combine(_root, n)); return new LocalFileSystem(Path.Combine(_root, n), (IFileSystem)Native); }
    /// <summary>The game's storage on an empty folder.</summary>
    public static void Start(string root)
    {
        _root = root;
        // What the plugin itself writes stays in there, too: its folder is where its log is.
        typeof(SE2Core.Log).GetProperty("Path")!.GetSetMethod(true)!.Invoke(null, [Path.Combine(root, "DecalStudio", "test.log")]);
        Keen.VRage.Library.Utils.Singleton<Keen.VRage.Library.Reflection.MetadataManager>.Instance.PushContext(typeof(FileSystem).Assembly, typeof(SaveHelper).Assembly);
        FileSystem.Init(true);
        FileSystem f = Keen.VRage.Library.Utils.Singleton<FileSystem>.Instance;
        f.InitAppData(new RootPathSetup(Files("AppData"))); f.InitTemp(new RootPathSetup(Files("Temp")));
        FileSystem.AppData.RegisterContainerType<Meta>("SaveGames", false, new MaxCountBackupPolicy(5));      // as GameAppComponent does
    }

    public static int All()
    {
        Console.WriteLine("-- 1 normal save without the plugin");
        Save("A", 3); Save("A", null);
        Is("main save", Look(Dir("A")), "3 decals"); Is("game's own file is new", File.ReadAllText(Path.Combine(Dir("A"), Game)), "game 2"); Is("backup", Backups("A"), "3 decals");
        Console.WriteLine("-- 2 many saves without the plugin");
        for (int i = 0; i < 8; i++) Save("A", null);
        Is("main save", Look(Dir("A")), "3 decals"); Is("backups", Backups("A"), "3 decals, 3 decals, 3 decals, 3 decals, 3 decals");
        Console.WriteLine("-- 3 save under a new name without the plugin");
        Save("A copy", null);
        Is("new save", Look(Dir("A copy")), "no file"); Is("old save", Look(Dir("A")), "3 decals");
        Console.WriteLine("-- 4 duplicated in the load menu");
        W(SaveHelper.DuplicateSave(W(SaveHelper.TryGetSaveAsync(new ContainerId("A")))!.Value, "A dup", new ContainerId("A dup"), FileSystem.AppData.Lifetime));
        Is("duplicate", Look(Dir("A dup")), "3 decals");
        Console.WriteLine("-- 5 a backup is opened");
        World a = W(SaveHelper.TryGetSaveAsync(new ContainerId("A")))!.Value; string first = Path.GetFileName(Sub("A", ".backups").First());
        var b = W(AppDataStorageManager.Instance.TryGetBackupAsync(a, new BackupId(Path.Combine(".backups", first)) { ContainerId = a.Id }))!.Value;
        World p = W(b.PromoteToContainerAsync()); Is("opened backup", W(p.GetLocalFileSystemAsync()).FileExists(Ours) ? "has the file" : "no file", "has the file"); W(p.RollbackAsync());
        Console.WriteLine("-- 6 autosaves without the plugin");
        Save("B", 3); World m = Autosave("B", null);
        Is("autosave", string.Join(", ", Sub("B", ".autosaves").Select(Look)), "no file"); Is("main save", Look(Dir("B")), "3 decals"); Is("backups", Backups("B"), "");
        Console.WriteLine("-- 7 that autosave is continued with the plugin, then saved (up to Phase 5: no file = no decals)");
        string slot = Path.GetFileName(Sub("B", ".autosaves").Last());
        World s = W(W(AppDataStorageManager.Instance.TryGetBackupAsync(m, new BackupId(Path.Combine(".autosaves", slot)) { ContainerId = m.Id }))!.Value.PromoteToContainerAsync());
        bool there = W(s.GetLocalFileSystemAsync()).FileExists(Ours); W(s.RollbackAsync()); Is("opened autosave", there ? "has the file" : "no file", "no file");
        Save("B", 0);
        Is("main save: DECALS OVERWRITTEN", Look(Dir("B")), "0 decals"); Is("backups still have them", Backups("B"), "3 decals");
        for (int i = 0; i < 4; i++) Save("B", 0);
        Is("after 5 saves in all", Backups("B"), "3 decals, 0 decals, 0 decals, 0 decals, 0 decals");
        Save("B", 0); Is("after 6 saves: LAST COPY GONE", Backups("B"), "0 decals, 0 decals, 0 decals, 0 decals, 0 decals");
        Console.WriteLine("-- 8 the same with the rules of Phase 5.1: the plugin's own code decides, the game's code stores");
        string saves = Path.Combine(Base(), "SaveGames");
        Is("the game says where its saves are", Directory.Exists(Path.Combine(saves, "A")) ? "yes" : "no", "yes");
        var copies = new RecoveryStore(Path.Combine(_root, "Recovery"), () => new(), Console.WriteLine);
        var w = new WorldOrigin { World = Guid.NewGuid(), Game = Guid.NewGuid(), Seed = 5, Name = "C", Folder = "C" };
        SavePlugin("C", 3, w, copies); World c = Autosave("C", null);
        var (own, opened, _) = Open(c, Sub("C", ".autosaves").Last());
        DecalFile main = DecalFile.Examine(DecalFile.Load(SaveScan.MainFile(saves, "C")));
        LoadDecision Decide(DecalFile o, DecalFile m, DateTime at, int copiesThere) => LoadDecision.Make(new() { Own = o.State, OpenedSaved = at, IsCopyOfMain = true, Main = m.State, MainSaved = SaveScan.SavedAt(m.World, SaveScan.MainFile(saves, "C")), MainRelation = SaveScan.InOwnFolder(m.World?.Origin, w), Copies = copiesThere });
        Is("autosave without decals, main save with 3", Decide(own, main, opened, 1).Action.ToString(), "UseMain");
        SavePlugin("C", 3, w, copies);
        Is("after continuing and saving", Look(Dir("C")), "3 decals");
        Console.WriteLine("-- 9 all decals removed on purpose, then an autosave without the plugin");
        SavePlugin("C", 0, w, copies); c = Autosave("C", null);
        (own, opened, _) = Open(c, Sub("C", ".autosaves").Last()); main = DecalFile.Examine(DecalFile.Load(SaveScan.MainFile(saves, "C")));
        Is("they stay removed", Decide(own, main, opened, copies.List().Count).ToString(), new LoadDecision(LoadAction.StartEmpty).ToString());
        Console.WriteLine("-- 10 the game drops its last backup with decals");
        for (int i = 0; i < 7; i++) SavePlugin("C", 0, w, copies);
        Is("backups of the game", Backups("C"), "0 decals, 0 decals, 0 decals, 0 decals, 0 decals");
        Is("recovery copies", string.Join(", ", copies.List().Select(h => h.Decals)), "3");
        Is("one of them opened", copies.Open(copies.List()[0], out int lost).Decals.Count + " decals, " + lost + " lost", "3 decals, 0 lost");
        Console.WriteLine("-- 11 an autosave from before the decals is opened later");
        SavePlugin("D", 0, w with { World = Guid.NewGuid(), Folder = "D", Name = "D" }, copies); World d = Autosave("D", null); Thread.Sleep(6000);
        SavePlugin("D", 2, w with { World = Guid.NewGuid(), Folder = "D", Name = "D" }, copies);
        (own, opened, _) = Open(d, Sub("D", ".autosaves").Last()); main = DecalFile.Examine(DecalFile.Load(SaveScan.MainFile(saves, "D")));
        Is("nothing is brought back by itself", LoadDecision.Make(new() { Own = own.State, OpenedSaved = opened, IsCopyOfMain = true, Main = main.State, MainSaved = main.World!.Origin!.Saved }).Action.ToString(), "Hold");
        Console.WriteLine("-- 12 duplicated by the game, and a folder renamed by hand");
        SavePlugin("E", 4, w with { World = Guid.NewGuid(), Folder = "E", Name = "E" }, copies);
        W(SaveHelper.DuplicateSave(W(SaveHelper.TryGetSaveAsync(new ContainerId("E")))!.Value, "E dup", new ContainerId("E dup"), FileSystem.AppData.Lifetime));
        WorldOrigin e = OriginIn("E"); WorldOrigin Enter(string folder) => WorldOrigin.Enter(OriginIn(folder), w with { World = Guid.Empty, Folder = folder, Name = folder }, (f, n) => DecalFile.Examine(DecalFile.Load(SaveScan.MainFile(saves, f))).World?.Origin?.World == n);
        Is("the duplicate", $"{Enter("E dup").To(e)}, {(Enter("E dup").World == e.World ? "same" : "own")} number", "Copy, own number"); Is("the original", Enter("E").To(e).ToString(), "Same");
        Directory.CreateDirectory(Dir("F")); foreach (string f1 in Directory.GetFiles(Dir("E"))) File.Move(f1, Path.Combine(Dir("F"), Path.GetFileName(f1)));
        Is("the renamed one", Enter("F").To(e).ToString(), "Same");
        Console.WriteLine("-- 13 a save that is stopped before it ends");
        SavePlugin("G", 2, w, copies); World g = W(SaveHelper.TryGetSaveAsync(new ContainerId("G")))!.Value;
        Put(g, Ours, WorldFile.Make(Decals(1))[..90]); Is("before the game takes it over", Look(Dir("G")), "2 decals"); W(g.RollbackAsync()); Is("after", Look(Dir("G")), "2 decals");
        return _bad;
    }
}
