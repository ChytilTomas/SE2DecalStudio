using System.Collections.Concurrent;
using System.Diagnostics;
using Keen.Game2.Game.SessionComponents;
using Keen.Game2.Simulation.GameSystems.GridId;
using Keen.Game2.Simulation.RuntimeSystems.Saves;
using Keen.Game2.Simulation.RuntimeSystems.Serialization;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.VRage.Core;
using Keen.VRage.Core.Worlds;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Mathematics;
using SE2Core;
using SE2DecalStudio.Content;
using GameTask = Keen.VRage.Library.Threading.Task;

namespace SE2DecalStudio.Game;

/// <summary>
/// Keeps the decals of a world in its save: one extra file, written through the game's own save container whenever
/// the game saves, so autosaves, backups and "save as" have it too. The game's asset journal does the same.
/// The file belongs to the server side, the decals to the client side; both are in one process when the player
/// plays alone or hosts. A player who joins someone else's world saves nothing.
/// The client tick publishes an immutable picture of the decals, and saving only reads the last one.
/// A save without the file does not mean that there are no decals: what to do is decided in WorldStore.Safety.cs, and nothing is written before.
/// No save replaces decals of which there is no recovery copy.
/// </summary>
internal static partial class WorldStore
{
    private const string FileName = "decalstudio", UnreadableName = "decalstudio-unreadable", PreviousName = "decalstudio-previous";
    private const double SettleSeconds = 10, SettleOnOther = 60, LeavingSeconds = 5;

    /// <summary>A decal that waits for its grid: just loaded, or the grid has left the client's scene.</summary>
    private sealed class Waiting(SavedDecal decal)
    {
        public readonly SavedDecal Decal = decal;
        /// <summary>Its grid was removed in this session: if the server does not have it either, it is not saved.</summary>
        public bool Removed;
        /// <summary>Copies of the grid that were there already. A decal does not jump to them.</summary>
        public List<WeakReference<Entity>> NotOn = [];
        /// <summary>When its grid was first there without all its blocks.</summary>
        public long Incomplete;
        /// <summary>It cannot be shown. It stays in the save.</summary>
        public bool Failed;
        /// <summary>It came from the save, not from something the player did.</summary>
        public bool Loaded;
        /// <summary>Where its grid was seen, if that is better known than for the whole world.</summary>
        public double[]? At;
        /// <summary>For how long blocks that are missing may still come.</summary>
        public double Patience = SettleSeconds;
        /// <summary>It comes back between others, see <see cref="TakenDecals.Order"/>.</summary>
        public IReadOnlyList<object> Order = [];

        public Waiting As(SavedDecal decal) => new(decal) { Removed = Removed, NotOn = NotOn, Failed = Failed, Loaded = Loaded, At = At, Patience = Patience, Order = Order };
    }

    /// <summary>The game's undo brought back blocks under a part of a decal.</summary>
    private sealed record Mending(PartOfDecal Part)
    {
        public readonly long Since = Stopwatch.GetTimestamp();
    }

    /// <summary>What a save writes. Never changed once made.</summary>
    private sealed record Snapshot(SavedWorld World, int WaitingFrom);

    private sealed class World
    {
        public WeakReference<AssetJournalSaveComponent>? Journal;
        public WeakReference<Session>? ServerSession;
        public volatile Snapshot Saved = new(SavedWorld.Empty, 0);
        public volatile SavedWorld? Loaded;             // for the first client tick to take over
        public byte[]? Unreadable;
        /// <summary>Its decals could not be loaded and not be kept either: a save without decals would overwrite them with nothing.</summary>
        public volatile bool DoNotSave;

        /// <summary>The decal file of the save that was opened.</summary>
        public DecalFile Own = DecalFile.Missing;
        public string? OwnSum;
        public bool FromSave;
        public DateTime? OpenedSaved;
        /// <summary>Set once it is known what to do with a save that has no decals, see WorldStore.Safety.cs.</summary>
        public volatile bool Decided;
        public volatile WorldOrigin? Origin;
        /// <summary>Decals were found but not used, and the player has not said anything yet. Saved without decals, the world must not look as if they had been removed.</summary>
        public volatile bool Unsettled;
        public Opening? Opening;
        public readonly long Since = Stopwatch.GetTimestamp();
        /// <summary>Checksums of decal files that are safe in a recovery copy.</summary>
        public readonly ConcurrentDictionary<string, bool> Safe = new();
        /// <summary>The file this session wrote last.</summary>
        public volatile string? Written;
        /// <summary>As loaded, until a loss under them was reported.</summary>
        public SavedWorld? Before;
        public readonly ConcurrentDictionary<int, (SavedShip Ship, int Decals, long At)> Ships = new();
        /// <summary>Changed as a whole, under a lock on this world.</summary>
        public volatile Newcomers Newcomers = new(null, [], false);
        /// <summary>Once after loading: these are compared with the blueprints.</summary>
        public Task<List<RecoveryEntry>>? Comparing;
        /// <summary>The numbers of the ships that the server has, twice a second. Null until it has said so.</summary>
        public volatile IReadOnlySet<int>? There;
        public bool Closed, Entered;

        // Client tick only.
        public readonly List<Waiting> Waiting = [];
        public readonly Dictionary<string, byte[]> Pictures = [];
        public Dictionary<int, double[]> Grids = [];

