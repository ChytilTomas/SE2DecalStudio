using System.Collections.Concurrent;
using System.Diagnostics;
using Keen.Game2.Simulation.GameSystems.GridId;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Mathematics;
using SE2Core;
using SE2DecalStudio.Content;

namespace SE2DecalStudio.Game;

/// <summary>
/// Ships without decals that look like a blueprint with decals, most likely because it was placed while the plugin was off. The game does not say what a ship was
/// made from, and one that is built the same proves nothing. So the player is only told, and decides in "Recover": nothing comes onto a ship by itself. Ships that came
/// while the plugin was off are looked for once after loading. For any other ship the player aims at it and opens the studio.
/// </summary>
internal static partial class WorldStore
{
    /// <summary>How far away a ship can be aimed at.</summary>
    private const float AimRange = 100f;
    /// <summary>That many ships are compared: every block of them has to be looked at.</summary>
    private const int MostNewcomers = 100, MostSuggested = 20;
    /// <summary>How long the window waits for the server, which can be busy with the ships that came.</summary>
    private static TimeSpan _patience = TimeSpan.FromSeconds(15);

    /// <param name="LastShip">The highest number of a ship when the world was last saved: the game gives higher ones to new ships. It can be lower than one before, if
    /// that ship is gone, or if it came from a later save of this world. Null: not known.</param>
    /// <param name="Open">Ships that came while the plugin was off and that the player has not decided about. Until they were compared these are all of them.</param>
    /// <param name="Listed">The server has said which ships there are now. Until then a save says what the last one said.</param>
    private sealed record Newcomers(int? LastShip, IReadOnlyCollection<int> Open, bool Listed);

    /// <param name="Blocks">With those that the game made itself, which are in no blueprint.</param>
    private sealed record ShipThere(int Number, string Name, double[] At, int Blocks);

    private static readonly BlueprintScan Decorated = new(() =>
    [
        (Path.Combine(GameFolder, "Blueprints"), RecoverySource.Blueprint),
        // Those of others are only here for a while: the game clears this folder.
        (Path.Combine(Path.GetDirectoryName(GameFolder) ?? GameFolder, "Temp", "UGCContentCache", "Steam"), RecoverySource.Workshop),
    ], Log.Write);

    private static readonly Dismissed Unwanted = new(Path.Combine(OwnFolder, "dismissed-ships.json"), Log.Write);

    /// <summary>Which ship the player aimed at when the studio was opened, and where the player was. Client tick only.</summary>
    private static (int? Ship, Vector3D From) _aimed;

    /// <summary>Client tick, just before the studio opens.</summary>
    public static void LookAhead(Session client)
    {
        _aimed = default;
        try
        {
            VisibleSurface.Hit? hit = TestDecal.Aim(client, AimRange);
            int number = hit is { } at ? GridHelper.GetGridId(at.Grid.Data) : -1;
            _aimed = (number < 0 ? null : number, TestDecal.CameraPosition);
        }
        catch (Exception ex) { Log.Write($"Recovery: it is not known which ship the player aims at: {ex}"); }
    }

    // ---- What is saved about them

    /// <summary>
    /// What a save gets: without waiting decals whose grid was deleted (one that only left the client's view still exists here), and with the highest number of a ship.
    /// </summary>
    private static SavedWorld ForSave(World world, Snapshot saved, Session? server)
    {
        if (server != null && world.Decided)
        {
            LookAtHolograms(world, server);     // one can have been placed a moment ago
            saved = Everything(world);
        }
        return WithHolograms(world, WithShips(world, saved, server));
    }

    private static SavedWorld WithShips(World world, Snapshot saved, Session? server)
    {
        Newcomers ships = world.Newcomers;
        SavedWorld now = ships.LastShip == null ? saved.World : saved.World with { LastShip = ships.LastShip, Suggested = ships.Open };
        // Without it, ships come without their decals, and that must be noticed later.
        bool listed = ships.Listed && Hooks.BlueprintFeature is { On: true };
        if (server == null || (!listed && saved.WaitingFrom >= now.Decals.Count))
            return now;
        try
        {
            HashSet<int> there = GridsOf(server).Select(g => g.Number).ToHashSet();
            if (listed)
                now = now with { LastShip = there.Append(-1).Max(), Suggested = ships.Open.Where(there.Contains).ToList() };
            return saved.WaitingFrom >= now.Decals.Count ? now : now with { Decals = now.Decals.Where((d, i) => i < saved.WaitingFrom || there.Contains(d.Grid)).ToList() };
        }
        catch (Exception ex)
        {
            Log.Write($"World: could not check for deleted grids, all decals are kept: {ex.Message}");
            return now;
        }
    }

