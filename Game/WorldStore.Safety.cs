using System.Collections.Concurrent;
using System.Diagnostics;
using System.Security.Cryptography;
using Keen.Game2.Game.SessionComponents;
using Keen.Game2.Simulation.GameSystems.GridId;
using Keen.Game2.Simulation.GameSystems.ProceduralGeneration;
using Keen.Game2.Simulation.GameSystems.UserMessages;
using Keen.Game2.Simulation.RuntimeSystems.CoreScenes;
using Keen.Game2.Simulation.RuntimeSystems.Saves;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Filesystem;
using Keen.VRage.Library.Localization;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Utils;
using SE2Core;
using SE2DecalStudio.Content;

namespace SE2DecalStudio.Game;

/// <summary>
/// The part that keeps decals from being lost: what to do when a save has none (<see cref="Decide"/>), copies outside the saves (<see cref="Unsafe"/>,
/// <see cref="AfterWriting"/>), and what the server knows about the ships, by which decals are recognised (<see cref="ServerTick"/>).
/// </summary>
internal static partial class WorldStore
{
    /// <summary>The game writes an autosave into a folder of this name first.</summary>
    private static readonly string AutosaveEnd = AutosaveSlots.GetTempContainerName("");

    // ---- Which world this is

    /// <summary>What was found out about a world that was just opened, in the order it is found out.</summary>
    private sealed class Opening
    {
        public required WorldOrigin Now;            // as the game says
        public required bool IsBackup;
        public required Task<Findings> Search;
        public Survey? Survey;
    }

    /// <param name="Origin">With the number the world has from now on.</param>
    /// <param name="Main">The decal file of the main save, if it matters.</param>
    private sealed record Findings(WorldOrigin Origin, DecalFile Main, string? MainSum, DateTime MainSaved, WorldRelation MainRelation, int Copies);

    // Weak: a world that is gone must be free to go.
    private static readonly WeakReference<Session?> HeldServer = new(null);
    private static readonly WeakReference<WorldSessionComponent?> HeldGame = new(null);

    /// <summary>Once a second on the engine's thread, the only one that may look through its entities.</summary>
    public static void EngineTick()
    {
        if (Sessions.Server is not { } server || (HeldServer.TryGetTarget(out Session? known) && ReferenceEquals(known, server))
            || Singleton<VRageCore>.Instance.Engine?.Scene?.UserObject is not GameCoreScene scene)
            return;
        foreach (Entity e in scene.Entities)
            if (e.TryGet<WorldSessionComponent>() is { } game && ReferenceEquals(game.OwnedSession, server))
            {
                HeldGame.SetTarget(game);
                HeldServer.SetTarget(server);
                return;
            }
    }

    /// <summary>What the game knows about the save. Null if it is not known (yet).</summary>
    private static WorldSessionComponent? GameOf(World world)
    {
        try
        {
            if (world.Journal != null && world.Journal.TryGetTarget(out AssetJournalSaveComponent? journal) && journal.Entity?.TryGet<WorldSessionComponent>() is { } game)
                return game;
        }
        catch (Exception) { }       // that world is gone
        return HeldServer.TryGetTarget(out Session? server) && ReferenceEquals(server, world.Server) && HeldGame.TryGetTarget(out WorldSessionComponent? held) ? held : null;
    }

    private static string? _gameFolder;

    /// <summary>Where the game keeps saves and blueprints. Only ever read from.</summary>
    private static string GameFolder
    {
        get
        {
            if (_gameFolder != null)
                return _gameFolder;
            string? root = null;
            try { root = Bind.ReadAs<RootFileSystem>(FileSystem.AppData, "_files")?.GetBasePath(); }
            catch (Exception ex) { Log.Write($"World: the game does not say where its saves are: {ex.Message}"); }
            return _gameFolder = root ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SpaceEngineers2", "AppData");
        }
    }

    private static string Saves => Path.Combine(GameFolder, "SaveGames");