        // Pictures of loaded decals, made ready in the background. Null: damaged.
        public readonly ConcurrentDictionary<string, DecalAsset?> Assets = new();
        /// <summary>What happened to ships with decals, until the client tick has done the same to those that are drawn.</summary>
        public readonly ConcurrentQueue<Arrival> Arriving = new();

        // Client tick only.
        public readonly List<Mending> Mending = [];
        public readonly HologramsOfWorld Holograms = new();
        /// <summary>Parts whose blocks the server has taken away, while the decal is still drawn with them.</summary>
        public readonly List<PartOfDecal> Cutting = [];
        /// <summary>Blocks that the server has taken away already. Others can come to the same place before the client has noticed: a decal must not get onto the old one.</summary>
        public readonly Dictionary<(int Grid, Cell Cell), (WeakReference<Entity> Block, long Since)> Leaving = [];
        /// <summary>Ships that went and came back: their old number, and the new one.</summary>
        public readonly Dictionary<int, int> Renumbered = [];

        public Session? Server =>
            ServerSession != null && ServerSession.TryGetTarget(out Session? session) ? session
            : Journal != null && Journal.TryGetTarget(out AssetJournalSaveComponent? journal) ? SessionOf(journal) : null;
    }

    private sealed class Arrival(DecalStep step)
    {
        public readonly DecalStep Step = step;
        /// <summary>Client tick only: this was done, but could not be published yet.</summary>
        public bool Done;
    }

    private static readonly List<World> Worlds = [];        // locked; the current one and perhaps the one being loaded
    private static World? _current;                         // client tick only
    private static readonly WeakReference<Session?> Unloaded = new(null);
    private static bool _toldFull;
    private static bool _changed;
    private static bool _unfinished;        // the last look at those that wait did not come to all of them, or some had no picture yet
    private static long _nextSnapshot, _nextRestore;

    private const double RestoreMilliseconds = 8, LoadingMilliseconds = 500;           // in one tick; the second behind the loading screen
    private static (int Restored, int Lost, int Harmed) _restored;      // so far, if it takes several

    /// <summary>Any thread.</summary>
    private static World? Of(Session server)
    {
        lock (Worlds)
            return Worlds.LastOrDefault(w => !w.Closed && ReferenceEquals(w.Server, server));
    }

    // ---- Hooks on the game's save system

    private static Session? SessionOf(AssetJournalSaveComponent journal)
    {
        try { return journal.Entity?.TryGet<WorldSessionComponent>()?.OwnedSession; }
        catch (Exception) { return null; }      // that world is gone
    }

    public static void Declare(Feature f)
    {
        const string listener = "Keen.Game2.Simulation.RuntimeSystems.Saves.IWorldSessionSaveGameListener.";
        f.Postfix(typeof(AssetJournalSaveComponent), listener + "OnGameLoading", typeof(WorldStore), nameof(AfterLoading));
        f.Postfix(typeof(AssetJournalSaveComponent), listener + "OnGameSaving", typeof(WorldStore), nameof(AfterSaving));
    }

    private static void AfterLoading(AssetJournalSaveComponent __instance, EntityContainerDeserializer<WorldSessionSaveGameMetaData> deserializer, ref GameTask __result)
    {
        var world = new World { Journal = new(__instance), FromSave = true };
        lock (Worlds)
        {
            Worlds.RemoveAll(w => w.Server == null || (w.Journal?.TryGetTarget(out var j) == true && ReferenceEquals(j, __instance)));
            Worlds.Add(world);
        }
        __result = Both(__result, Load(world, deserializer.Container, deserializer), deserializer);
    }

    private static void AfterSaving(AssetJournalSaveComponent __instance, EntityContainerSerializer<WorldSessionSaveGameMetaData> serializer, ref GameTask __result)
    {
        Session? server = SessionOf(__instance);
        World? world;
        lock (Worlds)
            world = Worlds.LastOrDefault(w => (w.Journal?.TryGetTarget(out var j) == true && ReferenceEquals(j, __instance))
                                              || (server != null && ReferenceEquals(w.Server, server)));
        if (world == null)
            return;
        Snapshot now = Everything(world);
        if (world.DoNotSave && now.World.Decals.Count == 0 && Waits(world).Count == 0)
            Log.Write("World: DECALS NOT SAVED, because the old ones could not be loaded. The file in the save is left as it is.");
        else if (world is { Decided: false, Own.State: DecalFileState.Missing })
            Log.Write("World: decals not saved, it is not decided yet where this world's decals are. The file in the save is left as it is.");
        else
            __result = Both(__result, Save(world, serializer.Container, ForSave(world, now, server), serializer), serializer);
    }

    // The game's tasks throw unless each async method names something it lives as long as. That is the object that reads or writes
    // the save: the game waits for these tasks and then ends it. One that never ends is reported as a crash when the game exits.

    /// <summary>The game waits for both.</summary>
    private static async GameTask Both(GameTask game, GameTask ours, object lifetime)
    {
        await GameTask.SetLifetime(lifetime);
        await game;
        await ours;
    }