    /// <summary>These ships have got decals, or the player does not want any for them. If the decals go again, that does not bring the question back.</summary>
    private static void Answered(World world, IReadOnlyCollection<int> ships)
    {
        if (world.Newcomers.Open.Any(ships.Contains))
            lock (world)
                world.Newcomers = world.Newcomers with { Open = world.Newcomers.Open.Where(n => !ships.Contains(n)).ToList() };
    }

    // ---- After loading

    /// <summary>
    /// Which ships came while the plugin was off, and look like a blueprint with decals? Not on the game's threads. Throws if that world is closed meanwhile, or if
    /// something goes wrong: then the same ships are looked at the next time.
    /// </summary>
    private static async Task<List<RecoveryEntry>> Compare(World world, Session server, WorldOrigin origin)
    {
        long started = Stopwatch.GetTimestamp();
        List<ShipThere> there = await ShipsThere(server, Timeout.InfiniteTimeSpan);
        List<ShipThere> came = [];
        lock (world)
        {
            var (last, open, _) = world.Newcomers;
            if (last != null)
            {
                HashSet<int> decorated = Everything(world).World.Decals.Select(d => d.Grid).Concat(world.Holograms.Saved.Select(h => h.Ship).OfType<int>()).ToHashSet();
                came = there.Where(s => (s.Number > last || open.Contains(s.Number)) && !decorated.Contains(s.Number)).ToList();
            }
            world.Newcomers = new(there.Select(s => s.Number).Append(-1).Max(), came.Select(s => s.Number).ToList(), true);
        }
        if (came.Count == 0)
            return [];
        List<ShipThere> large = came.Where(s => s.Blocks >= BlueprintDecals.Telling).OrderByDescending(s => s.Number).ToList();
        List<RecoveryEntry> found = await Match(server, large.Take(MostNewcomers).Select(s => (s, true, (double?)0)).ToList(), Timeout.InfiniteTimeSpan);
        int all = found.Count;
        found = StillSuggested(found, e => IsWorthIt(origin, e));
        HashSet<int> left = found.Select(e => e.Ship!.Number).ToHashSet(), later = large.Skip(MostNewcomers).Select(s => s.Number).ToHashSet();
        lock (world)        // the player can have decided meanwhile
            world.Newcomers = world.Newcomers with { Open = world.Newcomers.Open.Where(n => left.Contains(n) || later.Contains(n)).ToList() };
        Log.Write($"Blueprint: {came.Count} ship(s) without decals came while Decal Studio was off ({string.Join(", ", came.Take(10).Select(s => s.Number))}{(came.Count > 10 ? ", ..." : "")}), "
                  + $"{left.Count} of them look(s) like a blueprint with decals{(all > found.Count ? $", {all - found.Count} suggestion(s) dismissed before or too small" : "")}"
                  + $"{(later.Count > 0 ? $", {later.Count} are compared the next time" : "")}, {Stopwatch.GetElapsedTime(started).TotalMilliseconds:0} ms"
                  + string.Concat(found.Select(e => $" | {e.Ship!.Number}: \"{e.WorldName}\", {Count(e.World.Decals.Count)}{(e.Lost > 0 ? $", {e.Lost} do not fit" : "")}")));
        return found;
    }

    /// <summary>Of a small ship there can be many that are the same, and the player may have dismissed this one before.</summary>
    private static bool IsWorthIt(WorldOrigin origin, RecoveryEntry entry) =>
        entry.World.Ships[entry.Ship!.Number].BlockCount >= BlueprintDecals.Telling && !Unwanted.Contains(origin, entry.Ship.Number, entry.Ship.Fingerprint);

    /// <summary>Without those that are not suggested any more. If the player aims at the ship, they stay, but not as a suggestion.</summary>
    private static List<RecoveryEntry> StillSuggested(IEnumerable<RecoveryEntry> entries, Func<RecoveryEntry, bool> still) => (
        from e in entries
        let dropped = e.Ship is { Suggested: true } && !still(e)
        where !dropped || e.Ship!.Away == null
        select dropped ? e with { Ship = e.Ship! with { Suggested = false } } : e).ToList();

