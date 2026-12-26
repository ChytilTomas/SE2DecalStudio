using System.Collections;
using System.Diagnostics;
using HarmonyLib;
using Keen.Game2.Client.GameSystems.PlayerControl.PlayerInput.InputHandlers;
using Keen.Game2.Client.UI.Library.Dialogs.TwoOptionsDialog;
using Keen.Game2.Game.SessionComponents;
using Keen.Game2.Simulation.RuntimeSystems.Saves;
using Keen.Game2.Simulation.RuntimeSystems.Serialization;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.Core.Worlds;
using Keen.VRage.DCS.Components;
using Keen.VRage.DCS.Definitions;
using Keen.VRage.Library.Filesystem.StorageManagers;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Utils;
using SE2Core;
using SE2DecalStudio;
using SE2DecalStudio.Content;
using SE2DecalStudio.Game;
using SE2DecalStudio.Ui;
using GameTask = Keen.VRage.Library.Threading.Task;
using Meta = Keen.VRage.Core.Worlds.WorldSessionSaveGameMetaData;
using static Scenarios;

/// <summary>
/// The same as the game sees it: a world is saved, opened, played in and left. Everything the plugin does here comes from its own hooks and ticks, and the game's
/// own code stores the files. Not there are what the player sees, the ships on the player's side, the ray that finds the ship that is aimed at, and what the game
/// knows about an opened save: that part of it needs the whole game.
/// </summary>
static partial class BlueprintCode
{
    static readonly Dictionary<object, Session> Journals = new(ReferenceEqualityComparer.Instance);

    static bool SessionOf(AssetJournalSaveComponent journal, ref Session? __result) { __result = Journals.GetValueOrDefault(journal); return false; }
    static bool GameOf(ref WorldSessionComponent? __result) { __result = null; return false; }

    /// <summary>The game has opened a world and begins to tick.</summary>
    sealed class Playing
    {
        public readonly Session Server = NewSession(), Client = NewSession();
        public readonly AssetJournalSaveComponent Journal = Empty<AssetJournalSaveComponent>();

        /// <param name="save">Null: a new world.</param>
        public Playing(string? save, params CubeGridComponent[] ships)
        {
            Journals[Journal] = Server;
            foreach (Session session in new[] { Server, Client })
            {
                Entity nothing = Living(0).Entity;
                Set(nothing, "CompositionData", new CompositionData(0)); nothing.Components = [];
                Set(session, "SessionComponents", nothing);
            }
            There[Server] = [.. ships]; There[Client] = [];
            if (save != null)
            {
                var opened = Empty<EntityContainerDeserializer<Meta>>();
                Set(opened, "<Container>k__BackingField", new FileContainerAdapter<Meta>(W(SaveHelper.TryGetSaveAsync(new ContainerId(save)))!.Value));
                Hook("AfterLoading", opened);
            }
            typeof(Sessions).GetProperty("Server", Any)!.GetSetMethod(true)!.Invoke(null, [Server]);
            typeof(Sessions).GetProperty("Client", Any)!.GetSetMethod(true)!.Invoke(null, [Client]);
            WorldStore.Tick(Client);
            // So long it waits for the game to say which save this is, and with its messages.
            Set(World, "Since", Stopwatch.GetTimestamp() - 25 * Stopwatch.Frequency); Put("_nextMessage", 0L);
        }

        private void Hook(string name, object file)
        {
            object?[] with = [Journal, file, GameTask.AwaitAll(Array.Empty<GameTask>())];
            typeof(WorldStore).GetMethod(name, Any)!.Invoke(null, with);
            W((GameTask)with[2]!);
        }

        public object World => Get("_current")!;

        public void Until(Func<bool> done) => BlueprintCode.Until(Server, done, () => WorldStore.Tick(Client));

        /// <summary>Half a second and more: so often the server says which ships there are.</summary>
        public void Wait()
        {
            long now = Stopwatch.GetTimestamp();
            Until(() => Stopwatch.GetElapsedTime(now).TotalSeconds > 0.7);
        }

        /// <summary>Until the ships that came were compared, and what the player is told then.</summary>
        public string Told()
        {
            Until(() => Of(World, "Decided") is true && Of(World, "Comparing") == null && Messages.IsEmpty);
            string all = string.Join(" | ", Announced);
            Announced.Clear();
            return all == "" ? "nothing" : all;
        }

        public RecoveryView Window()
        {
            Until(() => WorldStore.Recovery is { Busy: false, Comparing: false });
            return WorldStore.Recovery!;
        }