    /// <summary>Must not throw: a problem here must never stop a world from loading.</summary>
    private static async GameTask Load(World world, IEntityContainerAdapter<WorldSessionSaveGameMetaData> container, object lifetime)
    {
        try
        {
            await GameTask.SetLifetime(lifetime);
            if (container.Meta.SaveGameCreationTimeInTicks is > 0 and var ticks && ticks <= DateTime.MaxValue.Ticks)
                world.OpenedSaved = new DateTime(ticks, DateTimeKind.Utc);
            byte[] file;
            using (Stream? input = await container.TryOpenReadStream(FileName))
            {
                if (input == null)
                {
                    Log.Write($"World: the save opened as \"{container.Id}\" has no decal file.");
                    return;
                }
                using var bytes = new MemoryStream();
                input.CopyTo(bytes);
                file = bytes.ToArray();
            }
            DecalFile own = DecalFile.Examine(file);
            world.OwnSum = Sum(file);
            if (own.State is DecalFileState.Damaged or DecalFileState.OtherVersion || own.Skipped > 0)
                world.Unreadable = file;
            if (own.World is { Decals.Count: > 0 } loaded)
            {
                // Until the client takes over, a save must write back what was loaded.
                world.Saved = new Snapshot(loaded, loaded.Decals.Count);
                // On a thread of its own: those that .NET lends are busy while a world is loaded.
                _ = Crew.Run(() =>
                {
                    // Kept here: the world lets go of those that no decal waits for any more.
                    var ready = new ConcurrentDictionary<string, DecalAsset>();
                    PrepareAssets(world, loaded.Pictures, ready);
                    CutAhead(world, loaded.Decals, ready);
                    return true;
                });
            }
            LoadHolograms(world, own.World);
            (world.Unsettled, world.Own) = (own.World?.Unsettled == true, own);
            Log.Write(own.World is { } read
                ? $"World: loaded {read.Decals.Count} decal(s) and {read.Pictures.Count} picture(s), {file.Length / 1024} KB{(own.Skipped > 0 ? $"; {own.Skipped} damaged decal(s) skipped" : "")}{(read.Holograms.Count > 0 ? $"; {read.Holograms.Sum(h => h.Decals.Count)} wait at {read.Holograms.Count} hologram(s)" : "")}"
                : $"World: the saved decals cannot be read ({own.State}): {own.Problem}. The file is kept.");
        }
        catch (Exception ex)
        {
            (world.DoNotSave, world.Own) = (true, new DecalFile(DecalFileState.Damaged, Problem: "loading failed"));
            Log.Write($"World: loading the decals failed: {ex}");
        }
    }

    /// <summary>Must not throw: a problem here must never spoil the game's save. The game writes all files of a save apart and then takes them over together.</summary>
    private static async GameTask Save(World world, IEntityContainerAdapter<WorldSessionSaveGameMetaData> container, SavedWorld decals, object lifetime)
    {
        try
        {
            await GameTask.SetLifetime(lifetime);
            long started = Stopwatch.GetTimestamp();
            bool autosave = container.Id.EndsWith(AutosaveEnd, StringComparison.Ordinal);
            string folder = autosave ? container.Id[..^AutosaveEnd.Length] : container.Id;
            if (world.Unreadable is { } raw && world.Own.World == null && decals.Decals.Count + decals.Holograms.Count == 0)
            {
                if (!autosave && DecalFile.Load(SaveScan.MainFile(Saves, folder)) is { } there && Sum(there) != world.OwnSum)
                {
                    Log.Write($"World: this world's decals cannot be read and there are no new ones, so the other file in {container.Id} stays");
                    return;
                }
                // Nothing to put in its place: it stays what it is, also in autosaves and under a new name.
                using (Stream output = await container.OpenWriteStream(FileName))
                    output.Write(raw);
                Log.Write($"World: the decal file that cannot be read was kept as it is in {container.Id}");
                return;
            }
            WorldOrigin? origin = SavingTo(world, folder);
            byte[] file = WorldFile.Make(decals with { Origin = origin, Unsettled = world.Unsettled && decals.Decals.Count == 0 });
            if (world.Unreadable is { } unreadable)
                using (Stream output = await container.OpenWriteStream(UnreadableName))
                    output.Write(unreadable);
            if (!autosave && Unsafe(world, folder, origin) is { } previous)
                using (Stream output = await container.OpenWriteStream(PreviousName))
                    output.Write(previous);
            // Also without decals: the save may still hold some that were removed since, and no file would mean that nobody knows.
            using (Stream output = await container.OpenWriteStream(FileName))
                output.Write(file);
            Log.Write($"World: saved {decals.Decals.Count} decal(s){(decals.Holograms.Count > 0 ? $" and {decals.Holograms.Sum(h => h.Decals.Count)} that wait at holograms" : "")} with {decals.Decals.Select(d => d.Asset).Distinct().Count()} picture(s), {file.Length / 1024} KB, "
                      + $"in {Stopwatch.GetElapsedTime(started).TotalMilliseconds:0} ms to {container.Id}");
            if (!autosave && origin != null)
                AfterWriting(world, decals, origin, file);
        }
        catch (Exception ex)
        {
            Log.Write($"World: SAVING THE DECALS FAILED, the file in the save is left as it is: {ex}");
            Tell("The decals could not be saved. See the log of Decal Studio.");
        }
    }