    /// <summary>
    /// Finds out whether the decals of the opened save can be used, or, if it has none, those of the main save. A few steps over some ticks: files are read in the
    /// background, ships are looked at by the server.
    /// </summary>
    /// <returns>Whether it is decided.</returns>
    private static bool Decide(World world, Session server)
    {
        try
        {
            if (world.Opening is not { } opening)
            {
                WorldSessionComponent? game = GameOf(world);
                double waited = Stopwatch.GetElapsedTime(world.Since).TotalSeconds;
                if (game == null && waited < 20)
                    return false;
                string id = game?.SaveContainerId?.ToString() ?? "", folder = SaveScan.IsFolder(id) ? id : "";
                // A scenario that is played without a save has none. Else the game says it as soon as it has loaded the world.
                if (world.FromSave && id == "" && waited < (world.Own.State == DecalFileState.Missing ? 20 : 5))
                    return false;
                var now = new WorldOrigin
                {
                    Game = server.SessionComponents.TryGet<GameSaveInfoSessionComponent>()?.PersistentID ?? Guid.Empty,
                    Seed = server.SessionComponents.TryGet<WorldSeedProviderSessionComponent>()?.Seed,
                    Name = game?.DisplayName ?? folder, Folder = folder, Saved = DateTime.UtcNow,
                };
                bool backup = game?.SaveBackupId != null;
                if (id != folder)
                    world.FromSave = false;         // a scenario: a new world
                string saves = Saves;
                world.Opening = new Opening { Now = now, IsBackup = backup, Search = Task.Run(() => Search(world, now, backup, saves)) };
                Log.Write($"World: \"{now.Name}\" in \"{id}\"{(backup ? $", opened from {game!.SaveBackupId}" : "")}{(world.OpenedSaved is { } at ? $", saved {at:yyyy-MM-dd HH:mm:ss} UTC" : "")}, seed {now.Seed}, game id {now.Game}");
                return false;
            }
            if (!opening.Search.IsCompleted)
                return false;
            Findings found = opening.Search.GetAwaiter().GetResult();
            bool foreign = world.Own.World?.Origin is { } from && WorldOrigin.OtherSeed(from, opening.Now);
            // Only what does not belong here for certain has to be compared with the ships.
            SavedWorld? doubted = foreign ? world.Own.World : world.Own.State == DecalFileState.Missing ? found.Main.World : null;
            FitResult[] fits = [];
            if (doubted is { Decals.Count: > 0 })
            {
                opening.Survey ??= Ask([doubted]);
                if (opening.Survey.Ships == null && Stopwatch.GetElapsedTime(opening.Survey.Asked).TotalSeconds < 10)
                    return false;
                if (opening.Survey.Ships == null)
                    Log.Write("World: the server did not say what ships there are.");
                fits = ShipCheck.Judge(doubted, foreign ? WorldRelation.Copy : found.MainRelation, opening.Survey.Ships ?? NoShips, []);
            }
            LoadDecision decision = LoadDecision.Make(new()
            {
                Own = world.Own.State, OwnUnsettled = world.Own.World?.Unsettled == true, OwnFromElsewhere = foreign, OpenedSaved = world.OpenedSaved, IsCopyOfMain = opening.IsBackup,
                Main = found.Main.State, MainSaved = found.MainSaved, MainRelation = found.MainRelation,
                // Without an answer nothing counts as fitting.
                Checked = opening.Survey is { Ships: null } ? fits.Length : fits.Count(f => f.Fit != DecalFit.ShipGone), Fitting = fits.Count(f => f.CanRecover),
                Copies = world.FromSave ? found.Copies : 0,         // a new world misses nothing
            });
            Carry(world, found, decision, fits);
        }
        catch (Exception ex)
        {
            Log.Write($"World: finding out about this world's decals failed: {ex}");
            // In another folder than the file says it counts as a copy. What the main save has is copied before it is replaced.
            world.Origin ??= WorldOrigin.Enter(world.Own.World?.Origin, world.Opening?.Now ?? new WorldOrigin(), (_, _) => true);
            if (world.Own.State == DecalFileState.HasDecals)
                world.Loaded = world.Own.World;
            else if (world.Own.State == DecalFileState.Missing || world.Own.World?.Unsettled == true)
            {
                world.Unsettled = true;
                Offer("It could not be found out whether this world had decals.");
            }
        }
        (world.Opening, world.Decided, _changed) = (null, true, true);
        if (Hooks.BlueprintFeature is { On: true } && world.Origin is { } origin)
            world.Comparing = Task.Run(() => Compare(world, server, origin));
        return true;
    }

