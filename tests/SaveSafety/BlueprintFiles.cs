using System.Reflection;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using HarmonyLib;
using Keen.Game2.Client.GameSystems.Blueprints;
using Keen.Game2.Client.GameSystems.Worlds;
using Keen.Game2.Simulation.RuntimeSystems.Serialization;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.Core.Services;
using Keen.VRage.Core.Worlds;
using Keen.VRage.DCS.ObjectBuilders;
using Keen.VRage.Library.Diagnostics;
using Keen.VRage.Library.Filesystem;
using Keen.VRage.Library.Filesystem.StorageManagers;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Utils;
using Keen.VRage.Library.Utils.Cloning;
using SE2DecalStudio.Content;
using GameTask = Keen.VRage.Library.Threading.Task;
using Folder = Keen.VRage.Library.Filesystem.StorageManagers.Container<Keen.Game2.Client.GameSystems.Blueprints.BlueprintMetadata>;
using static Scenarios;

/// <summary>
/// What the game does with a decal file inside a blueprint, and what the plan for blueprints relies on.
/// The game's own blueprint and storage classes on the same empty temporary folder. Nothing goes to Steam: only the copying before and after it is run.
/// </summary>
static class BlueprintFiles
{
    const string Ours = "decalstudio.vrb", Ship = "grid.json.vrb", Snapshot = "snapshot.vrb";
    static string _root = "";
    internal static readonly object Lifetime = new();