        /// <summary>As the game saves: all files are taken over together at the end.</summary>
        public SavedWorld Save(string name)
        {
            Container<Meta> container = W(SaveHelper.GetOrCreateSaveAsync(new ContainerId(name)));
            var saved = Empty<EntityContainerSerializer<Meta>>();
            Set(saved, "<Container>k__BackingField", new FileContainerAdapter<Meta>(container));
            Hook("AfterSaving", saved);
            W(container.CommitAsync(new Meta { DisplayName = name, SaveGameCreationTimeInTicks = DateTime.UtcNow.Ticks }));
            return DecalFile.Examine(File.ReadAllBytes(SaveScan.MainFile((string)typeof(WorldStore).GetProperty("Saves", Any)!.GetValue(null)!, name))).World!;
        }

        public void Leave() => typeof(Hooks).GetMethod("BeforeDecalSessionUnloaded", Any)!.Invoke(null, null);
    }

    /// <summary>A decal as it is when the player sees it, without what only the renderer needs.</summary>
    static void Drawn(CubeGridComponent ship, SavedDecal decal)
    {
        var drawn = Empty<TestDecal.PlacedDecal>();
        Set(drawn, "_record", decal); Set(drawn, "Grid", ship.Entity); Set(drawn, "Coverage", new CoverageMap<Entity>((_, _) => null)); Set(drawn, "Asset", BlueprintTests.Assets.First(a => a.Id == decal.Asset));
        Set(drawn, "Patches", Array.Empty<TestDecal.Patch>());
        object ledger = typeof(TestDecal).GetField("Ledger", Any)!.GetValue(null)!;
        var all = (IList)ledger.GetType().GetField("_entries", Any)!.GetValue(ledger)!;
        all.Add(Activator.CreateInstance(all.GetType().GetGenericArguments()[0], Any, null, [drawn, ship.Entity, new HashSet<Entity>()], null));
    }

    // ---- In place of the screen

    static TwoOptionsDialogViewModel? _asked;
    static CubeGridComponent? _aimedAt;

    static bool Ask(string title, string text, string yes, Action then) { _asked = Dialog.Question(title, text, yes, then); return false; }
    static bool Aim(ref VisibleSurface.Hit? __result) { __result = _aimedAt == null ? null : new VisibleSurface.Hit(default, default, 5, _aimedAt.Entity, null!, null, true); return false; }
    static bool CameraPosition(ref Vector3D __result) { __result = new Vector3D(10, 0, 0); return false; }

    sealed class Screen : IObservableDisposable
    {
        public event Action<IObservableDisposable>? OnDisposed;
        public bool Gone;
        public void Dispose() { Gone = true; OnDisposed?.Invoke(this); }
    }

    static void PutInto(Type type, string field, object? value) => type.GetField(field, Any)!.SetValue(null, value);