    /// <summary>Background thread.</summary>
    private static void PrepareAssets(World world, IReadOnlyDictionary<string, byte[]> pictures, ConcurrentDictionary<string, DecalAsset>? ready = null)
    {
        // Two at a time: a large one takes a second, and 256 MB while it is unpacked.
        Parallel.ForEach(pictures, new ParallelOptions { MaxDegreeOfParallelism = 2 }, entry =>
        {
            var (id, png) = entry;
            DecalAsset? asset = null;
            try
            {
                (asset, Raster picture) = DecalAsset.Restore(id, png);
                PictureStore.Keep(asset, picture);      // the parts of wrapped decals are cut out of it next
                DecalTexture.Write(picture);
            }
            catch (Exception ex)
            {
                asset = null;
                Log.Write($"World: picture {id} cannot be used: {(ex is ContentException ? ex.Message : ex)}");
            }
            if (asset != null && ready != null)
                ready[id] = asset;
            world.Assets[id] = asset;
        });
    }

    /// <summary>Background thread. Loading a world takes longer than this, so mostly all is there when its ships are.</summary>
    private static void CutAhead(World world, IReadOnlyList<SavedDecal> decals, IReadOnlyDictionary<string, DecalAsset> assets)
    {
        if (Hooks.LoadingFeature is not { On: true })
            return;
        long started = Stopwatch.GetTimestamp();
        int made = WrapMasks.Different;
        // Those with the same picture together: it is unpacked only once. Not all of very many at once, their masks take memory too.
        foreach (SavedDecal[] some in decals.GroupBy(d => d.Asset).SelectMany(g => g.Chunk(32)))
            try
            {
                if (Stop())
                    break;
                if (assets.TryGetValue(some[0].Asset, out DecalAsset? asset))
                    WrapMasks.WriteAhead(some, asset, Stop);
            }
            catch (Exception ex) { Log.Write($"World: the pictures of \"{some[0].Name}\" could not be made ahead: {ex}"); }
        Log.Write($"World: {WrapMasks.Different - made} picture(s) for {decals.Count} decal(s) made ahead in {Stopwatch.GetElapsedTime(started).TotalSeconds:0.0} s");

        // Decals begin to ask for less sharp ones when very much was written, and could not use these then.
        bool Stop() => world.Closed || DecalTexture.Written(TextureUse.Decal) > MostAhead;
    }
    private const long MostAhead = 4L << 30;

    /// <summary>Such a world was read a while ago at the most, and its first tick has not come yet. Any thread.</summary>
    public static bool IsOpening
    {
        get { lock (Worlds) return Worlds.Exists(w => w is { Closed: false, Entered: false, Own.World.Decals.Count: > 0 } && Stopwatch.GetElapsedTime(w.Since).TotalMinutes < 10); }
    }

    /// <summary>It is loaded from a save that has decals.</summary>
    public static bool HasDecals(Session? server) => server != null && Of(server)?.Own.World is { Decals.Count: > 0 };

    /// <summary>What the world still waits for before all its decals can be drawn. Null: nothing that will come soon.</summary>
    /// <param name="ships">Also ships and blocks that are not there yet.</param>
    public static string? Missing(bool ships)
    {
        if (_current is not { } world)
            return null;
        if (!world.Decided)
            return "which decals belong to this world";
        int unpacked = world.Waiting.Count(w => w.Loaded && !w.Failed && !world.Assets.ContainsKey(w.Decal.Asset) && world.Pictures.ContainsKey(w.Decal.Asset));
        int others = ships ? world.Waiting.Count(w => w.Loaded && !w.Failed && world.Assets.GetValueOrDefault(w.Decal.Asset) != null) : 0;
        return unpacked + others == 0 && world.Loaded == null && !_unfinished ? null : $"{unpacked} decal(s) whose picture is not unpacked, {others} whose ship is not there";
    }

    // ---- Client scene tick

    /// <summary>Something about the placed decals changed.</summary>
    public static void Changed() => _changed = true;

    public static void Tick(Session client)
    {
        if (Unloaded.TryGetTarget(out Session? unloaded) && ReferenceEquals(unloaded, client))
            return;         // its decals are gone already: nothing may be published any more
        if (Sessions.Server is not { } server)
        {
            _current = null;        // someone else's world
            return;
        }
        if (_current == null || _current.Closed || !ReferenceEquals(_current.Server, server))
            Enter(server);
        World world = _current!;
        ShowMessages(client, world);
        if (!world.Decided && !Decide(world, server))
            return;         // a moment after loading
        if (world.Loaded is { } loaded)
        {
            world.Loaded = null;
            world.Waiting.AddRange(loaded.Decals.Select(d => new Waiting(d) { Loaded = true }));
            foreach (var (id, png) in loaded.Pictures)
                world.Pictures[id] = png;
            foreach (var (id, position) in loaded.Grids)
                world.Grids[id] = position;
            Known(world, loaded);
        }
        if (!world.Arriving.IsEmpty)
            TakeOver(client, world);
        if (world.Comparing is { IsCompleted: true } compared)
        {
            world.Comparing = null;
            Suggest(world, compared);
        }

        TickRecovery(world);
        long now = Stopwatch.GetTimestamp();
        if (world.Waiting.Count + world.Mending.Count > 0 && now >= _nextRestore)
        {
            _nextRestore = LoadingScreen.On ? 0 : now + Stopwatch.Frequency / 2;
            Mend(client, world);
            Restore(client, world);
        }
        // Once a second also without a change: grids move, and their position tells copies apart.
        if (_changed || now >= _nextSnapshot)
        {
            _nextSnapshot = now + Stopwatch.Frequency;
            _changed = false;
            Publish(world);
        }
    }