    internal static string Dir(string name) => Path.Combine(_root, "AppData", "Blueprints", name);
    internal static string Files(string dir) => string.Join(", ", Directory.GetFiles(dir, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(dir, f).Replace('\\', '/')).Where(f => !f.StartsWith(".backups")).Order(StringComparer.Ordinal));
    static string Sum(string file) => File.Exists(file) ? Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file)), 0, 4) : "-";
    static string Decals(string folder) => DecalFile.Examine(DecalFile.Load(Path.Combine(Dir(folder), Ours))) is { World: { } w } ? w.Decals.Count + " decals" : "none";
    static byte[] Bytes(string text) => System.Text.Encoding.UTF8.GetBytes(text);

    /// <summary>The way the game writes a ship and its snapshot: the .vrb file, and an older one without it is deleted.</summary>
    static void Write(Folder c, string name, byte[] data)
    {
        using var files = new FileContainerAdapter<BlueprintMetadata>(c);
        using Stream s = W(files.OpenWriteStream(name));
        s.Write(data);
    }

    internal static byte[]? Read(Folder c, string name)
    {
        using var files = new FileContainerAdapter<BlueprintMetadata>(c);
        using Stream? s = W(files.TryOpenReadStream(name));
        if (s == null)
            return null;
        using var m = new MemoryStream();
        s.CopyTo(m);
        return m.ToArray();
    }

    internal static Folder Open(string name) => W(FileSystem.AppData.TryGetContainer<BlueprintMetadata>(new ContainerId(name)))!.Value;

    /// <summary>The game's own writer, as its menus use it for a new name, a new description or another ship.</summary>
    internal static BlueprintWriter Writer(Folder c)
    {
        var none = default(BlueprintCallbackHandlers) with { OnCommited = _ => { } };
        IUGCArbiterService steam = DispatchProxy.Create<IUGCArbiterService, NoSteam>();
        var version = (VersionExt)RuntimeHelpers.GetUninitializedObject(typeof(VersionExt));
        var blueprint = new Blueprint(steam, version, c, none, (BlueprintConfiguration)RuntimeHelpers.GetUninitializedObject(typeof(BlueprintConfiguration)),
            (UGCConfiguration)RuntimeHelpers.GetUninitializedObject(typeof(UGCConfiguration)), null!, Lifetime);
        return new BlueprintWriter(blueprint, steam, version, none);
    }

    public class NoSteam : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? method, object?[]? args) =>
            method!.ReturnType is { IsValueType: true } t && t != typeof(void) ? Activator.CreateInstance(t) : null;
    }

    /// <summary>The game's tasks only take objects of types that it knows.</summary>
    static void LetTasksLiveAsLongAs(Type type)
    {
        const BindingFlags any = BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        Assembly library = typeof(FileSystem).Assembly;
        Type known = library.GetType("Keen.VRage.Library.Threading.LifetimeAdapterIndexer")!;
        var adapters = (System.Collections.IDictionary)known.GetField("_adapters", any)!.GetValue(known.BaseType!.GetProperty("Instance", any)!.GetValue(null))!;
        adapters[type] = Activator.CreateInstance(library.GetType("Keen.VRage.Library.Threading.DefaultLifetimeAdapter")!, true);
    }

    static SavedWorld Set(int count) => Scenarios.Decals(count);

    /// <summary>The game's blueprints, in the folder of <see cref="Scenarios.Start"/>.</summary>
    public static void Start(string root)
    {
        _root = root;
        Singleton<Keen.VRage.Library.Reflection.MetadataManager>.Instance.PushContext(typeof(EntityObjectBuilder).Assembly, typeof(EntityBundle).Assembly, typeof(CubeGridCoords).Assembly, typeof(Blueprint).Assembly);
        LetTasksLiveAsLongAs(typeof(NoSteam));
        Log.Default = (Log)Activator.CreateInstance(typeof(Log), BindingFlags.Instance | BindingFlags.NonPublic, null, ["test", new MemoryStream(), true, true, true], null)!;     // the game writes into it when something fails
        Singleton<FileSystem>.Instance.InitContent(new RootPathSetup(Scenarios.Files("Content")));      // is told when a folder is closed
        FileSystem.AppData.RegisterContainerType<BlueprintMetadata>("Blueprints", false, new MaxCountBackupPolicy(5));       // as GameAppComponent does
    }

    public static int All(string root)
    {
        Console.WriteLine("\n== Blueprints ==\n-- 1 a decorated ship is saved: three files in one go");
        Folder c = W(FileSystem.AppData.CreateContainer<BlueprintMetadata>(new ContainerId("Ship")));
        Write(c, "grid.json", Bytes("ship 1")); Write(c, "snapshot", Bytes("snap 1")); Write(c, "decalstudio", WorldFile.Make(Set(3)));
        Is("nothing to be seen before it is confirmed", File.Exists(Path.Combine(Dir("Ship"), Ours)) ? "there" : "not there", "not there");
        BlueprintWriter w = Writer(c); w.UserInfo.DisplayName = "Ship"; W(w.CommitAsync());
        Is("files", Files(Dir("Ship")), $".container-info, {Ours}, {Ship}, {Snapshot}"); Is("in it", Decals("Ship"), "3 decals");
        string first = Sum(Path.Combine(Dir("Ship"), Ours));

        Console.WriteLine("-- 2 the game opens it: it looks for its own two names only");
        c = Open("Ship");
        FileHandle? found = W(EntityContainerAccessors.TryFindFileAsync(c, "grid.json", Lifetime));
        Is("the ship is found", found is { } f ? Path.GetFileName(f.ToString()!) : "no", Ship);
        Is("the ship is what was saved", System.Text.Encoding.UTF8.GetString(Read(c, "grid.json")!), "ship 1");
        Is("ours is read the same way", DecalFile.Examine(Read(c, "decalstudio")).World!.Decals.Count + "", "3");

        Console.WriteLine("-- 3 without the plugin: new name and description, a screenshot, an icon");
        w = Writer(c); w.UserInfo.DisplayName = "Ship B"; w.UserInfo.Summary = "new text";
        using (Stream s = W(w.CreateNewScreenshotFileAsync()).Open(FileMode.Create, FileAccess.Write, FileShare.None)) s.Write([1]);
        using (Stream s = W(w.GetIconFileAsync()).Open(FileMode.Create, FileAccess.Write, FileShare.None)) s.Write([1]);
        W(w.CommitAsync());
        Is("ours is untouched", Sum(Path.Combine(Dir("Ship"), Ours)), first); Is("the new name", Open("Ship").Meta.BaseMetadata!.Value.Title, "Ship B");

        Console.WriteLine("-- 4 the ship is replaced");
        string ship = Sum(Path.Combine(Dir("Ship"), Ship));
        c = Open("Ship"); w = Writer(c); Write(c, "grid.json", Bytes("ship 2")); Write(c, "decalstudio", WorldFile.Make(Set(5))); W(w.DiscardAsync());
        Is("discarded: the ship", Sum(Path.Combine(Dir("Ship"), Ship)), ship); Is("discarded: ours", Decals("Ship"), "3 decals");
        c = Open("Ship"); w = Writer(c); Write(c, "grid.json", Bytes("ship 2")); W(w.CommitAsync());
        Is("WITHOUT THE PLUGIN: ours stays beside another ship", $"{Decals("Ship")}, {(Sum(Path.Combine(Dir("Ship"), Ship)) == ship ? "same ship" : "other ship")}", "3 decals, other ship");
        c = Open("Ship"); w = Writer(c); Write(c, "grid.json", Bytes("ship 3")); Write(c, "decalstudio", WorldFile.Make(Set(5))); W(w.CommitAsync());
        Is("with the plugin", Decals("Ship"), "5 decals");
        c = Open("Ship"); w = Writer(c); Write(c, "grid.json", Bytes("ship 4"));
        using (var files = new FileContainerAdapter<BlueprintMetadata>(c)) W(files.DeleteFileIfPresent("decalstudio"));
        W(w.CommitAsync());
        Is("with the plugin, a ship without decals", Files(Dir("Ship")).Contains(Ours) ? "file" : "no file", "no file");
        string backups = Path.Combine(Dir("Ship"), ".backups");
        Console.WriteLine($"     the game's own backups of this blueprint: {(Directory.Exists(backups) ? string.Join(", ", Directory.GetDirectories(backups).OrderBy(b => b.Length).ThenBy(b => b).Select(b => DecalFile.Examine(DecalFile.Load(Path.Combine(b, Ours))).World?.Decals.Count is { } n ? n + " decals" : "no file")) : "none")}");

        Console.WriteLine("-- 5 what is sent to the Workshop and what comes back");
        c = W(FileSystem.AppData.CreateContainer<BlueprintMetadata>(new ContainerId("Sent")));
        Write(c, "grid.json", Bytes("ship")); Write(c, "snapshot", Bytes("snap")); Write(c, "decalstudio", WorldFile.Make(Set(2))); Write(c, ".decalstudio", Bytes("a name with a dot"));
        w = Writer(c); w.UserInfo.DisplayName = "Sent"; W(w.CommitAsync());
        IFileSystem upload = Scenarios.Files("Upload"), steam = Scenarios.Files("Steam");
        W(W(Open("Sent").GetLocalFileSystemAsync()).CopyAllFilesAndDirectoriesBetweenAsync(upload, Lifetime));
        Is("sent", Files(Path.Combine(root, "Upload")), $"{Ours}, {Ship}, {Snapshot}");
        W(upload.CopyAllFilesAndDirectoriesBetweenAsync(steam, Lifetime));
        File.Copy(Path.Combine(Dir("Sent"), ".container-info"), Path.Combine(root, "Steam", ".container-info"));             // the game writes it after a download
        c = W(FileSystem.AppData.MountContainerAsync<BlueprintMetadata>(steam, new ContainerId("Subscribed")));
        Is("a subscribed one is a folder of someone else", c.IsExternal ? "yes" : "no", "yes");
        Is("its decals", DecalFile.Examine(Read(c, "decalstudio")).World!.Decals.Count + "", "2"); Is("its ship", System.Text.Encoding.UTF8.GetString(Read(c, "grid.json")!), "ship");
        string problem = "written";
        try { Write(c, "decalstudio", [1]); W(c.CommitAsync(c.Meta)); } catch (Exception ex) { problem = ex.GetType().Name; }
        Console.WriteLine($"     writing into it: {problem}; the subscribed file is {(Sum(Path.Combine(root, "Steam", Ours)) == Sum(Path.Combine(Dir("Sent"), Ours)) ? "untouched" : "CHANGED")}");

        Console.WriteLine("-- 6 deleted by the game");
        W(Writer(Open("Sent")).DeleteAsync());
        Is("folder", Directory.Exists(Dir("Sent")) ? "left: " + Files(Dir("Sent")) : "gone", "gone");

        Console.WriteLine("-- 7 files that cannot be used");
        byte[] good = WorldFile.Make(Set(2)), broken = (byte[])good.Clone(), newer = (byte[])good.Clone(); broken[good.Length / 2] ^= 1;
        newer[8]++; SHA256.HashData(newer.AsSpan(0, newer.Length - 32), newer.AsSpan(newer.Length - 32));
        foreach (var (what, data, want) in new (string, byte[]?, string)[] { ("missing", null, "Missing"), ("empty", [], "Damaged"), ("cut off", good[..(good.Length / 2)], "Damaged"), ("one bit wrong", broken, "Damaged"), ("of a newer version", newer, "OtherVersion"), ("something else", Bytes("not a decal file, but long enough to hold a header and a checksum of 32 bytes"), "Damaged") })
            Is(what, DecalFile.Examine(data).State.ToString(), want);

        Merging();
        BlueprintCode.All();
        return Scenarios.Bad;
    }

    // ---- Ships added to another ship: a decal has to move with the block under it

    static void Merging()
    {
        Console.WriteLine("-- 8 a ship is added to another one, in all 24 directions, with the game's own formulas");
        var random = new Random(7);
        float worst = 0; int cells = 0, count = 0;
        foreach (Base6Directions.Direction forward in Base6Directions.EnumDirections)
            foreach (Base6Directions.Direction up in Base6Directions.EnumDirections)
            {
                if (Vector3I.Dot(forward.GetIntVector(), up.GetIntVector()) != 0)
                    continue;
                count++;
                var rotation = new MatrixI(forward, up);
                Quaternion turn = Quaternion.CreateFromForwardUp(rotation.Forward.GetIntVector(), rotation.Up.GetIntVector());
                for (int n = 0; n < 200; n++)
                {
                    Vector3I mount = new(random.Next(-50, 50), random.Next(-50, 50), random.Next(-50, 50)), cell = new(random.Next(-50, 50), random.Next(-50, 50), random.Next(-50, 50));
                    // The block, as PlaceOnTargetImpl moves it.
                    Vector3 block = CubeGridCoords.GridToLocal(cell), moved = mount * 0.25f + Vector3.TransformNormal(block, in rotation);
                    Quaternion own = Quaternion.CreateFromForwardUp(Base6Directions.EnumDirections[random.Next(6)] is var a ? a.GetIntVector() : default, Across(a, random));
                    Quaternion after = turn * own;
                    // The decal, as it would be moved.
                    var decal = block + new Vector3(random.NextSingle(), random.NextSingle(), random.NextSingle());
                    Quaternion facing = Quaternion.Normalize(new Quaternion(random.NextSingle() - 0.5f, random.NextSingle() - 0.5f, random.NextSingle() - 0.5f, random.NextSingle() - 0.5f));
                    Vector3 decalMoved = mount * 0.25f + Vector3.Transform(decal, turn);
                    Quaternion facingMoved = turn * facing;
                    // Seen from the block nothing may change.
                    Vector3 was = Vector3.Transform(decal - block, Quaternion.Inverse(own)), now = Vector3.Transform(decalMoved - moved, Quaternion.Inverse(after));
                    float tilt = 1f - Math.Abs(Quaternion.Dot(Quaternion.Inverse(own) * facing, Quaternion.Inverse(after) * facingMoved));
                    worst = Math.Max(worst, Math.Max((was - now).Length(), tilt));
                    if (CubeGridCoords.LocalToGrid(moved) != mount + Vector3I.Transform(cell, in rotation))
                        cells++;
                }
            }
        Is("directions", count + "", "24");
        Is("a decal seen from its block has moved by less than 0.1 mm", worst < 0.0001f ? "yes" : worst.ToString("0.000000") + " m", "yes");
        Is("cells that end up elsewhere", cells + "", "0");
    }

    /// <summary>In place of the game's part, because a real ship cannot be written without the game's content.</summary>
    internal static async GameTask WriteShip(Folder c, bool fails)
    {
        await GameTask.SetLifetime(Lifetime);
        using var files = new FileContainerAdapter<BlueprintMetadata>(c);
        foreach (string name in new[] { "grid.json", "snapshot" })
        {
            using Stream s = await files.OpenWriteStream(name);
            s.Write(Bytes("ship"));
            if (fails)
                throw new IOException("the game's own problem");
        }
    }

    static Vector3I Across(Base6Directions.Direction forward, Random random)
    {
        while (true)
            if (Base6Directions.EnumDirections[random.Next(6)].GetIntVector() is var up && Vector3I.Dot(up, forward.GetIntVector()) == 0)
                return up;
    }
}
