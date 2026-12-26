using System.Diagnostics;
using Keen.VRage.Core.Game.Systems;
using SE2Core;
using SE2DecalStudio.Content;
using SE2DecalStudio.Ui;

namespace SE2DecalStudio.Game;

/// <summary>
/// "Recover" in the studio: finds decals of this world in recovery copies and saves, compares them with the ships, and brings back what the player
/// chooses. Also those of blueprints for ships that have none, see WorldStore.Blueprints.cs. Only the client tick changes anything; the window reads <see cref="Recovery"/>.
/// </summary>
internal static partial class WorldStore
{
    private sealed record Order(RecoveryEntry Entry, IReadOnlyList<int> Decals, bool Replace);

    /// <summary>Null while the window does not show it.</summary>
    public static RecoveryView? Recovery { get; private set; }

    /// <summary>There is something to bring back, or the player was told to look. Never in someone else's world, which saves nothing here.</summary>
    public static bool CanRecover => _current is { Decided: true, Origin: not null } && (Offered || Recovery is { HasUse: true });

    private static Task<List<RecoveryEntry>>? _finding;
    private static Task<List<RecoveryEntry>?>? _matching;       // blueprints: the states of this world do not wait for them
    private static Survey? _survey;
    private static Order? _order;
    private static Task<bool>? _safety;
    private static bool _open, _look;

    /// <summary>For the studio, which shows whether there is anything to recover. The next client tick starts it.</summary>
    public static void LookForRecovery() => (_open, _look) = (false, true);

    public static void OpenRecovery()
    {
        if (_current is not { Origin: { } origin } world)
            return;
        (Offered, _open, world.Unsettled) = (false, true, false);       // from here on it is the player's decision
        if (_order != null)
            return;             // it is shown when that is done
        Search(world, origin);
    }

    private static void Search(World world, WorldOrigin origin)
    {
        _look = false;
        Recovery = (Recovery ?? new RecoveryView()) with { Busy = true, Failed = false, Result = null };
        string saves = Saves;
        _survey = null;
        var (server, aimed) = (world.Server, _aimed);
        _matching = Task.Run(() => OfBlueprints(world, origin, server, aimed));
        _finding = Task.Run(() =>
        {
            long started = Stopwatch.GetTimestamp();
            List<RecoveryEntry> found = SaveScan.Find(saves, origin, Copies, Log.Write);
            Log.Write($"Recovery: found {found.Count} state(s) with decals of world {origin.World}, {found.Count(e => e.Source == RecoverySource.Copy)} of them recovery copies, in {Stopwatch.GetElapsedTime(started).TotalMilliseconds:0} ms");
            return found;
        });
    }

    /// <summary>Not while something is being recovered: that ends first.</summary>
    public static void CloseRecovery()
    {
        (_open, _look) = (false, false);
        if (_order == null || _current == null)
            (Recovery, _finding, _matching, _survey, _order, _safety) = (null, null, null, null, null, null);
    }

    /// <param name="decals">Which ones of the entry.</param>
    /// <param name="replace">All others are removed. Not possible with those of a blueprint: they are for one ship.</param>
    public static void Recover(RecoveryEntry entry, IReadOnlyList<int> decals, bool replace)
    {
        if (Recovery is not { Busy: false } view || _current is not { Origin: { } origin } world || decals.Count == 0)
            return;
        Publish(world);
        SavedWorld now = world.Saved.World;
        _order = new Order(entry, decals, replace && entry.Ship == null);
        Recovery = view with { Busy = true, Result = null };
        // Those of a blueprint only come to the others, and undo takes them away again.
        _safety = now.Decals.Count == 0 || entry.Ship != null ? Task.FromResult(true) : Task.Run(() => KeepNow(world, now, origin with { Saved = DateTime.UtcNow }, null, RecoveryReason.BeforeRecovery));
    }