    /// <summary>What is known about its ships counts until the server has looked at them, and longer if they are not here.</summary>
    private static void Known(World world, SavedWorld decals)
    {
        foreach (var (id, ship) in decals.Ships)
            world.Ships.TryAdd(id, (ship, -1, 0));
    }

    private static void Enter(Session server)
    {
        lock (Worlds)
        {
            _current = Worlds.LastOrDefault(w => !w.Closed && ReferenceEquals(w.Server, server));
            if (_current == null)
                Worlds.Add(_current = new World { ServerSession = new(server) });       // a new world, or loading it was not noticed
        }
        _current.Entered = true;
        (_nextRestore, _nextSnapshot, _changed, _restored, _unfinished) = (0, 0, true, default, false);
    }

    /// <summary>The client's scene goes. What was published last stays for a save that is still to come.</summary>
    public static void SessionUnloading(Session? client)
    {
        Unloaded.SetTarget(client);
        Messages.Clear();
        if (_current == null)
            return;
        if (_current.Decided)
            Publish(_current);
        _current.Closed = true;
        _current = null;
        CloseRecovery();
        (Offered, _aimed) = (false, default);
    }

    private static void Publish(World world)
    {
        var decals = new List<SavedDecal>();
        var pictures = new Dictionary<string, byte[]>();
        world.Cutting.RemoveAll(c => TestDecal.Placed(c.Mark)?.Record is not { } now || !c.Fits(now) || c.Blocks.All(now.Gone.Contains));
        foreach (var (drawn, asset, grid) in TestDecal.ToSave())
        {
            SavedDecal decal = drawn;
            foreach (PartOfDecal cut in world.Cutting.Where(c => c.Fits(decal)).ToList())
                decal = decal.Without(cut.Blocks);
            foreach (Mending mending in world.Mending)      // in a moment
                decal = mending.Part.Mend(decal);
            decals.Add(decal);
            pictures[asset.Id] = asset.Png;
            Vector3D p = grid.Data.GetWorldTransform().Position;
            world.Grids[decal.Grid] = [p.X, p.Y, p.Z];
        }
        // Those that only the server can judge come last.
        decals.AddRange(world.Waiting.Where(w => !w.Removed).Select(w => w.Decal));
        int from = decals.Count;
        decals.AddRange(world.Waiting.Where(w => w.Removed).Select(w => w.Decal));
        foreach (Waiting waiting in world.Waiting)
            if (!pictures.ContainsKey(waiting.Decal.Asset) && world.Pictures.TryGetValue(waiting.Decal.Asset, out byte[]? png))
                pictures[waiting.Decal.Asset] = png;
        // Whatever nothing waits for any more can go from memory.
        HashSet<string> waitingFor = world.Waiting.Select(w => w.Decal.Asset).ToHashSet();
        foreach (string id in world.Pictures.Keys.Where(k => !waitingFor.Contains(k)).ToList())
            world.Pictures.Remove(id);
        foreach (string id in world.Assets.Keys.Where(k => !waitingFor.Contains(k)))
            world.Assets.TryRemove(id, out _);
        if (decals.Count > 0)
            world.Unsettled = false;
        HashSet<int> used = decals.Select(d => d.Grid).ToHashSet();
        Answered(world, used);
        world.Grids = world.Grids.Where(g => used.Contains(g.Key)).ToDictionary();
        world.Saved = new Snapshot(new SavedWorld(decals, new Dictionary<int, double[]>(world.Grids), pictures)
        {
            Ships = world.Ships.Where(s => used.Contains(s.Key)).ToDictionary(s => s.Key, s => s.Value.Ship),
        }, from);
    }

    /// <summary>A grid with decals has left the scene. They come back if it does, for example after a jump.</summary>
    public static void GridLeft(Session client, Entity grid, IReadOnlyCollection<(SavedDecal Decal, DecalAsset Asset)> decals)
    {
        if (_current is not { } world || decals.Count == 0 || decals.First().Decal.Grid < 0)
            return;
        List<WeakReference<Entity>> copies = GridsOf(client).Where(g => !ReferenceEquals(g.Grid, grid) && g.Number == decals.First().Decal.Grid)
            .Select(g => new WeakReference<Entity>(g.Grid)).ToList();
        foreach (var (decal, asset) in decals)
        {
            world.Pictures[asset.Id] = asset.Png;
            world.Assets[asset.Id] = asset;
            world.Waiting.Add(new Waiting(Renumber(world, decal)) { Removed = true, NotOn = copies });
        }
        _changed = true;
    }

    /// <summary>Saved decals whose grid is not here (yet). Without those of grids that were deleted: no save gets them either.</summary>
    public static int WaitingCount => _current is not { } world ? 0 : world.There is { } there ? world.Waiting.Count(w => !w.Removed || there.Contains(w.Decal.Grid)) : world.Waiting.Count;