    private static readonly ILookup<int, ShipNow> NoShips = Array.Empty<ShipNow>().ToLookup(_ => 0);

    /// <summary>Background thread.</summary>
    private static Findings Search(World world, WorldOrigin now, bool backup, string saves)
    {
        DecalFile main = DecalFile.Missing;
        string? sum = null;
        DateTime saved = default;
        if (world.Own.State == DecalFileState.Missing && now.Folder != "")
        {
            string path = SaveScan.MainFile(saves, now.Folder);
            byte[]? file = DecalFile.Load(path);
            if (file != null)
                (main, sum) = (DecalFile.Examine(file), Sum(file));
            if (main.State != DecalFileState.Missing)
                saved = SaveScan.SavedAt(main.World, path);
        }
        WorldOrigin origin = WorldOrigin.Enter(world.Own.World?.Origin ?? main.World?.Origin, now,
            (folder, number) =>
            {
                if (folder != Path.GetFileName(folder))
                    return false;
                try { return DecalFile.Examine(DecalFile.Load(SaveScan.MainFile(saves, folder))).World?.Origin?.World == number; }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return true; }       // it is there, but in use
            });
        origin = origin with { Saved = world.Own.World?.Origin?.Saved ?? world.OpenedSaved ?? now.Saved };
        int copies = world.Own.State == DecalFileState.Missing ? Copies.List().Count(c => c.Origin.To(origin) != WorldRelation.Unrelated) : 0;
        return new(origin, main, sum, saved, SaveScan.InOwnFolder(main.World?.Origin, now), copies);
    }

    private static void Carry(World world, Findings found, LoadDecision decision, FitResult[] fits)
    {
        world.Origin = found.Origin;
        Log.Write($"World: this is world {found.Origin.World}{(found.Origin.Earlier.Length > 0 ? $", a copy of {found.Origin.Earlier[^1]}" : "")} | the save's own file: {world.Own.State}, the main save's: {found.Main.State} | {decision.Action}"
                  + $"{(decision.Reason != null ? $": {decision.Reason}" : "")}{(fits.Length > 0 ? $" | {string.Join(", ", fits.GroupBy(f => f.Fit).Select(g => $"{g.Count()} {g.Key}"))}" : "")}");
        SavedWorld? own = world.Own.World, main = found.Main.World;
        world.Unsettled = decision.Offer;
        // Which ships there were only counts for this very world, and does not depend on its decals.
        SavedWorld? known = decision.Action == LoadAction.Hold ? null : world.Own.State != DecalFileState.Missing ? own : found.MainRelation == WorldRelation.Same ? main : null;
        if (known?.Origin is { } from && !WorldOrigin.OtherSeed(from, found.Origin))
            world.Newcomers = new(known.LastShip, known.Suggested, false);
        // What waits is only of use where its holograms are.
        LoadHolograms(world, own != null ? own.Origin is { } made && WorldOrigin.OtherSeed(made, found.Origin) ? null : own : OnlyWaits(world, found, decision) ? main : null);
        switch (decision.Action)
        {
            case LoadAction.UseOwn when own!.Decals.Count > 0:
                bool whole = fits.All(f => f.Fit is DecalFit.Fits or DecalFit.ShipGone);        // compared only if it is from elsewhere
                KeepSoon(world, own, found.Origin, world.OwnSum, whole ? RecoveryReason.Saved : RecoveryReason.BeforeLoss);
                world.Loaded = world.Before = whole ? own : Fitting(own, fits);
                if (!whole)
                    Tell("Some decals of this save did not fit its ships. All are kept: Decal Studio > Recover.");
                world.Saved = new Snapshot(world.Loaded, world.Loaded.Decals.Count);
                break;
            case LoadAction.UseMain:
                SavedWorld fitting = Fitting(main!, fits);
                bool all = fits.All(f => f.Fit == DecalFit.Fits);
                world.Saved = new Snapshot(fitting, fitting.Decals.Count);
                world.Loaded = fitting;
                LoadHolograms(world, fitting);
                _ = Task.Run(() => PrepareAssets(world, fitting.Pictures));
                KeepSoon(world, main!, main!.Origin ?? found.Origin, found.MainSum, all ? RecoveryReason.Saved : RecoveryReason.BeforeLoss);
                Tell($"{decision.Reason}{(all ? "" : " Some did not fit any more.")}");
                break;
            case LoadAction.Hold:
                world.Saved = new Snapshot(SavedWorld.Empty, 0);
                if (own is { Decals.Count: > 0 })
                    KeepSoon(world, own, own.Origin ?? found.Origin, world.OwnSum, RecoveryReason.BeforeReplacing);
                else if (main is { Decals.Count: > 0 })
                    KeepSoon(world, main, main.Origin ?? found.Origin with { Saved = found.MainSaved }, found.MainSum, RecoveryReason.BeforeReplacing);
                break;
        }
        if (decision.Offer)
            Offer(decision.Reason!);
        else if (decision is { Action: LoadAction.Hold, Reason: { } reason })
            Tell(reason);
    }

    /// <summary>An autosave from without the plugin, and nothing of its main save has shown yet: that is no save without decals. The same conditions as for those that show.</summary>
    private static bool OnlyWaits(World world, Findings found, LoadDecision decision) =>
        decision is { Action: LoadAction.StartEmpty, Offer: false } && found.Main is { State: DecalFileState.Empty, World.Holograms.Count: > 0 } && found.MainRelation != WorldRelation.Unrelated
        && !(world.OpenedSaved is { } opened && found.MainSaved > opened.AddSeconds(5));

    /// <summary>One whose ship is not here waits for it, like any other decal.</summary>
    private static SavedWorld Fitting(SavedWorld decals, FitResult[] fits)
    {
        var anew = new Dictionary<object, SavedDecal>(ReferenceEqualityComparer.Instance);
        foreach (var (decal, fit) in decals.Decals.Zip(fits))
            if (fit.CanRecover || fit.Fit == DecalFit.ShipGone)
                anew[decal.Mark] = decal.Anew(fit.Gone);
        // Those that wait still have to come above the same ones.
        return decals.Only(decals.Decals.Select(d => anew.GetValueOrDefault(d.Mark)).OfType<SavedDecal>()) with
        {
            Holograms = decals.Holograms.Select(h => h with { Order = h.Order.Select(m => anew.TryGetValue(m, out SavedDecal? now) ? now.Mark : m).ToList() }).ToList(),
            Pictures = decals.Pictures,
        };
    }

    // ---- Copies outside the saves

    /// <summary>Where the log and the library of pictures are.</summary>
    private static string OwnFolder => Path.GetDirectoryName(Log.Path) ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SpaceEngineers2", "DecalStudio");

    private static readonly RecoveryStore Copies = new(Path.Combine(OwnFolder, "Recovery"),
        () =>
        {
            TestDecalSettings settings = TestDecalSettings.Load();
            return new(settings.RecoveryCopies, (long)settings.RecoveryMegabytes << 20);
        }, Log.Write);

    private static string Sum(byte[] file) => Convert.ToHexString(SHA256.HashData(file));

    /// <summary>Makes a copy in the background.</summary>
    /// <param name="sum">Of the file with these decals.</param>
    private static void KeepSoon(World world, SavedWorld decals, WorldOrigin origin, string? sum, RecoveryReason reason) => Task.Run(() => KeepNow(world, decals, origin, sum, reason));

    private static bool KeepNow(World world, SavedWorld decals, WorldOrigin origin, string? sum, RecoveryReason reason)
    {
        try
        {
            long started = Stopwatch.GetTimestamp();
            bool made = Copies.Keep(decals, origin, reason);
            if (sum != null)
                world.Safe[sum] = true;
            Log.Write($"Recovery: {(made ? "copied" : "there is a copy of")} the {decals.Decals.Count} decal(s) of \"{origin.Name}\" ({reason}), {Stopwatch.GetElapsedTime(started).TotalMilliseconds:0} ms");
            return true;
        }
        catch (Exception ex)
        {
            Log.Write($"Recovery: MAKING A COPY FAILED ({reason}): {ex}");
            return false;
        }
    }

    /// <summary>The world as it is saved now. Under another name it is another world from here on.</summary>
    private static WorldOrigin? SavingTo(World world, string folder)
    {
        if (!SaveScan.IsFolder(folder))
            folder = "";        // an autosave of a world that has none yet
        if (world.Origin is not { } origin)
            return world.Own.World?.Origin;     // saved right after loading: as it came
        if (origin.Folder == "")
            origin = origin with { Folder = folder };
        else if (folder != "" && !origin.IsIn(folder))
        {
            origin = origin.Copied(folder) with { Name = folder };
            Log.Write($"World: saved under another name, \"{folder}\" is world {origin.World} now");
        }
        origin = origin with { Saved = DateTime.UtcNow };
        try
        {
            // The game has the new name only after saving under it.
            WorldSessionComponent? game = GameOf(world);
            if (game?.SaveContainerId?.ToString() == folder)
                origin = origin with { Name = game.DisplayName ?? origin.Name };
            origin = origin with { Game = world.Server?.SessionComponents.TryGet<GameSaveInfoSessionComponent>()?.PersistentID ?? origin.Game };
        }
        catch (Exception ex) { Log.Write($"World: the game does not say its name for this world: {ex.Message}"); }
        return world.Origin = origin;
    }

    /// <summary>
    /// Called before the decal file of a main save is replaced: makes sure that there is a copy of the decals in it.
    /// </summary>
    /// <returns>The file, if it could not be copied: then it has to stay in the save under another name. Throws if it cannot even be read.</returns>
    private static byte[]? Unsafe(World world, string folder, WorldOrigin? origin)
    {
        if (DecalFile.Load(SaveScan.MainFile(Saves, folder)) is not { } file || Sum(file) is var sum && world.Safe.ContainsKey(sum))
            return null;
        DecalFile old = DecalFile.Examine(file);
        if (old.State is DecalFileState.Damaged or DecalFileState.OtherVersion)
            return file;
        if (old.World is not { Decals.Count: > 0 } decals)
            return null;
        bool known = sum == world.OwnSum || sum == world.Written;
        WorldOrigin of = decals.Origin ?? (origin ?? new WorldOrigin { World = Guid.NewGuid(), Name = folder, Folder = folder }) with { Saved = SaveScan.SavedAt(null, SaveScan.MainFile(Saves, folder)) };
        bool safe = KeepNow(world, decals, of, sum, known ? RecoveryReason.Saved : RecoveryReason.BeforeReplacing);
        if (!known && safe)
            Tell($"The save had {Count(decals.Decals.Count)} from another time. They are kept: Decal Studio > Recover.");
        return safe ? null : file;
    }

    private static void AfterWriting(World world, SavedWorld decals, WorldOrigin origin, byte[] file)
    {
        string sum = Sum(file);
        world.Written = sum;
        if (decals.Decals.Count > 0)
            KeepSoon(world, decals, origin, sum, RecoveryReason.Saved);
    }

    /// <summary>Decals lost blocks since the world was saved: these were removed without the plugin, or a mod with these blocks is missing.</summary>
    private static void BlocksWereMissing(World world, int count)
    {
        if (world.Before is not { } before || world.Origin is not { } origin)
            return;
        world.Before = null;        // once for all of them
        KeepSoon(world, before, before.Origin ?? origin, null, RecoveryReason.BeforeLoss);
        Tell($"Blocks under {Count(count)} are missing since the last save. The decals are kept: Decal Studio > Recover.");
    }

    private static string Count(int decals) => decals == 1 ? "1 decal" : $"{decals} decals";

    // ---- Telling the player

    private static readonly ConcurrentQueue<string> Messages = new();
    private static long _nextMessage;

    /// <summary>Decals that were not loaded can be recovered: the studio points at it until it was looked at.</summary>
    public static bool Offered { get; private set; }

    private static void Offer(string reason)
    {
        Offered = true;
        Tell($"{reason} Decal Studio > Recover.");
    }

    /// <summary>Any thread. Shown as one of the game's own messages.</summary>
    public static void Tell(string text) => Messages.Enqueue(text);

    private static void ShowMessages(Session client, World world)
    {
        // Not while the world still appears.
        if (Messages.IsEmpty || Stopwatch.GetTimestamp() < _nextMessage || Stopwatch.GetElapsedTime(world.Since).TotalSeconds < 5 || !Messages.TryDequeue(out string? text))
            return;
        _nextMessage = Stopwatch.GetTimestamp() + 3 * Stopwatch.Frequency;
        Log.Write($"Message: {text}");
        try
        {
            var message = new UserMessage { TitleId = Dialog.Text("Decal Studio"), ContentId = Dialog.Text(text), TextTimeout = TimeSpan.FromSeconds(12) };
            client.SessionComponents.ForEach((IUserMessages m) => m.DisplayMessage(message));
        }
        catch (Exception ex) { Log.Write($"Message: could not be shown: {ex.Message}"); }
    }

    // ---- What the server knows about the ships

    /// <summary>A question to the server: what is in these cells?</summary>
    private sealed class Survey(Dictionary<int, HashSet<Cell>> wanted)
    {
        public readonly Dictionary<int, HashSet<Cell>> Wanted = wanted;
        public readonly long Asked = Stopwatch.GetTimestamp();
        /// <summary>The answer, null until it is there.</summary>
        public volatile ILookup<int, ShipNow>? Ships;
    }

    /// <summary>All ships of a session with their numbers, -1 for one that has none. Only on the session's own thread.</summary>
    private static IEnumerable<(int Number, Entity Grid)> GridsOf(Session session) => session.GetEntitiesOfType<CubeGridComponent>().Select(g => (GridHelper.GetGridId(g.Data), g));

    private static readonly ConcurrentQueue<Survey> Surveys = new();
    private static long _nextLook;
    private static bool _looksFailed;

    private static Survey Ask(IEnumerable<SavedWorld> worlds)
    {
        var survey = new Survey(ShipCheck.Wanted(worlds));
        Surveys.Enqueue(survey);
        return survey;
    }

    /// <summary>On the server's thread, after its tick.</summary>
    public static void ServerTick(Session server)
    {
        while (Surveys.TryDequeue(out Survey? survey))
            Answer(survey, server);
        if (Questions.TryPeek(out Func<Session, bool>? question) && question(server))
            Questions.TryDequeue(out _);

        long now = Stopwatch.GetTimestamp();
        if (now < _nextLook)
            return;
        _nextLook = now + Stopwatch.Frequency / 2;
        if (Of(server) is not { } world)
            return;
        world.There = GridsOf(server).Select(g => g.Number).ToHashSet();
        if (world.Decided)
            LookAtHolograms(world, server);
        if (_looksFailed || !world.Decided)
            return;
        try { Remember(world, server); }
        catch (Exception ex)
        {
            _looksFailed = true;
            Log.Write($"World: ships cannot be described any more, recovery will only compare blocks: {ex}");
        }
        // With a thousand decals it takes a while: never more than a twentieth of the time.
        _nextLook = Math.Max(_nextLook, Stopwatch.GetTimestamp() + (Stopwatch.GetTimestamp() - now) * 20);
    }

    /// <summary>Only on the session's own thread.</summary>
    private static void Answer(Survey survey, Session session) =>
        survey.Ships = GridsOf(session).Where(g => survey.Wanted.ContainsKey(g.Number))
            .Select(g => (g.Number, Ship: Look(g.Grid, survey.Wanted[g.Number]))).ToList().ToLookup(s => s.Number, s => s.Ship);

    private static ShipNow Look(Entity grid, HashSet<Cell> cells)
    {
        CubeGridComponent component = grid.TryGet<CubeGridComponent>()!;
        Vector3D at = grid.Data.GetWorldTransform().Position;
        return new(component.DisplayName.ToString() ?? "", [at.X, at.Y, at.Z], Kinds(component, cells));
    }

    private static Dictionary<Cell, string> Kinds(CubeGridComponent grid, IEnumerable<Cell> cells)
    {
        var kinds = new Dictionary<Cell, string>();
        foreach (Cell cell in cells)
            if (grid.GetBlock(new Vector3I(cell.X, cell.Y, cell.Z))?.TryGet<CubeBlockComponent>() is { } block)
                kinds[cell] = Blueprints.KindOf(block.Definition.Guid, block.BlockOrientation);
        return kinds;
    }

    /// <summary>Describes one ship at a time, when decals were added or a minute has passed.</summary>
    private static void Remember(World world, Session server)
    {
        ILookup<int, SavedDecal> decals = world.Saved.World.Decals.ToLookup(d => d.Grid);
        foreach (int gone in world.Ships.Keys.Where(k => !decals.Contains(k)).ToList())
            world.Ships.TryRemove(gone, out _);
        var due = decals.Where(g => !world.Ships.TryGetValue(g.Key, out var known) || known.Decals != g.Count() || Stopwatch.GetElapsedTime(known.At).TotalSeconds > 60)
            .OrderBy(g => world.Ships.TryGetValue(g.Key, out var known) ? known.At : 0).ToList();
        if (due.Count == 0)
            return;
        Dictionary<int, Entity> grids = GridsOf(server).DistinctBy(g => g.Number).ToDictionary(g => g.Number, g => g.Grid);
        foreach (var ship in due)
        {
            if (!grids.TryGetValue(ship.Key, out Entity? grid) || grid.TryGet<CubeGridComponent>() is not { } component)
                continue;
            var lowest = new PriorityQueue<Cell, uint>(ShipCheck.MarkCount + 1, Comparer<uint>.Create((a, b) => b.CompareTo(a)));       // the highest comes out first
            int count = 0;
            foreach (CubeBlockComponent? block in component.CubeBlockStorage.GetAllCubeBlocks())
            {
                if (block == null)
                    continue;
                count++;
                Vector3I c = block.GetFirstOccupiedCell();
                var cell = new Cell(c.X, c.Y, c.Z);
                lowest.Enqueue(cell, cell.Scatter);
                if (lowest.Count > ShipCheck.MarkCount)
                    lowest.Dequeue();
            }
            IEnumerable<Cell> under = ship.SelectMany(d => d.Blocks).Where(b => b.Length == 3).Select(b => new Cell(b[0], b[1], b[2]));
            world.Ships[ship.Key] = (SavedShip.Of(component.DisplayName.ToString() ?? "", count, Kinds(component, under), Kinds(component, lowest.UnorderedItems.Select(i => i.Element))), ship.Count(), Stopwatch.GetTimestamp());
            return;
        }
    }
}
