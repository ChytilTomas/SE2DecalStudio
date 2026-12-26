using System.Collections;
using System.Diagnostics;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.Library.Mathematics;
using SE2DecalStudio.Content;
using SE2DecalStudio.Game;
using static Scenarios;

/// <summary>The loading screen: it stays until the decals of a world are there, and never because of them for ever. The frames of the game are counted here as it does it.</summary>
static partial class BlueprintCode
{
    public static void Opening(string root)
    {
        Prepare(root);
        PreparePlacing();
        Console.WriteLine("-- the loading screen waits for the decals");
        ((IList)Get("Worlds")!).Clear();
        BlockAt.Clear(); Drew.Clear();
        (int Kind, Vector3I Cell, Quaternion Turn)[] made = [.. Enumerable.Range(0, 12).Select(x => (0, new Vector3I(x, 0, 0), Turns[0]))];
        CubeGridComponent ship = Living(50, "Dock", 0, made), drawn = Living(50, "Dock", 0, made);
        foreach (var block in made)
            AddLiving(ship, block);
        CubeBlockComponent[] blocks = [.. made.Select(b => AddLiving(drawn, b))];
        var play = new Playing(null, ship);
        There[play.Client] = [drawn];
        typeof(TestDecal).GetMethod("Use", Any)!.Invoke(null, [play.Client]);
        Is("a new world has none to wait for", WorldStore.HasDecals(play.Server) + "", "False");
        foreach (int x in new[] { 0, 3, 9 })
            WorldStore.Wait(BlueprintTests.Decal(x, x % 3 == 0 ? x / 3 % 2 : 2, grid: 50), BlueprintTests.Assets.First(a => a.Id == BlueprintTests.Decal(x, x / 3 % 2).Asset));
        play.Until(() => Shown() == 3);
        play.Save("Opening");
        play.Leave();

        // All goes well.
        play = Open();
        Is("a world with decals has", WorldStore.HasDecals(play.Server) + "", "True");
        var (phase, frames, seconds) = Load(play);
        Is("the world opens with all of its decals", $"{Shown()}, {(frames >= 5 ? "not before the game is ready" : "TOO EARLY")}, {(seconds < 5 ? "soon" : "LATE")}", "3, not before the game is ready, soon");
        Is("  after that the game counts as before", $"{phase.LoadingFrames} {phase.SyncLoading} {LoadingScreen.On}", "5 False False");
        Is("  and it is told", Told("Loading:", "all of them are ready"), "1");
        play.Leave();

        // The pictures take long.
        play = Open();
        phase = Begin(play);
        object[] assets = Hide(play);
        (frames, _) = Frames(play, phase, 40);
        Is("pictures that are not unpacked yet: it waits", $"{frames} {phase.SyncLoading} {Shown()}", "40 True 0");
        Show(play, assets);
        (frames, _) = Frames(play, phase, 400);
        Is("  until they are", $"{phase.SyncLoading} {Shown()} {phase.LoadingFrames}", "False 3 5");
        Told("Loading:", "");
        play.Leave();

        // They never come.
        play = Open();
        phase = Begin(play);
        Hide(play);
        Frames(play, phase, 40);
        Before(31);
        (frames, _) = Frames(play, phase, 40);
        Is("they never come: after 30 seconds the world opens without them", $"{frames} {phase.SyncLoading} {phase.LoadingFrames} {Shown()}", "2 False 5 0");
        Is("  and it is told", Told("Loading:", "NOT READY YET"), "1");
        play.Leave();

        // The world's ticks stop, for whatever reason.
        play = Open();
        phase = Begin(play);
        Hide(play);
        Frames(play, phase, 40);
        LoadingScreen.Watch();
        bool still = phase.SyncLoading;
        Before(36);
        LoadingScreen.Watch();
        Is("the world does not go on: the game decides again", $"{still} {phase.SyncLoading} {phase.LoadingFrames} {LoadingScreen.On}", "True False 5 False");
        play.Leave();

        // It is left before it is there.
        play = Open();
        phase = Begin(play);
        Hide(play);
        Frames(play, phase, 40);
        play.Leave();
        LoadingScreen.Leave();
        Is("left while it is loaded: nothing stays", $"{phase.LoadingFrames} {LoadingScreen.On}", "5 False");

        // A block that comes late must not count as lost, however long one tick took. One that never comes must not keep the player waiting.
        List<(CubeGridComponent, Vector3I)> away = [.. BlockAt.Where(b => ReferenceEquals(b.Value, blocks[10].Entity)).Select(b => (drawn, b.Key.Item2))];
        var kept = BlockAt.Where(b => ReferenceEquals(b.Value, blocks[10].Entity)).ToList();
        foreach (var one in kept)
            BlockAt.Remove(one.Key);
        play = Open();
        (phase, _, seconds) = Load(play);
        Is("a block that is not there: a second more, then the world opens", $"{Shown()} {(seconds is > 0.8 and < 6 ? "a second" : seconds + " s")} {phase.LoadingFrames}", "2 a second 5");
        var waiting = ((IList)Of(play.World, "Waiting")!).Cast<object>().ToList();
        Is("  its decal waits, and nothing of it is lost", $"{waiting.Count} {((SavedDecal)Of(waiting[0], "Decal")!).Gone.Length}", "1 0");
        foreach (var one in kept)
            BlockAt.Add(one.Key, one.Value);
        play.Until(() => Shown() == 3);
        Is("  it comes with the block, whole", TestDecal.ToSave().Sum(d => d.Decal.Gone.Length) + "", "0");
        play.Leave();
        Is("in the log", Wrong(), "nothing");

        Playing Open()
        {
            ((IList)Ledger.GetType().GetField("_entries", Any)!.GetValue(Ledger)!).Clear();
            var opened = new Playing("Opening", ship);
            There[opened.Client] = [drawn];
            typeof(TestDecal).GetMethod("Use", Any)!.Invoke(null, [opened.Client]);
            return opened;
        }
    }