    /// <summary>For "remove all": also those that cannot be seen now. Returns them for undo.</summary>
    public static List<IUndoable> ForgetWaiting()
    {
        if (_current is not { Waiting.Count: > 0 } world)
            return [];
        List<IUndoable> away = world.Waiting.Select(w => (IUndoable)new Away(world, w, world.Pictures.GetValueOrDefault(w.Decal.Asset))).ToList();
        Log.Write($"World: forgot {world.Waiting.Count} decal(s) whose grid is not here.");
        world.Waiting.Clear();
        _changed = true;
        return away;
    }

    /// <summary>Takes one out that waits for its grid. Null: it does not wait.</summary>
    public static SavedDecal? Forget(object mark)
    {
        if (_current is not { } world || world.Waiting.Find(w => ReferenceEquals(w.Decal.Mark, mark)) is not { } waiting)
            return null;
        world.Waiting.Remove(waiting);
        _changed = true;
        return waiting.Decal;
    }

    /// <summary>A decal that should come back while its grid is not here: it does when the grid does. False in someone else's world.</summary>
    public static bool Wait(SavedDecal decal, DecalAsset asset)
    {
        if (_current is not { } world || decal.Grid < 0)
            return false;
        world.Assets[asset.Id] = asset;
        return Add(world, new Waiting(Renumber(world, decal)) { Removed = true }, asset.Png);
    }

    /// <summary>Whether it waits for its grid.</summary>
    public static bool IsWaiting(object mark) => _current?.Waiting.Exists(w => ReferenceEquals(w.Decal.Mark, mark)) == true;

    /// <summary>For the player's own undo: its ship may have gone and come back with another number.</summary>
    public static SavedDecal Renumber(SavedDecal decal) => _current is { } world ? Renumber(world, decal) : decal;

    private static SavedDecal Renumber(World world, SavedDecal decal)
    {
        int number = decal.Grid;
        while (world.Renumbered.TryGetValue(number, out int now))       // the numbers only rise
            number = now;
        return number == decal.Grid ? decal : decal with { Grid = number };
    }

    private static bool Add(World world, Waiting waiting, byte[]? png)
    {
        if (png != null)
            Prepare(world, [new(waiting.Decal.Asset, png)]);
        world.Waiting.Add(waiting);
        return _changed = true;
    }

    /// <summary>Pictures of decals that wait from now on.</summary>
    private static void Prepare(World world, IEnumerable<KeyValuePair<string, byte[]>> pictures)
    {
        var missing = new Dictionary<string, byte[]>();
        foreach (var (id, png) in pictures)
        {
            world.Pictures[id] = png;
            if (!world.Assets.ContainsKey(id))      // freed meanwhile, or never made ready
                missing[id] = png;
        }
        if (missing.Count > 0)
            _ = Task.Run(() => PrepareAssets(world, missing));
    }

    // ---- Ships that are copied and placed, see Blueprints

    /// <summary>All decals of this world as they are now. Null: not known. Any thread.</summary>
    public static SavedWorld? Now(Session server) => Of(server) is { Decided: true } world ? Everything(world).World : null;

    /// <summary>A ship that was just placed gets decals of its own. They show once the client has the ship too. Any thread.</summary>
    /// <param name="there">The ship was there already, and got more blocks.</param>
    /// <returns>False if this world is not known.</returns>
    public static bool Arrive(Session server, int grid, ShipDecals decals, bool there = false) =>
        Happened(server, new() { Number = decals.Was is { } was && was != grid ? (was, grid) : null, Come = decals.For(grid), Pictures = decals.Pictures, OntoOther = there });

    /// <summary>The game's undo or redo took blocks away. Any thread.</summary>
    public static bool Went(Session server, int grid, TakenDecals decals) => Happened(server, new() { Gone = (grid, decals) });

    /// <summary>It brought them back. Any thread.</summary>
    public static bool Return(Session server, int grid, TakenDecals decals) =>
        Happened(server, new() { Come = decals.Whole.Select(d => d with { Grid = grid }).ToList(), Pictures = decals.Pictures, Order = decals.Order, Back = decals.Parts, OntoOther = true });

    private static bool Happened(Session server, DecalStep step)
    {
        if (Of(server) is not { } world)
            return false;
        Happened(world, step);
        return true;
    }

    private static void Happened(World world, DecalStep step) => world.Arriving.Enqueue(new(step));

    /// <summary>What was published last, and what happened to ships since. Any thread.</summary>
    private static Snapshot Everything(World world)
    {
        // In this order, because the client tick publishes them before it takes them out of here.
        Arrival[] arriving = world.Arriving.ToArray();
        Snapshot saved = world.Saved;
        if (arriving.Length == 0)
            return saved;
        var pictures = new Dictionary<string, byte[]>(saved.World.Pictures);
        foreach (var (id, png) in arriving.SelectMany(a => a.Step.Pictures))
            pictures[id] = png;
        // Those that come are at the end, where the server is asked whether their ship is still there.
        int unsure = saved.WaitingFrom;
        List<SavedDecal> decals = DecalStep.After(saved.World.Decals, ref unsure, arriving.Select(a => a.Step));
        return new(saved.World with { Decals = decals, Pictures = pictures }, unsure);
    }