    /// <summary>Client tick: tells the player what was found.</summary>
    private static void Suggest(World world, Task<List<RecoveryEntry>> compared)
    {
        if (!compared.IsCompletedSuccessfully)
        {
            Log.Write($"Blueprint: ships that came while Decal Studio was off could not be compared with the blueprints: {compared.Exception?.InnerException ?? (object)"cancelled"}");
            return;
        }
        IReadOnlyList<SavedDecal> here = Everything(world).World.Decals;
        List<RecoveryEntry> found = compared.Result.Where(e => BlueprintScan.Judge(e, here) != null).ToList();
        if (found.Count == 0)
            return;
        List<IGrouping<int, RecoveryEntry>> ships = found.GroupBy(e => e.Ship!.Number).ToList();
        static string Short(string name) => BlueprintScan.Tidy(name, 40);
        Offer(ships is not [var one] ? $"{ships.Count} ships have no decals, but look like blueprints that have some."
            : $"{(found[0].Ship!.Name is { Length: > 0 } name ? $"\"{Short(name)}\"" : "A ship")} has no decals. It looks like "
              + (one.Count() == 1 ? $"the blueprint \"{Short(found[0].WorldName)}\", which has {found[0].World.Decals.Count + found[0].Lost + found[0].Elsewhere}."
                  : $"{one.Count()} blueprints that have some."));
    }

    // ---- For "Recover"

    /// <summary>
    /// Decals of blueprints for the ship that the player aims at, and for those that are suggested, the nearest first. Null if that could not be found out. Not on the
    /// game's threads. Never throws.
    /// </summary>
    private static async Task<List<RecoveryEntry>?> OfBlueprints(World world, WorldOrigin origin, Session? server, (int? Ship, Vector3D From) aimed)
    {
        try
        {
            IReadOnlyCollection<int> open = world.Newcomers.Open;
            if (server == null || (aimed.Ship == null && open.Count == 0))
                return [];
            long started = Stopwatch.GetTimestamp();
            List<ShipThere> there = await ShipsThere(server, _patience);
            List<(ShipThere, bool, double?)> ships = there.Where(s => s.Number == aimed.Ship).Select(s => (s, open.Contains(s.Number), (double?)null)).ToList();
            ships.AddRange(there.Where(s => s.Number != aimed.Ship && open.Contains(s.Number)).Select(s => (Ship: s, Away: (new Vector3D(s.At[0], s.At[1], s.At[2]) - aimed.From).Length()))
                .OrderBy(s => s.Away).Take(MostSuggested).Select(s => (s.Ship, true, (double?)s.Away)));
            // Right after loading, those that are open have not been compared yet.
            List<RecoveryEntry> found = StillSuggested(await Match(server, ships, _patience), e => IsWorthIt(origin, e));
            Log.Write($"Recovery: {found.Count} blueprint(s) with decals for {ships.Count} ship(s){(aimed.Ship is { } at ? $", the player aims at {at}" : "")}, in {Stopwatch.GetElapsedTime(started).TotalMilliseconds:0} ms");
            return found;
        }
        catch (Exception ex)
        {
            Log.Write($"Recovery: blueprints cannot be compared now: {(ex is TimeoutException ? "the server does not answer" : ex)}");
            return null;
        }
    }

    private static async Task<List<RecoveryEntry>> Match(Session server, IReadOnlyList<(ShipThere Ship, bool Suggested, double? Away)> ships, TimeSpan patience)
    {
        List<DecoratedBlueprint> blueprints = Decorated.Find();
        // The others are too small to be one of them.
        ships = ships.Where(s => blueprints.Any(b => b.Ships.Any(k => s.Ship.Blocks * 2 >= k.BlockCount))).ToList();
        if (ships.Count == 0)
            return [];
        Dictionary<int, ShipPlan> plans = await PlansOf(server, ships.Select(s => s.Ship.Number).ToList(), patience);
        return Decorated.Match(from s in ships
                               where plans.ContainsKey(s.Ship.Number)
                               let plan = plans[s.Ship.Number]
                               select (new BareShip(s.Ship.Number, s.Ship.Name, s.Ship.At, plan.Fingerprint, s.Suggested, s.Away), plan), blueprints);
    }

    /// <summary>The player does not want decals for the ship of this entry. It can still be aimed at.</summary>
    public static void Dismiss(RecoveryEntry entry)
    {
        if (Recovery is not { Busy: false } view || _current is not { Origin: { } origin } world || entry.Ship is not { Suggested: true } ship)
            return;
        Answered(world, [ship.Number]);
        Task.Run(() => Unwanted.Add(origin, ship.Number, ship.Fingerprint));
        Log.Write($"Recovery: the player does not want decals for ship {ship.Number} \"{ship.Name}\"");
        Recovery = view with
        {
            Result = "This ship will not be suggested again.",
            Entries = [.. OnBareShips(world, view.Entries.Select(i => i.Entry), Everything(world).World.Decals), .. view.Entries.Where(i => i.Entry.Ship == null)],
        };
    }

    // ---- What only the server knows, and only on its own thread

    private const double ServerMilliseconds = 3;        // in one tick

    /// <summary>In the order they were asked. Each gets the server that ticks, and says whether it is done.</summary>
    private static readonly ConcurrentQueue<Func<Session, bool>> Questions = new();

    /// <summary>The task is cancelled if that world is closed and another one opened.</summary>
    /// <param name="step">Called once in each tick until it has the answer. It must not take long.</param>
    private static Task<T> AskServer<T>(Session server, TimeSpan patience, Func<Session, T?> step) where T : class
    {
        var answer = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var asked = new WeakReference<Session>(server);
        Questions.Enqueue(there =>
        {
            try
            {
                if (!asked.TryGetTarget(out Session? right) || !ReferenceEquals(there, right))
                    answer.TrySetCanceled();
                else if (step(there) is { } found)
                    answer.TrySetResult(found);
                else
                    return false;
            }
            catch (Exception ex) { answer.TrySetException(ex); }
            return true;
        });
        return answer.Task.WaitAsync(patience);
    }

    private static Task<List<ShipThere>> ShipsThere(Session server, TimeSpan patience) => AskServer(server, patience, there =>
        GridsOf(there).Where(g => g.Number >= 0).DistinctBy(g => g.Number).Select(g =>
        {
            CubeGridComponent grid = g.Grid.TryGet<CubeGridComponent>()!;
            Vector3D at = g.Grid.Data.GetWorldTransform().Position;
            return new ShipThere(g.Number, BlueprintScan.Tidy(grid.DisplayName.ToString()), [at.X, at.Y, at.Z], grid.CubeBlockStorage.CubeBlockCount);
        }).ToList());

    /// <summary>
    /// All blocks of these ships, over several ticks if there are many. A block that comes or goes meanwhile can be missed: then the ship is only nearly the same.
    /// </summary>
    private static async Task<Dictionary<int, ShipPlan>> PlansOf(Session server, IReadOnlyList<int> ships, TimeSpan patience)
    {
        var blocks = new List<(Vector3I, Guid, IntegerOrientation)>[ships.Count];
        int ship = 0, next = 0;
        await AskServer<object>(server, patience, there =>
        {
            long started = Stopwatch.GetTimestamp();
            Dictionary<int, Entity> grids = GridsOf(there).DistinctBy(g => g.Number).ToDictionary(g => g.Number, g => g.Grid);
            for (int looked = 1; ship < ships.Count; (ship, next) = (ship + 1, 0))
            {
                List<(Vector3I, Guid, IntegerOrientation)> found = blocks[ship] ??= [];
                Span<CubeBlockComponent?> all = grids.TryGetValue(ships[ship], out Entity? grid) ? grid.TryGet<CubeGridComponent>()!.CubeBlockStorage.GetAllCubeBlocks() : [];
                while (next < all.Length)
                {
                    if (looked++ % 256 == 0 && Stopwatch.GetElapsedTime(started).TotalMilliseconds > ServerMilliseconds)
                        return null;
                    if (all[next++] is { Generated: false } block)
                        found.Add((block.GetFirstOccupiedCell(), block.Definition.Guid, block.BlockOrientation));
                }
            }
            return ships;
        });
        return ships.Zip(blocks).Where(s => s.Second.Count > 0).ToDictionary(s => s.First, s => Blueprints.PlanOf(s.Second));
    }
}