    static FixedLoadingPhaseSessionComponent Begin(Playing play)
    {
        var phase = Empty<FixedLoadingPhaseSessionComponent>();
        (phase.LoadingFrames, phase.FramesFinished) = (5, 1);
        LoadingScreen.Begin(phase);
        return phase;
    }

    static (FixedLoadingPhaseSessionComponent, int, double) Load(Playing play)
    {
        FixedLoadingPhaseSessionComponent phase = Begin(play);
        var (frames, seconds) = Frames(play, phase, 2000);
        return (phase, frames, seconds);
    }

    /// <summary>As the game: a frame that begins while the world is loading does not show it.</summary>
    static (int Frames, double Seconds) Frames(Playing play, FixedLoadingPhaseSessionComponent phase, int most)
    {
        long started = Stopwatch.GetTimestamp();
        for (int frame = 1; frame <= most; frame++)
        {
            bool shown = !phase.SyncLoading;
            WorldStore.ServerTick(play.Server);
            phase.FramesFinished++;
            WorldStore.Tick(play.Client);
            LoadingScreen.Tick();
            if (shown)
                return (frame, Stopwatch.GetElapsedTime(started).TotalSeconds);
            Thread.Sleep(5);
        }
        return (most, Stopwatch.GetElapsedTime(started).TotalSeconds);
    }

    /// <summary>The pictures that were made ready are taken away, as if that still went on.</summary>
    static object[] Hide(Playing play)
    {
        var assets = (IDictionary)Of(play.World, "Assets")!;
        Until(play.Server, () => assets.Count == 2, () => { });
        object[] all = [.. assets.Keys.Cast<string>().Select(k => new KeyValuePair<string, object?>(k, assets[k])).Cast<object>()];
        assets.Clear();
        return all;
    }

    static void Show(Playing play, object[] all)
    {
        var assets = (IDictionary)Of(play.World, "Assets")!;
        foreach (KeyValuePair<string, object?> one in all)
            assets[one.Key] = one.Value;
    }

    /// <summary>Those that are drawn. TestDecal.Count is with those that wait.</summary>
    static int Shown() => TestDecal.ToSave().Count();

    /// <summary>As if it had waited for that long.</summary>
    static void Before(double seconds) => typeof(LoadingScreen).GetField("_held", Any)!.SetValue(null, Stopwatch.GetTimestamp() - (long)(seconds * Stopwatch.Frequency));

    static string Told(string about, string what)
    {
        int count = Logged.Count(l => l.Contains(about) && l.Contains(what));
        Logged.Clear();
        return count + "";
    }
}