    private static void TakeOver(Session client, World world)
    {
        Arrival[] arriving = world.Arriving.ToArray();
        foreach (Arrival one in arriving.Where(a => !a.Done))
        {
            Follow(client, world, one.Step);
            one.Done = true;
        }
        Prepare(world, arriving.SelectMany(a => a.Step.Pictures));
        Publish(world);
        foreach (Arrival _ in arriving)
            world.Arriving.TryDequeue(out Arrival? _);
    }

    /// <summary>The same as <see cref="DecalStep.After"/>, for the decals that are drawn and those that wait.</summary>
    private static void Follow(Session client, World world, DecalStep step)
    {
        if (step.Number is var (was, now))
        {
            world.Renumbered[was] = now;
            foreach (int i in Enumerable.Range(0, world.Waiting.Count).Where(i => world.Waiting[i].Decal.Grid == was))
                world.Waiting[i] = new Waiting(world.Waiting[i].Decal with { Grid = now }) { Removed = true };
        }
        if (step.Gone is var (grid, gone))
        {
            NoteLeaving(client, world, grid, gone.Cells);
            foreach (SavedDecal decal in gone.Whole)
                Drop(decal.Mark);
            foreach (PartOfDecal part in gone.Parts)
            {
                world.Mending.RemoveAll(m => ReferenceEquals(m.Part.Mark, part.Mark) && m.Part.Blocks.Any(part.Blocks.Contains));
                if (world.Waiting.FindIndex(w => part.Fits(w.Decal)) is >= 0 and var at)
                    world.Waiting[at] = world.Waiting[at].As(world.Waiting[at].Decal.Without(part.Blocks));
                else
                    world.Cutting.Add(part);        // it loses that part together with the block
            }
        }
        foreach (SavedDecal decal in step.Come)
            Drop(decal.Mark);
        // As if their ship had left for a moment: if the server does not have it any more, because placing it was undone, they are not saved.
        world.Waiting.AddRange(step.Come.Select(d => new Waiting(d) { Removed = true, Patience = step.OntoOther ? SettleOnOther : SettleSeconds, Order = step.Order }));
        foreach (PartOfDecal part in step.Back)
        {
            world.Cutting.RemoveAll(c => ReferenceEquals(c.Mark, part.Mark) && c.Blocks.Any(part.Blocks.Contains));
            if (world.Waiting.FindIndex(w => part.Fits(w.Decal)) is >= 0 and var at)
                world.Waiting[at] = world.Waiting[at].As(part.Mend(world.Waiting[at].Decal));
            else
                world.Mending.Add(new Mending(part));
        }

        void Drop(object mark)
        {
            world.Mending.RemoveAll(m => ReferenceEquals(m.Part.Mark, mark));
            if (world.Waiting.RemoveAll(w => ReferenceEquals(w.Decal.Mark, mark)) == 0)
                TestDecal.Take(mark);
        }
    }

    private static void NoteLeaving(Session client, World world, int number, IEnumerable<Cell> cells)
    {
        foreach (var old in world.Leaving.Where(l => Stopwatch.GetElapsedTime(l.Value.Since).TotalSeconds > LeavingSeconds).Select(l => l.Key).ToList())
            world.Leaving.Remove(old);
        if (GridsOf(client).FirstOrDefault(g => g.Number == number).Grid?.TryGet<CubeGridComponent>() is not { } grid)
            return;
        foreach (Cell cell in cells)
            if (grid.GetBlock(new Vector3I(cell.X, cell.Y, cell.Z)) is { } block)
                world.Leaving[(number, cell)] = (new(block), Stopwatch.GetTimestamp());
    }

    /// <summary>The client still has the block that the server took away here.</summary>
    private static bool IsLeaving(World world, int number, Cell cell, Entity? block) =>
        block != null && world.Leaving.TryGetValue((number, cell), out var old) && Stopwatch.GetElapsedTime(old.Since).TotalSeconds < LeavingSeconds
        && old.Block.TryGetTarget(out Entity? was) && ReferenceEquals(was, block);

    /// <summary>Client tick: parts of decals come back once the client has their blocks again.</summary>
    private static void Mend(Session client, World world)
    {
        for (int i = 0; i < world.Mending.Count; i++)
        {
            Mending mending = world.Mending[i];
            PartOfDecal part = mending.Part;
            int waits = world.Waiting.FindIndex(w => part.Fits(w.Decal));
            if (waits >= 0)
                world.Waiting[waits] = world.Waiting[waits].As(part.Mend(world.Waiting[waits].Decal));
            else if (TestDecal.Placed(part.Mark) is { } drawn && part.Fits(drawn.Record))
            {
                SavedDecal decal = drawn.Record;
                CubeGridComponent? grid = drawn.Grid.TryGet<CubeGridComponent>();
                bool there = part.Blocks.All(b => decal.Gone.Contains(b) && new Cell(decal.Blocks[b][0], decal.Blocks[b][1], decal.Blocks[b][2]) is var cell
                                                  && grid?.GetBlock(new Vector3I(cell.X, cell.Y, cell.Z)) is { } block && !IsLeaving(world, decal.Grid, cell, block));
                if (!there && Stopwatch.GetElapsedTime(mending.Since).TotalSeconds < SettleOnOther)
                    continue;
                if (decal.Gone.Any(part.Blocks.Contains))
                    try { TestDecal.Restore(client, part.Mend(decal), drawn.Asset, drawn.Grid, true, drawn); }
                    catch (Exception ex) { Log.Write($"Undo: a part of \"{decal.Name}\" could not come back: {ex}"); }
            }
            world.Mending.RemoveAt(i--);
            _changed = true;
        }
    }