    /// <summary>Client tick.</summary>
    private static void TickRecovery(World world)
    {
        if (_look && _order == null && world.Origin is { } origin)
            Search(world, origin);
        if (Recovery == null)
            return;
        try
        {
            if (_order is { } order && _safety is { IsCompleted: true } safety)
            {
                (_order, _safety) = (null, null);
                if (!safety.Result)
                {
                    Tell("Nothing was recovered: the safety copy could not be made.");
                    Recovery = Recovery with { Busy = false, Failed = true, Result = "Nothing was changed: the safety copy could not be made. See the log." };
                    return;
                }
                var (count, whyNot) = Carry(world, order);
                if (!_open)
                {
                    bool look = _look;
                    CloseRecovery();
                    _look = look;
                    return;
                }
                OpenRecovery();         // what is there has changed
                Recovery = Recovery! with { Result = whyNot != null ? $"Nothing was changed: this ship {whyNot}." : $"Recovered {Count(count)}.{(order.Replace ? " The others are in a new recovery copy." : "")}" };
                return;
            }
            if (_finding is { IsCompleted: true } finding)
            {
                List<RecoveryEntry> states = finding.GetAwaiter().GetResult();
                _survey ??= Ask(states.Select(e => e.World));
                TimeSpan waited = Stopwatch.GetElapsedTime(_survey.Asked);
                if (_survey.Ships == null && waited.TotalSeconds > 3)
                {
                    Log.Write("Recovery: the server does not answer, only ships near the player are looked at.");
                    Answer(_survey, Sessions.Client!);
                }
                // Those of blueprints stand above them. As a rule they are there at once, and then the list need not move.
                if (_survey.Ships is not { } ships || (_matching is { IsCompleted: false } && waited.TotalSeconds < 1))
                    return;
                SavedDecal[] here = Everything(world).World.Decals.ToArray();
                Recovery = Recovery with
                {
                    Busy = false, Here = here.Length, Comparing = _matching != null,
                    // Until blueprints are compared again, those from before stay in the list.
                    Entries = [.. OnBareShips(world, Recovery.Entries.Select(i => i.Entry), here), .. states.Select(e => new RecoveryItem(e, ShipCheck.Judge(e.World, e.Relation, ships, here)))],
                };
                (_finding, _survey) = (null, null);
            }
            if (_finding == null && _matching is { IsCompleted: true } matching)
            {
                _matching = null;
                Recovery = Recovery with
                {
                    Comparing = false, Result = matching.Result == null ? "The blueprints could not be compared. Open Recover again." : Recovery.Result,
                    Entries = [.. OnBareShips(world, matching.Result ?? [], Everything(world).World.Decals), .. Recovery.Entries.Where(i => i.Entry.Ship == null)],
                };
            }
        }
        catch (Exception ex)
        {
            Log.Write($"Recovery: unexpected error: {ex}");
            (_finding, _matching, _survey, _order, _safety) = (null, null, null, null, null);
            Recovery = new RecoveryView { Failed = true, Result = "Something went wrong, see the log." };
        }
    }

    /// <summary>Those of blueprints whose ships can have them now, and that the player has not decided about meanwhile.</summary>
    private static IEnumerable<RecoveryItem> OnBareShips(World world, IEnumerable<RecoveryEntry> entries, IReadOnlyList<SavedDecal> here) =>
        from e in StillSuggested(entries, e => world.Newcomers.Open.Contains(e.Ship!.Number))
        let fits = BlueprintScan.Judge(e, here)
        where fits != null
        select new RecoveryItem(e, fits);

    /// <returns>How many came. If none, why not: what is the matter with the ship.</returns>
    private static (int Count, string? WhyNot) Carry(World world, Order order)
    {
        BareShip? ship = order.Entry.Ship;
        SavedWorld from = order.Entry.World;
        if (ship != null && world.There?.Contains(ship.Number) == false)
            return (0, "is not here any more");
        if (ship != null)
            Publish(world);
        // The decals of a blueprint must not come twice, whatever has happened since the list was made.
        FitResult[]? fits = ship == null ? Recovery!.Entries.First(i => ReferenceEquals(i.Entry, order.Entry)).Fits : BlueprintScan.Judge(order.Entry, Everything(world).World.Decals);
        List<int> chosen = fits == null ? [] : order.Decals.Where(i => fits[i].CanRecover || (order.Replace && fits[i].Fit == DecalFit.Here)).ToList();
        if (chosen.Count == 0)
            return (0, "has decals now");
        TestDecal.Recover(Sessions.Client!, () => chosen.Select(i =>
        {
            SavedDecal decal = from.Decals[i].Anew(fits![i].Gone);
            // If the ship goes before it has them, they go with it.
            var waiting = new Waiting(decal) { At = fits[i].At, Removed = ship != null };
            if (from.Grids.TryGetValue(decal.Grid, out double[]? position))
                world.Grids.TryAdd(decal.Grid, position);
            Add(world, waiting, from.Pictures[decal.Asset]);
            return (IUndoable)new Away(world, waiting, from.Pictures[decal.Asset]);
        }).ToList(), order.Replace);
        if (ship == null)
            Known(world, from.Only(chosen.Select(i => from.Decals[i])));
        Publish(world);
        Log.Write($"Recovery: {chosen.Count} of {from.Decals.Count} decal(s) from {order.Entry.Source} of {order.Entry.Time:yyyy-MM-dd HH:mm:ss} UTC ({order.Entry.WorldName}) recovered, "
                  + (ship != null ? $"for ship {ship.Number} \"{ship.Name}\"{(ship.Suggested ? ", as suggested" : "")}" : order.Replace ? "replacing all others" : "the others stay"));
        return (chosen.Count, null);
    }
}