    public static void InPlay(string root)
    {
        Prepare(root);
        var replaced = new Harmony("screen");
        foreach (var (of, name) in new[] { (typeof(Dialog), nameof(Ask)), (typeof(TestDecal), nameof(Aim)), (typeof(WorldStore), nameof(SessionOf)), (typeof(WorldStore), nameof(GameOf)) })
            replaced.Patch(AccessTools.DeclaredMethod(of, name), new HarmonyMethod(typeof(BlueprintCode), name));
        replaced.Patch(AccessTools.PropertyGetter(typeof(TestDecal), nameof(CameraPosition)), new HarmonyMethod(typeof(BlueprintCode), nameof(CameraPosition)));
        Put("_looksFailed", false);
        List<(int Kind, Vector3I Cell, Quaternion Turn)> blocks = [.. BlocksOf(1, 20)];
        CubeGridComponent miner = Living(7, "Miner", 0, blocks), head = Living(8, "Miner head", 7, BlocksOf(2, 6)), piston = Living(9, "Miner piston", -4, BlocksOf(3, 4));
        CubeGridComponent Copy(int number, double at) => Living(number, "Miner", at, blocks);
        SavedDecal[] hull = [BlueprintTests.Decal(2, grid: 7), BlueprintTests.Wrapped(9) with { Grid = 7 }, BlueprintTests.Decal(5, 2, 1, 7)], onHead = [BlueprintTests.Decal(1, 3, 2, 8)];

        Console.WriteLine("-- a new world: a ship gets decals and is saved as a blueprint, then the world is saved");
        var play = new Playing(null, miner, head, piston);
        Is("nothing is said", play.Told(), "nothing");
        Is("  its ships are known from now on", Ships(play.World), "last 9, open ");
        foreach (SavedDecal decal in hull)
            Drawn(miner, decal);
        Drawn(head, onHead[0]);
        WorldStore.Changed(); play.Until(() => Counts(play.Server, 7, 8) == "3 1");
        _ships = [miner, head, piston];
        Save("Miner", HandOver(GridSerializationExtensions.SerializeGridToBundle(miner, null, play.Server)!.Value.Item1));
        byte[] blueprint = File.ReadAllBytes(Path.Combine(BlueprintFiles.Dir("Miner"), Ours));
        SavedWorld saved = play.Save("Play");
        Is("the save says which ships there were", $"{saved.Decals.Count} decals, {Ships(saved)}, {saved.Origin!.Folder}", "4 decals, last 9, open , Play");
        play.Leave();
        Is("in the log", Wrong(), "nothing");

        Console.WriteLine("-- without the plugin the blueprint is placed three times, then the world is opened with it");
        CubeGridComponent[] All() => [miner, head, piston, Copy(200, 80), Copy(201, 30), Copy(202, 95)];
        play = new Playing("Play", All());
        Is("the player is told", play.Told(), "3 ships have no decals, but look like blueprints that have some. Decal Studio > Recover.");
        Is("  and Recover is lit", $"{WorldStore.Offered}, {WorldStore.CanRecover}", "True, True");
        Is("  nothing came onto them", Counts(play.Server, 7, 8, 200, 201, 202), "3 1 0 0 0");
        Is("  they are open", Ships(play.World), "last 202, open 200 201 202");
        play.Leave();
        Is("the world is left: nothing of it stays", $"{WorldStore.Offered}, {WorldStore.CanRecover}, {Said()}", "False, False, nothing");
        play = new Playing("Play", All());
        Is("opened again without saving: the same question", play.Told(), "3 ships have no decals, but look like blueprints that have some. Decal Studio > Recover.");
        Is("in the log", Wrong(), "nothing");

        Console.WriteLine("-- the player aims at one of them and opens the studio, then Recover");
        _aimedAt = There[play.Server].First(s => Numbers[s.Entity.Data.Entity] == 201);
        try { DecalWindow.Open(play.Client); }
        catch (Exception) { }           // there is no screen to show it on: before that it looks where the player aims
        WorldStore.OpenRecovery();
        string Rows() => string.Join(" | ", play.Window().Entries.Select(i => i.Entry.Ship == null ? $"{i.All} decals, {i.Source}, {i.Status}" : $"{i.Entry.WorldName}, {i.All} decals, {i.Where}, {i.Status}, +{i.Entry.Elsewhere}"));
        Is("that ship first, then the nearest, then the states of the world", Rows(), "Miner, 3 decals, Blueprint · for the aimed ship \"Miner\", All fit, +1 | Miner, 3 decals, Blueprint · for \"Miner\", 70 m away, All fit, +1 | "
            + "Miner, 3 decals, Blueprint · for \"Miner\", 85 m away, All fit, +1 | 4 decals, Recovery copy, Already here");
        Is("  it is not lit any more, but can be opened", $"{WorldStore.Offered}, {WorldStore.CanRecover}", "False, True");
        WorldStore.Dismiss(WorldStore.Recovery!.Entries[1].Entry);
        WorldStore.Recover(WorldStore.Recovery!.Entries[0].Entry, [0, 1, 2], false);
        Is("one is dismissed, the aimed one gets its decals", $"{play.Window().Result} {Counts(play.Server, 7, 8, 200, 201, 202)}", "Recovered 3 decals. 3 1 0 3 0");
        Is("  only the third one is still open", $"{Ships(play.World)} | {Rows()}", "last 202, open 202 | Miner, 3 decals, Blueprint · for \"Miner\", 85 m away, All fit, +1 | 4 decals, Recovery copy, Already here");
        TestDecal.Undo(play.Client); play.Wait();
        Is("  undone", Counts(play.Server, 7, 8, 200, 201, 202), "3 1 0 0 0");
        TestDecal.Redo(play.Client); play.Wait();
        _ships = [_aimedAt];
        Save("Swap", HandOver(GridSerializationExtensions.SerializeGridToBundle(_aimedAt, null, play.Server)!.Value.Item1));
        WorldStore.OpenRecovery();
        Is("  redone, and that ship is saved as a blueprint of its own: the last ship is not offered the same decals twice", $"{Counts(play.Server, 201)} | {Rows()}",
            "3 | Miner, 3 decals, Blueprint · for \"Miner\", 85 m away, All fit, +1 | 4 decals, Recovery copy, Already here");
        WorldStore.CloseRecovery();
        saved = play.Save("Play");
        Is("  and so it is saved", $"{saved.Decals.Count} decals, {Ships(saved)}", "7 decals, last 202, open 202");
        Is("in the log", Wrong(), "nothing");

        Console.WriteLine("-- the wheel removes many decals only after a question");
        Drawn(miner, BlueprintTests.Decal(11, grid: 7)); Drawn(miner, BlueprintTests.Decal(13, grid: 7)); Drawn(head, BlueprintTests.Decal(2, grid: 8));
        WorldStore.GridLeft(play.Client, Copy(300, 0).Entity, [.. Enumerable.Range(0, 5).Select(i => (BlueprintTests.Decal(i, grid: 300), BlueprintTests.Assets[0]))]);      // a ship that was deleted
        play.Wait();
        Hooks.PaintGunFeature = Hooks.BlueprintFeature;
        PutInto(typeof(DecalMode), "_gun", Empty<PaintToolInputHandlerComponent>()); PutInto(typeof(DecalMode), "_on", true);
        void Choose(WheelAction action, CubeGridComponent? aimed)
        {
            _asked = null;
            PutInto(typeof(DecalMode), "_aimedGrid", aimed?.Entity);
            typeof(DecalMode).GetMethod("AfterWheelChoice", Any)!.Invoke(null, [(action, default(ColorHSV))]);
            DecalMode.Tick(play.Client, true);
            if (_asked != null)
                throw new InvalidOperationException("it asks while the wheel is still open");
            DecalMode.Tick(play.Client, false);
        }
        string Now() { DecalMode.Tick(play.Client, false); return $"{TestDecal.CountOn(miner.Entity)} {TestDecal.CountOn(head.Entity)}, {TestDecal.Count} in all"; }
        Choose(WheelAction.RemoveHere, miner);
        Is("this grid", $"{_asked?.Content} {Now()}", "Remove all 2 decals on \"Miner\"? You can undo this. 2 1, 10 in all");
        _asked!.Option2();
        Is("  Cancel", Now(), "2 1, 10 in all");
        Choose(WheelAction.RemoveHere, miner); _asked!.Option1();
        Is("  confirmed: only those of this ship", Now(), "0 1, 8 in all");
        Choose(WheelAction.RemoveHere, null);
        Is("  aimed at nothing it does not even ask", $"{_asked?.Content.ToString() ?? "no question"} {Now()}", "no question 0 1, 8 in all");
        Choose(WheelAction.RemoveAll, miner);
        Is("the world, without those of a deleted ship", $"{_asked?.Content} {Now()}", "Remove all 8 decals in this world? You can undo this. 0 1, 8 in all");
        _asked!.Option1();
        Is("  confirmed", Now(), "0 0, 0 in all");
        Choose(WheelAction.RemoveAll, null);
        Is("  and again: there is nothing to ask", _asked == null ? "no question" : "A QUESTION", "no question");
        Is("in the log", Wrong(), "nothing");

        var screen = new Screen();
        PutInto(typeof(Dialog), "_screen", screen); PutInto(typeof(Dialog), "_confirmed", (Action)(() => throw new InvalidOperationException()));
        _aimedAt = null;
        play.Leave();
        Dialog.Tick();
        Is("the world is left while a question is open: it closes, and counts as not answered", $"{screen.Gone}, {Dialog.IsOpen}, {DecalMode.On}", "True, False, False");
        Is("  and which ship was aimed at is forgotten", ((ValueTuple<int?, Vector3D>)Get("_aimed")!).Item1?.ToString() ?? "none", "none");

        Console.WriteLine("-- that was not saved: the world is opened once more");
        play = new Playing("Play", All());
        Is("only the ship that nobody has decided about", play.Told(), "\"Miner\" has no decals. It looks like the blueprint \"Miner\", which has 4. Decal Studio > Recover.");
        Is("  the decals are there", Counts(play.Server, 7, 8, 200, 201, 202), "3 1 0 3 0");
        There[play.Server].RemoveAll(s => Numbers[s.Entity.Data.Entity] == 202);
        saved = play.Save("Play");
        Is("  that ship is deleted and the world saved", $"{saved.Decals.Count} decals, {Ships(saved)}", "7 decals, last 201, open ");
        play.Leave();
        play = new Playing("Play", [miner, head, piston, Copy(200, 80), Copy(201, 30), Copy(202, 95)]);
        Is("  its number can be given again: that is another ship", play.Told(), "\"Miner\" has no decals. It looks like the blueprint \"Miner\", which has 4. Decal Studio > Recover.");
        play.Leave();
        Is("the blueprint is as it was", blueprint.AsSpan().SequenceEqual(File.ReadAllBytes(Path.Combine(BlueprintFiles.Dir("Miner"), Ours))) ? "yes" : "NO", "yes");
        Is("in the log", Wrong(), "nothing");
    }
}