    /// <summary>For undo: one that waited for its grid when it was removed.</summary>
    private sealed class Away(World world, Waiting waited, byte[]? png) : IUndoable
    {
        private SavedDecal _record = waited.Decal;

        public bool TakeAway()
        {
            // Its grid may have come since.
            if ((Forget(_record.Mark) ?? TestDecal.Take(_record.Mark)) is not { } gone)
                return false;
            _record = gone;
            return true;
        }

        public bool PutBack() => ReferenceEquals(world, _current) && !TestDecal.IsThere(_record.Mark)
                                 && Add(world, new Waiting(_record = Renumber(world, _record)) { Removed = waited.Removed, NotOn = waited.NotOn, Failed = waited.Failed, At = waited.At }, png);
    }

    private static void Restore(Session client, World world)
    {
        long started = Stopwatch.GetTimestamp();
        ILookup<int, Entity> grids = GridsOf(client).ToLookup(g => g.Number, g => g.Grid);
        bool any = false;
        var held = new HashSet<int>();      // grids with a decal whose picture is still on its way: a later one must not come first, or it would lie below that one
        for (int i = 0; i < world.Waiting.Count; i++)
        {
            if (any && Stopwatch.GetElapsedTime(started).TotalMilliseconds > (LoadingScreen.On ? LoadingMilliseconds : RestoreMilliseconds))
            {
                _unfinished = true;
                _nextRestore = 0;       // a blueprint can have a thousand: the rest follows in the next ticks, in the same order
                return;
            }
            Waiting waiting = world.Waiting[i];
            SavedDecal decal = waiting.Decal;
            if (!waiting.Failed && !world.Assets.ContainsKey(decal.Asset) && world.Pictures.ContainsKey(decal.Asset))
                held.Add(decal.Grid);
            if (held.Contains(decal.Grid))
                continue;
            if (waiting.Failed || !world.Assets.TryGetValue(decal.Asset, out DecalAsset? asset) || asset == null)
                continue;       // not ready yet, or damaged: then it stays in the save as it is
            Entity? grid = Closest(grids[decal.Grid].Where(g => !waiting.NotOn.Any(n => n.TryGetTarget(out var e) && ReferenceEquals(e, g))),
                waiting.At ?? world.Grids.GetValueOrDefault(decal.Grid));
            if (grid == null)
            {
                waiting.Incomplete = 0;     // when it comes back, its blocks get their time again
                continue;
            }
            if (world.Leaving.Count > 0 && grid.TryGet<CubeGridComponent>() is { } old
                && MovedDecals.CellsUnder([decal]).Any(c => IsLeaving(world, decal.Grid, c, old.GetBlock(new Vector3I(c.X, c.Y, c.Z)))))
                continue;
            bool settled = waiting.Incomplete != 0 && Stopwatch.GetElapsedTime(waiting.Incomplete).TotalSeconds > waiting.Patience;
            TestDecal.RestoreResult result;
            try { result = TestDecal.Restore(client, decal, asset, grid, settled); }
            catch (Exception ex)
            {
                waiting.Failed = true;
                Log.Write($"World: decal \"{decal.Name}\" could not be restored: {ex}");
                if (ex is ContentException && !_toldFull)
                    Tell("Some decals cannot be shown until the game is restarted. They are still saved.");
                _toldFull |= ex is ContentException;
                continue;
            }
            if (result is TestDecal.RestoreResult.NotYet or TestDecal.RestoreResult.BlocksMissing)
            {
                // Behind the loading screen one tick can take many seconds: that does not mean that blocks had time to come.
                if (result == TestDecal.RestoreResult.NotYet || LoadingScreen.On)
                    waiting.Incomplete = 0;
                else if (waiting.Incomplete == 0)
                    waiting.Incomplete = Stopwatch.GetTimestamp();
                continue;
            }
            any = true;
            if (result == TestDecal.RestoreResult.Restored)
            {
                _restored.Restored++;
                if (waiting.Order.Count > 0)
                    TestDecal.Raise(client, decal, waiting.Order);
            }
            else
                _restored.Lost++;
            if (waiting.Loaded && (result == TestDecal.RestoreResult.Lost || waiting.Incomplete != 0 && TestDecal.HasLostMore(decal)))
                _restored.Harmed++;
            world.Waiting.RemoveAt(i--);
        }
        _unfinished = held.Count > 0;
        var (restored, lost, harmed) = _restored;
        _restored = default;
        if (restored + lost == 0)
            return;
        _changed = true;
        Log.Write($"World: restored {restored} decal(s){(lost > 0 ? $", {lost} lost with all their blocks" : "")}, {world.Waiting.Count} still waiting for their grid");
        if (harmed > 0)
            BlocksWereMissing(world, harmed);
    }

    private static Entity? Closest(IEnumerable<Entity> grids, double[]? position)
    {
        List<Entity> all = grids.ToList();
        if (all.Count < 2 || position == null)
            return all.FirstOrDefault();
        var at = new Vector3D(position[0], position[1], position[2]);
        return all.MinBy(g => (g.Data.GetWorldTransform().Position - at).Length());
    }
}
