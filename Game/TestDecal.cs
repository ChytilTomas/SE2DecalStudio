using Keen.Game2.Client.GameSystems.Decals;
using Keen.Game2.Client.WorldObjects.CubeGrids;
using Keen.Game2.Simulation.GameSystems.GridId;
using Keen.Game2.Simulation.Utils;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.GameSystems.Queries;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.Core.Render;
using Keen.VRage.Core.Render.Materials;
using Keen.VRage.DCS.Accessors;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Memory;
using Keen.VRage.Library.Utils;
using Keen.VRage.Physics;
using Keen.VRage.Physics.Queries;
using Keen.VRage.Render.Contracts;
using Keen.VRage.Render.EngineComponents;
using SE2Core;
using SE2DecalStudio.Content;
using System.Diagnostics;

namespace SE2DecalStudio.Game;

/// <summary>
/// The placed decals: text, pictures or icons, put where the preview (DecalPreview) shows them.
///
/// Uses the game's own deferred decal renderer directly (RenderContracts.CreateDecalEntity), not the
/// impact-decal session system: no lifetime fade, no budget eviction, lives until we Dispose it.
/// The decal is a child of the grid's render root, so the renderer moves it with the grid.
/// The texture is registered at runtime (DecalTexture). A decal that loses a block but stays on
/// others gets its own copy with that part cut out: the projection box itself cannot have holes.
/// Ownership: the ledger ties each decal to its grid and to the blocks under it. The game reports those
/// entities just before they leave the scene, which is before the grid's render root is destroyed - the
/// renderer does not allow a root to go while a decal is still attached to it.
/// The piece of a decal on a moving part, such as a door leaf, is a patch of its own that follows the part, see TestDecal.Parts.cs.
/// Client only: nothing touches the simulation. WorldStore saves them with the world and brings them back.
/// </summary>
internal static partial class TestDecal
{
    /// <summary>
    /// What the renderer has of a decal: one for a flat decal, one for each plane under a wrapped one, and one more for each moving part under each of these.
    /// The box spans Size.X/Y around InGrid and Size.Z into the surface (-Z).
    /// </summary>
    internal sealed class Patch(DecalEntity render, Plan plan)
    {
        public readonly DecalEntity Render = render;
        /// <summary>In the space of the grid, or of the moving part it is on.</summary>
        public readonly RelativeTransform Local = plan.Box.Local;
        public readonly Vector3 Size = plan.Box.Size;
        public readonly DecalFalloff Falloff = plan.Box.Falloff;
        public readonly int Index = plan.Index;
        public readonly bool Masked = plan.Masked;
        public readonly PictureSkew? Skew = plan.Box.Skew;
        /// <summary>The moving part it is on; null for the hull.</summary>
        public readonly Follower? Part = plan.Part;
        /// <summary>The box of the placement that it is, or is a piece of.</summary>
        public readonly int Box = plan.Of;
        /// <summary>All of it is on moving parts.</summary>
        public readonly bool Bare = plan.Bare;
        /// <summary>What it shows, or will show again when it is no longer lent.</summary>
        public Shot Shot = plan.Shot;
        public DecalTexture Texture => Shot.Texture;
        public RelativeTransform InGrid => Part == null ? Local : Part.Pose * Local;
        /// <summary>What the renderer is told: only the part that has a picture.</summary>
        public RelativeTransform ShownAt => Shot.Place(InGrid, Size);
        public Vector3 ShownSize => Hidden ? Unseen : Shot.Size(Size);
        public bool Hidden => Waiting || (Bare && !Joined) || Part is { Entity: null };
        /// <summary>What kind of surface it shows on.</summary>
        public DecalFlags Surface => Joined ? Placement.WithParts : Part?.Surface ?? DecalFlags.Blocks;
        /// <summary>It still shows the pieces on moving parts as well, as the preview did, see <see cref="Split"/>.</summary>
        public bool Joined = plan.Joined;
        /// <summary>Its own picture, loaded, until all pieces of the decal have theirs.</summary>
        public Shot? Next;
        /// <summary>Not shown before it was looked at, see TestDecal.Beside.cs.</summary>
        public bool Held;
        public bool CutPending, Destroyed;
        /// <summary>The preview has its render entity, because the player is changing this decal. See <see cref="Lend"/>.</summary>
        public bool Lent;
        /// <summary>Too small to be seen until its mask is there: without it, it would show parts of the picture a second time.</summary>
        public bool Waiting;

        /// <summary>Unseen render entities for slices, see TestDecal.Slices.cs.</summary>
        public readonly List<DecalEntity> Spares = [];
        /// <summary>Parts of it that show through shallow boxes, and those that did until its picture is the new one. Not among the patches of the decal.</summary>
        public readonly List<Patch> Slices = [], Leaving = [];
        /// <summary>If it is a slice: which one, and of what.</summary>
        public Slice? Slice;
        public Patch? Main;
    }

    /// <summary>A patch to be made.</summary>
    /// <param name="Index">In the decal's coverage.</param>
    /// <param name="Masked">Shows only the parts of the picture that belong to it.</param>
    internal readonly record struct Plan(DecalBox Box, int Index, bool Masked, Shot Shot, int Of, Follower? Part = null, bool Bare = false, bool Joined = false);

    /// <summary>A decal we own, whatever number of patches it has.</summary>
    internal sealed class PlacedDecal(IReadOnlyList<Patch> patches, bool wrapped, Entity grid, RenderId root,
        CoverageMap<Entity> coverage, DecalAsset asset, SavedDecal record)
    {
        private SavedDecal _record = record;

        /// <summary>Also those that are gone with their blocks.</summary>
        public readonly IReadOnlyList<Patch> Patches = patches;
        public readonly bool Wrapped = wrapped;
        public readonly Entity Grid = grid;
        public readonly RenderId Root = root;
        public readonly CoverageMap<Entity> Coverage = coverage;
        public readonly DecalAsset Asset = asset;
        public bool Destroyed;
        /// <summary>Just placed: those whose own pictures are awaited, to be swapped in together. Null once that is done.</summary>
        public IReadOnlyList<Patch>? Pieces;
        /// <summary>The moving parts under it.</summary>
        public readonly IReadOnlyList<Follower> Parts = patches.Select(p => p.Part).OfType<Follower>().Distinct().ToArray();
        /// <summary>The blocks under it whose condition is looked at.</summary>
        public readonly List<CubeBlockComponent> Conditions = coverage.Blocks.Select(b => b.TryGet<CubeBlockComponent>()).OfType<CubeBlockComponent>().ToList();

        /// <summary>Blocks in its boxes that came later, see TestDecal.Beside.cs.</summary>
        public readonly HashSet<Entity> Others = new(ReferenceEqualityComparer.Instance);
        /// <summary>Those that are left, without the pieces on moving parts.</summary>
        public IEnumerable<Patch> OnHull => Patches.Where(p => !p.Destroyed && p.Part == null);
        /// <summary>Changes <see cref="SavedDecal.Beside"/>.</summary>
        public int[][] Beside { set => _record = _record with { Beside = value }; }

        /// <summary>For the log.</summary>
        public readonly RenderId Id = patches[0].Render.Id;
        public Vector3 Size => Patches[0].Size;

        /// <summary>As it is saved.</summary>
        public SavedDecal Record =>
            _record.Gone.Length == Coverage.Gone.Count ? _record : _record = _record with { Gone = Coverage.Gone.ToArray() };
    }

    /// <summary>A cut picture in the making, then its texture while it is loaded.</summary>
    private sealed record CutJob(PlacedDecal Decal, Patch Patch, Task<(string Id, PictureArea Area)> Picture, long Started)
    {
        public Shot Shot;
        public TexturePin? Pin;
        public bool Applied;
    }

    public enum RestoreResult { NotYet, BlocksMissing, Restored, Lost }

    private const int MaxCutJobs = 3;
    /// <summary>Of a box that must not be seen yet.</summary>
    public static readonly Vector3 Unseen = new(0.001f);

    private static readonly Action<Entity> LeavingScene = OnLeavingScene;
    private static readonly DecalLedger<Entity, PlacedDecal> Ledger = new(
        owner =>
        {
            _session!.OnBeforeEntityRemovedFromScene.Add(owner, LeavingScene);
            Listen(owner, true);
        },
        owner =>
        {
            _session!.OnBeforeEntityRemovedFromScene.Remove(owner, LeavingScene);
            Listen(owner, false);
        },
        Destroy);
    private static Session? _session;
    private static readonly Queue<(PlacedDecal Decal, Patch Patch)> CutQueue = new();
    private static readonly List<CutJob> CutJobs = [];
    private static readonly WeakReference<Session?> PreparedFor = new(null);
    private static readonly List<(IDisposable Textures, long Since)> Retired = [];
    private static readonly Queue<(PlacedDecal Decal, WrapMasks Small)> Blurred = new();
    private static WrapMasks? _sharp;           // for the first of them
    private static int _patchesMade, _patchesGone;
    private const int MostWearLogged = 200;
    private static int _wearLogged;
    private static long _wornAt;
    private static bool _wearFailed, _wornSmall;
    private const long ManyWornBytes = 1L << 30, ManyCutBytes = 6L << 30;
    private static bool _cutsUsual;
    private static readonly DecalHistory History = new();

    public static void Tick()
    {
        WearNext();
        OthersNext();
        CutNext();
        SplitNext();
        SharpenNext();
        LoadNear();
        Retired.RemoveAll(r =>
        {
            if (Stopwatch.GetElapsedTime(r.Since).TotalSeconds < 5)
                return false;
            r.Textures.Dispose();
            return true;
        });
    }

    /// <summary>Keeps textures loaded until the decals that were just placed with them do so themselves.</summary>
    public static void Retire(IDisposable textures) => Retired.Add((textures, Stopwatch.GetTimestamp()));

    /// <summary>Diagnostics only.</summary>
    public static void LogMotion()
    {
        if (Ledger.Count > 0 && MotionLog.Due())
            MotionLog.Sample(Ledger.Decals.Select(d => (d.Grid, d.Root)));
        else if (Ledger.Count == 0)
            MotionLog.Reset();
    }

    /// <summary>The world is about to unload: destroy everything and keep no reference to it.</summary>
    public static void SessionUnloading(Session? client)
    {
        MemoryLog.Write("leaving the world");
        LoadingScreen.Leave();
        DecalPreview.End("session unloading");
        CurrentContent.LeaveWorld();
        WorldStore.SessionUnloading(client);      // before the decals go
        ClearAll("session unloading");
        ForgetNear();
        History.Clear();
        CutQueue.Clear();
        CutJobs.ForEach(j => j.Pin?.Dispose());
        CutJobs.Clear();
        Retired.ForEach(r => r.Textures.Dispose());
        Retired.Clear();
        Blurred.Clear();
        _wearing.Clear();
        Looking.Clear();
        Changes.Clear();
        _lookFailed = false;
        _sharp?.Dispose();
        _sharp = null;
        PictureStore.Clear();
        DecalInk.Clear();
        MotionLog.Reset();
        MovingParts.LookAgain();
        _session = null;
        VisibleSurface.Forget();
        MemoryLog.Left(client);
    }

    /// <summary>Once per world, on its first tick: loads the selected content, so that a preview shows at once.</summary>
    public static void EnterWorld(Session client)
    {
        if (PreparedFor.TryGetTarget(out Session? prepared) && ReferenceEquals(prepared, client))
            return;
        PreparedFor.SetTarget(client);
        DecalInk.Clear();
        // Decals render only when the game's decal quality option is not None.
        var decals = client.SessionComponents.TryGet<DecalSessionComponent>();
        Log.Write($"Game decal quality option: {Bind.ReadAs<object>(decals, "_currentDecalSettings") ?? "unknown"}");
        CurrentContent.EnterWorld();
        MemoryLog.Entered();
        Task.Run(() => TextRaster.Fonts.Count);      // slow the first time: before the window needs them
    }

    /// <summary>Whether a whole decal is already exactly there. One that has lost a part does not count.</summary>
    /// <param name="edited">The decal that is being changed does not count.</param>
    public static bool IsPlaced(Placement p, DecalAsset asset, PlacedDecal? edited = null)
    {
        foreach (PlacedDecal d in Ledger.Decals)
            if (!ReferenceEquals(d, edited) && IsWhole(d, p, asset))
                return true;
        return false;
    }

    /// <summary>Whether it is this decal, with all its parts.</summary>
    public static bool IsWhole(PlacedDecal d, Placement p, DecalAsset asset) => !d.Coverage.HasCuts && Same(d, p, asset);

    /// <summary>Adds a lasting decal exactly as measured.</summary>
    /// <param name="masks">What the preview shows for the masked boxes; null if there are none.</param>
    /// <param name="confirmed">The planes under it were measured again for this click.</param>
    /// <param name="acceptChange">Place also if a block has changed. Not the first time, but a click must not wait for ever.</param>
    /// <param name="aimed">What was aimed at, for the log.</param>
    /// <param name="edited">The decal that it replaces, also in the order in which decals lie on each other: as one step for undo.</param>
    /// <param name="handles">With that: the render entities that show it already, one for each box, then those that are left over. They belong to the new decal afterwards.</param>
    /// <param name="hullChanged">Not placed, because a block has changed since the placement was finished: it has to be measured again.</param>
    public static PlacedDecal? Place(Session client, Placement p, CurrentContent.Ready shown, WrapMasks? masks, bool confirmed, bool acceptChange, string aimed, PlacedDecal? edited, IReadOnlyList<DecalEntity>? handles, out bool hullChanged)
    {
        hullChanged = false;
        DecalAsset asset = shown.Content.Asset;
        Use(client);
        if (IsPlaced(p, asset, edited))
        {
            Log.Write($"Place: the same decal is already here (grid-local {Fmt(p.Position)}), not placed again.");
            return null;
        }

        List<DecalAsset> used = Ledger.Decals.Select(d => d.Asset).Distinct().ToList();
        if (!used.Any(a => a.Id == asset.Id) && used.Sum(a => a.Png.LongLength) + asset.Png.LongLength > WorldFile.MostPictures)
        {
            Log.Write($"Place: NOT PLACED, the {used.Count} pictures of this world take {used.Sum(a => a.Png.LongLength) >> 20} MB already.");
            WorldStore.Tell("This world has too many large pictures. Remove some, or use one that is here already.");
            return null;
        }

        long started = Stopwatch.GetTimestamp();
        bool fits = p.IsCovered && p.StillFits(client, confirmed);
        CoverageMap<Entity> coverage = fits ? p.Coverage! : p.Cover(client);
        double measured = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        if (p.IsCovered && !fits)
        {
            if (coverage.OnSameBlocks(p.Coverage!))
                coverage = p.Coverage!;      // the masks were made from that one
            else
            {
                Log.Write($"Place: the blocks under the preview have changed since it was finished, {(acceptChange ? "placed all the same" : "measuring again")}.");
                hullChanged = !acceptChange;
                if (hullChanged)
                    return null;
            }
        }

        bool wrapped = p.Wrap != null;
        int count = p.Boxes.Count;
        bool unmade = masks is { Failed: true };
        if (unmade)
            masks = null;
        if (coverage.HasClear && !coverage.ShowsAnything())
        {
            Log.Write("Place: nothing of it would show, there are only screens and lamps here.");
            return null;
        }
        // Without pictures that were made for just this, every patch still has to be cut.
        bool cutClear = coverage.HasClear && (masks == null || !ReferenceEquals(coverage, p.Coverage));
        // The pieces on moving parts, from here on patches of their own.
        PartSplit<Entity>? split = PartSplit<Entity>.Of(coverage, count, MovingParts.BlockOf);
        coverage = split?.Coverage ?? coverage;
        int[] boxOfPart = split?.Parts.Select(x => x.Box).ToArray() ?? [];
        var (shared, bare) = PartNumbers.Of(coverage.Patches, count, boxOfPart);
        List<Plan> plans = p.Boxes.Select((b, i) => new Plan(b, i, shared[i] || (wrapped && p.Masked![i]), masks?[i] ?? new Shot(shown.Texture), i, null, bare[i], Array.IndexOf(boxOfPart, i) >= 0)).ToList();
        var followers = new Dictionary<Entity, Follower>();
        var met = new List<(Follower Follower, MovingParts.Part Part)>();
        foreach (var (part, block, box) in split?.Parts ?? [])
        {
            if (!followers.TryGetValue(part, out Follower? follower))
            {
                if (MovingParts.Of(client, block)?.Parts.FirstOrDefault(x => ReferenceEquals(x.Entity, part)) is not { } known)
                    throw new InvalidOperationException("a moving part under the decal is gone");
                followers.Add(part, follower = new Follower(block, known.Id, part.Data.GetRelativeTransform()));
                (follower.Entity, follower.Surface) = (part, known.Surface);
                met.Add((follower, known));
            }
            DecalBox own = p.Boxes[box];
            plans.Add(new Plan(own with { Local = RelativeTransform.GetRelativeTransform(own.Local, follower.Placed) }, plans.Count, true, masks?[box] ?? new Shot(shown.Texture), box, follower));
        }
        List<Patch> patches = CreateAll(plans, p.Root.Id, false, handles);
        foreach (var (follower, part) in met)
            Meet(follower, part);

        // One that has lost a part is replaced by a whole one, for example after the block was rebuilt.
        var replaced = new List<IUndoable>();
        while (Ledger.RemoveFirst(d => !ReferenceEquals(d, edited) && d.Coverage.HasCuts && Same(d, p, asset), out PlacedDecal old))
            replaced.Add(new Kept(old));
        var record = new SavedDecal
        {
            Grid = GridHelper.GetGridId(p.Grid.Data), Asset = asset.Id, Kind = shown.Content.Kind, Name = shown.Content.Name, Text = shown.Content.Text, Icon = shown.Content.Icon,
            Position = Save(p.Local.Position), Orientation = Save(p.Local.Orientation),
            Aim = [.. Save(p.Position), .. Save(p.Normal), .. Save(Placement.Up(p.Flat))],
            Size = Save(p.Boxes[0].Size), Picture = p.Boxes[0].Size.X == p.Size.X && p.Boxes[0].Size.Y == p.Size.Y ? null : [p.Size.X, p.Size.Y], Front = p.Front, FalloffZ = p.Falloff.FalloffZ, FalloffAngle = p.Falloff.FalloffAngle,
            Blocks = coverage.AllBlocks.Select(b => CellOf(p.Grid, b!)).ToArray(), Cells = coverage.SaveCells(), KeptClear = coverage.SaveClear(count),
            Patches = !wrapped ? null : p.Boxes.Select((b, i) =>
                new SavedPatch(Save(b.Local.Position), Save(b.Local.Orientation), Save(b.Size), b.Front, b.Falloff.FalloffZ, p.Masked![i], b.Skew?.Save())).ToArray(),
            PatchOfBlock = !wrapped ? null : PartNumbers.BoxOfBlock(coverage.Patches, count, boxOfPart),
            Parts = split == null ? null : patches.Where(x => x.Part != null).Select(x => new SavedPart(x.Box, x.Part!.Id, Save(x.Local.Position), Save(x.Local.Orientation))).ToArray(),
            PartOfBlock = split == null ? null : PartNumbers.PartOfBlock(coverage.Patches, count),
            Beside = BesideOf(p.Grid, [.. p.Boxes.Select(b => ReachOf(b.Local, b.Size))], coverage, edited?.Others),
        };
        var decal = new PlacedDecal(patches, wrapped, p.Grid, p.Root.Id, coverage, asset, record);
        Reserve(decal, edited);
        if (edited != null)
        {
            var change = new Change(edited, decal);
            HandedOver(edited);
            Ledger.Replace(edited, decal, p.Grid, coverage.Blocks);
            if (edited.Others.Count > 0)
                FindOthers(decal);
            History.Did($"editing \"{record.Name}\"", [change], replaced);
        }
        else
        {
            Ledger.Add(decal, p.Grid, coverage.Blocks);
            History.Did($"placing \"{record.Name}\"", [new Kept(decal)], replaced);
        }
        Wear(decal);
        if (split != null)
        {
            Following.Add(decal);
            // Until all of these are there, the boxes on the hull show everything, just as the preview did.
            decal.Pieces = patches.Where(x => !x.Bare && (x.Part != null || shared[x.Index])).ToList();
            foreach (Patch patch in decal.Pieces)
                QueueCut(decal, patch);
        }
        if (masks is { Soft: true })
        {
            if (ReferenceEquals(coverage, p.Coverage))
                Blurred.Enqueue((decal, masks));
            else        // they were made for blocks that have changed
                foreach (Patch patch in patches.Where(x => (x.Masked || coverage.HasClear) && !x.Bare))
                    QueueCut(decal, patch);
        }
        foreach (Patch patch in patches.Where(x => (cutClear || (unmade && x.Masked)) && !x.Bare))
            QueueCut(decal, patch);
        WorldStore.Changed();
        if (record.Grid < 0)
            Log.Write("Place: this grid has no number, so the decal CANNOT BE SAVED.");
        Log.Write($"{(edited != null ? $"Edit: decal id={edited.Id} is now" : $"Place: decal #{Ledger.Count}")} id={decal.Id} {record.Kind} \"{record.Name}\" picture {asset.Id} on grid entity {p.Grid.DEntity} number {record.Grid} | {aimed} | "
                  + $"grid-local pos {Fmt(p.Position)} normal {Fmt(p.Normal)} | "
                  + $"surface {p.Low:0.000}..{p.High:0.000} m over {p.Covered}/{p.Points} samples, "
                  + $"box {p.Size.X:0.00} x {p.Size.Y:0.00} x {p.Size.Z:0.000} m, front {Fmt(p.Local.Position)} | "
                  + (wrapped ? $"wrapped over {patches.Count} surface(s), {patches.Count(x => x.Masked)} masked{(patches.Count(x => x.Masked) is > 0 and var n && masks is { Took: var took } ? $" in {took:0} ms" : "")} | " : "")
                  + (split != null ? $"{split.Parts.Count} piece(s) on {decal.Parts.Count} moving part(s){(bare.Contains(true) ? $", {bare.Count(x => x)} surface(s) only there" : "")} | " : "")
                  + $"covers {coverage.Blocks.Count} block(s){(coverage.HasClear ? ", KEEPS CLEAR of screens and lamps" : "")}, {record.Blocks.Count(c => c.Length == 0)} without a cell, {(fits ? "checked" : $"{coverage.Samples} rays")} in {measured:0.0} ms | {Totals()}");
        return decal;

        static float[] Save<T>(T value) => value switch
        {
            Vector3 v => [v.X, v.Y, v.Z],
            Quaternion q => [q.X, q.Y, q.Z, q.W],
            _ => throw new ArgumentException(typeof(T).Name),
        };
    }

    private static void Use(Session client)
    {
        if (ReferenceEquals(_session, client))
            return;
        ClearAll("another world is active");    // normally empty: unloading a world clears it
        if (_session != null)       // else the first thing done in this world may have been removing what waits for its grid
            History.Clear();
        _session = client;
    }

    /// <summary>All or none.</summary>
    /// <param name="maskLater">The textures are the whole picture, also of masked boxes: those stay unseen until they are cut. Otherwise only pieces on moving parts do.</param>
    /// <param name="handles">Render entities on the same root to use first; what is left of them goes. If this fails they still belong to the caller.</param>
    private static List<Patch> CreateAll(IEnumerable<Plan> plans, RenderId root, bool maskLater = false, IReadOnlyList<DecalEntity>? handles = null)
    {
        var made = new List<Patch>();
        try
        {
            foreach (Plan plan in plans)
            {
                bool waiting = maskLater ? plan.Masked || plan.Box.Skew != null : plan.Part != null;
                if (made.Count < handles?.Count)
                {
                    var known = new Patch(handles[made.Count], plan) { Waiting = waiting };
                    Dress(known);
                    made.Add(known);
                    continue;
                }
                var wanted = new Patch(default, plan) { Waiting = waiting };
                DecalEntity render = RenderEngineComponent.Instance.RenderContracts.CreateDecalEntity("SE2DecalStudio.Decal", wanted.ShownAt, plan.Shot.Texture.Material,
                    new DecalEntityParentMethod { Root = root }, new DecalCreationParameters(wanted.ShownSize, wanted.Surface, wanted.Falloff));
                if (!render.IsValid)
                    throw new InvalidOperationException("the renderer returned an invalid decal");
                _patchesMade++;
                made.Add(new Patch(render, plan) { Waiting = waiting });
            }
            _patchesMade += Math.Min(made.Count, handles?.Count ?? 0);
            foreach (DecalEntity left in handles?.Skip(made.Count) ?? [])
                Dispose(left);
            return made;
        }
        catch
        {
            foreach (Patch patch in made.Skip(handles?.Count ?? 0))
                Destroy(patch);
            throw;
        }
    }

    /// <summary>Tells the renderer everything about a patch whose entity showed something else. The size before the picture, see <see cref="Reveal"/>.</summary>
    private static void Dress(Patch patch)
    {
        patch.Render.UpdateTransform(patch.ShownAt);
        patch.Render.SetFlags(patch.Surface);
        patch.Render.SetFalloff(patch.Falloff);
        patch.Render.SetSize(patch.ShownSize);
        patch.Render.SetMaterial(patch.Texture.Material);
    }

    /// <summary>
    /// Gives a decal's render entities to the preview while the player changes that decal. So it is not seen twice, and what the preview shows lies between
    /// the same other decals: the renderer goes by the entities. The decal itself stays as it is, also for saving.
    /// </summary>
    public static List<DecalEntity> Lend(PlacedDecal decal)
    {
        var lent = new List<DecalEntity>();
        foreach (Patch patch in decal.Patches)
            if (!patch.Destroyed && !patch.Lent)
            {
                patch.Lent = true;
                LendSlices(patch, true);
                lent.Add(patch.Render);
            }
        return lent;
    }

    /// <summary>Takes them back: the decal looks as it does without the preview.</summary>
    public static void GiveBack(PlacedDecal decal)
    {
        foreach (Patch patch in decal.Patches.Where(p => p.Lent))
        {
            patch.Lent = false;
            if (patch.Destroyed)
                Dispose(patch.Render);      // its blocks went meanwhile
            else
            {
                Dress(patch);
                LendSlices(patch, false);
            }
        }
    }

    /// <summary>They belong to another decal now.</summary>
    private static void HandedOver(PlacedDecal decal)
    {
        foreach (Patch patch in decal.Patches.Where(p => p.Lent))
        {
            patch.Lent = false;
            if (!patch.Destroyed)
                _patchesGone++;
            patch.Destroyed = true;
        }
    }

    /// <summary>A cell that leads back to the block, or nothing if there is none.</summary>
    public static int[] CellOf(Entity grid, Entity block)
    {
        if (block.TryGet<CubeBlockComponent>() is not { } cube || grid.TryGet<CubeGridComponent>() is not { } cells)
            return [];
        Vector3I cell = cube.GetFirstOccupiedCell();
        return ReferenceEquals(cells.GetBlock(cell), block) ? [cell.X, cell.Y, cell.Z] : [];
    }

    /// <summary>Every decal with what a save needs, oldest first.</summary>
    public static IEnumerable<(SavedDecal Decal, DecalAsset Asset, Entity Grid)> ToSave() =>
        Ledger.Decals.Reverse().Where(d => d.Record.Grid >= 0).Select(d => (d.Record, d.Asset, d.Grid));

    /// <summary>Puts a saved decal back exactly as it was. Rays are not needed: the save says which part is on which block.</summary>
    /// <param name="settled">The grid has been there for a while: blocks that are missing now were removed.</param>
    /// <param name="old">A decal that it replaces, or null.</param>
    public static RestoreResult Restore(Session client, SavedDecal saved, DecalAsset asset, Entity grid, bool settled, PlacedDecal? old = null)
    {
        if (grid.TryGet<GridRenderComponent>()?.RenderRootEntity is not { IsValid: true } root || grid.TryGet<CubeGridComponent>() is not { } cells)
            return RestoreResult.NotYet;
        var gone = new HashSet<int>(saved.Gone);
        var blocks = new Entity?[saved.Blocks.Length];
        for (int i = 0; i < blocks.Length; i++)
        {
            if (gone.Contains(i) || saved.Blocks[i] is not [int x, int y, int z])
                continue;
            blocks[i] = cells.GetBlock(new Vector3I(x, y, z));
            if (blocks[i] != null)
                continue;
            if (!settled)
                return RestoreResult.BlocksMissing;
            gone.Add(i);
        }
        if (blocks.Length > 0 && gone.Count == blocks.Length)
            return RestoreResult.Lost;

        Use(client);
        bool wrapped = saved.Patches != null;
        SavedPatch[] boxes = saved.Patches ?? [new(saved.Position, saved.Orientation, saved.Size, saved.Front, saved.FalloffZ, false)];
        SavedPart[] parts = saved.Parts ?? [];
        var coverage = new CoverageMap<Entity>(saved.Cells, blocks, gone, SavedCuts.PatchesOf(saved), SavedCuts.KeptClearOf(saved));
        var (shared, bare) = PartNumbers.Of(coverage.Patches, boxes.Length, parts.Select(x => x.Box));
        var texture = new Shot(DecalTexture.Get(asset.Id));
        // Not those whose blocks are all gone; at least one is left, see above.
        List<DecalEntity>? handles = old != null && old.Root.Equals(root.Id) ? Lend(old) : null;
        List<Patch> patches;
        IEnumerable<Plan> plans = boxes.Select((b, i) => new Plan(Box(b), i, b.Masked || shared[i], texture, i, null, bare[i])).Concat(Pieces()).Where(x => !IsGone(coverage, x.Index)).ToList();
        try { patches = CreateAll(plans, root.Id, true, handles); }
        catch
        {
            if (handles != null)
                GiveBack(old!);
            throw;
        }
        var decal = new PlacedDecal(patches, wrapped, grid, root.Id, coverage, asset, saved);
        Reserve(decal, old);
        if (old == null)
            Ledger.Add(decal, grid, coverage.Blocks);
        else
        {
            HandedOver(old);
            Ledger.Replace(old, decal, grid, coverage.Blocks);
        }
        Wear(decal);
        FindOthers(decal);
        foreach (Patch patch in patches)
        {
            bool held = Hold(decal, patch);
            // Not whole for a moment first.
            if (!patch.Waiting && (held || coverage.HasClear || coverage.HasOthersIn(patch.Index) || coverage.IsFadedIn(patch.Index)))
            {
                patch.Waiting = true;
                patch.Render.SetSize(Unseen);
            }
            if (!held && !patch.Bare && NeedsCut(decal, patch))
                QueueCut(decal, patch);
        }
        if (decal.Parts.Count > 0)
        {
            Following.Add(decal);
            FindParts();
        }
        return RestoreResult.Restored;

        // They show as soon as their parts are found.
        IEnumerable<Plan> Pieces()
        {
            var followers = new Dictionary<(Entity, string), Follower>();
            for (int i = 0; i < parts.Length; i++)
            {
                SavedPart part = parts[i];
                if (Array.IndexOf(saved.PartOfBlock!, i) is not (>= 0 and var entry) || blocks[entry] is not { } block)
                    continue;
                DecalBox box = Box(boxes[part.Box]);
                var local = new RelativeTransform(new Vector3(part.Position[0], part.Position[1], part.Position[2]), new Quaternion(part.Orientation[0], part.Orientation[1], part.Orientation[2], part.Orientation[3]));
                if (!followers.TryGetValue((block, part.Id), out Follower? follower))
                    followers.Add((block, part.Id), follower = new Follower(block, part.Id, box.Local * RelativeTransform.Inverse(local)));
                yield return new Plan(box with { Local = local }, boxes.Length + i, true, texture, part.Box, follower);
            }
        }

        DecalBox Box(SavedPatch b)
        {
            DecalFalloff falloff = DecalFalloff.Default;
            (falloff.FalloffZ, falloff.FalloffAngle) = (b.FalloffZ, saved.FalloffAngle);
            return new(new RelativeTransform(new Vector3(b.Position[0], b.Position[1], b.Position[2]),
                new Quaternion(b.Orientation[0], b.Orientation[1], b.Orientation[2], b.Orientation[3])), new Vector3(b.Size[0], b.Size[1], b.Size[2]), falloff, b.Front, PictureSkew.Load(b.Skew));
        }
    }

    /// <summary>Whether a patch has lost all its blocks. One whose blocks were never known stays.</summary>
    private static bool IsGone(CoverageMap<Entity> coverage, int patch) => coverage.HasCutsIn(patch) && !coverage.IsAlive(patch);

    /// <summary>The game is about to take a watched grid or block out of the scene. Must not throw into the game.</summary>
    private static void OnLeavingScene(Entity owner)
    {
        try
        {
            var (removed, kept) = Ledger.OwnerRemoved(owner);
            int patchesBefore = _patchesGone;
            foreach (PlacedDecal decal in kept)
            {
                if (!decal.Coverage.Remove(owner))
                    continue;
                decal.Conditions.RemoveAll(c => ReferenceEquals(c.Entity, owner));
                foreach (Patch patch in decal.Patches)
                    if (patch.Destroyed || !decal.Coverage.PatchesOn(owner).Contains(patch.Index))
                        continue;
                    else if (IsGone(decal.Coverage, patch.Index))
                        Destroy(patch);
                    else
                        QueueCut(decal, patch);
            }
            int patchesLost = _patchesGone - patchesBefore;
            WorldStore.Changed();
            bool isGrid = removed.Count > 0 && ReferenceEquals(removed[0].Grid, owner);
            if (isGrid)
                WorldStore.GridLeft(_session!, owner, removed.Select(d => (d.Record, d.Asset)).Reverse().ToList());
            Log.Write($"Lifecycle: {(isGrid ? $"grid {owner.DEntity}" : $"block {VisibleSurface.NameOf(owner)}")} removed | "
                      + $"{removed.Count} decal(s) destroyed{(removed.Count > 0 ? $" (id {string.Join(", ", removed.Select(d => d.Id))})" : "")}, "
                      + $"{kept.Count} kept on their other blocks{(patchesLost > 0 ? $" without {patchesLost} surface(s)" : "")} | {Totals()}");
        }
        catch (Exception ex)
        {
            Log.Write($"Lifecycle: unexpected error: {ex}");
        }
    }

    /// <summary>
    /// Every half a second: whether a block under a decal was damaged, ground down or repaired. Asked instead of being told, because welding changes a
    /// block many times a second, and only a few of these changes can be seen on a decal.
    /// </summary>
    private static void WearNext()
    {
        // A few in each tick: all of a thousand at once would be felt.
        for (int i = 0; i < WornEach && _wearing.TryDequeue(out PlacedDecal? decal); i++)
            if (!decal.Destroyed)
                Wear(decal);
        if (_wearing.Count > 0 || Ledger.Count == 0 || Stopwatch.GetElapsedTime(_wornAt).TotalSeconds < 0.5)
            return;
        _wornAt = Stopwatch.GetTimestamp();
        FindParts();
        foreach (PlacedDecal decal in Ledger.Decals)
            _wearing.Enqueue(decal);
    }
    private const int WornEach = 40;
    private static readonly Queue<PlacedDecal> _wearing = new();

    private static void Wear(PlacedDecal decal)
    {
        try { FadeOnDamaged(decal); }
        catch (Exception ex)
        {
            if (!_wearFailed)
                Log.Write($"Wear: unexpected error, decals may look new on damaged blocks: {ex}");
            _wearFailed = true;
        }
    }

    private static void FadeOnDamaged(PlacedDecal decal)
    {
        foreach (CubeBlockComponent block in decal.Conditions)
        {
            float condition = block.EffectiveBuildProgress, strength = BlockWear.Strength(condition);
            if (!decal.Coverage.Fade(block.Entity, strength))
                continue;
            foreach (int index in decal.Coverage.PatchesOn(block.Entity))
                if (decal.Patches.FirstOrDefault(p => p.Index == index) is { Destroyed: false } patch)
                    QueueCut(decal, patch);
            if (_wearLogged++ < MostWearLogged)
                Log.Write($"Wear: block {VisibleSurface.NameOf(block.Entity)} at {condition * 100f:0} %, decal id={decal.Id} \"{decal.Record.Name}\" is {(strength <= 0f ? "hidden" : strength < 1f ? "washed out" : "whole again")} there"
                          + (_wearLogged == MostWearLogged ? " | not logged any more" : ""));
        }
    }

    private static void QueueCut(PlacedDecal decal, Patch patch)
    {
        // These first: what leaves the patch must be there already.
        foreach (Patch slice in patch.Slices)
            QueueCut(decal, slice);
        if (patch.CutPending)
            return;
        patch.CutPending = true;
        CutQueue.Enqueue((decal, patch));
    }

    /// <summary>
    /// Cuts away the part of decals that was on removed blocks, so it does not show on what was behind. The picture
    /// is made in the background and swapped in once it is loaded. A few at a time: a large explosion can hit many.
    /// </summary>
    private static void CutNext()
    {
        for (int i = CutJobs.Count - 1; i >= 0; i--)
        {
            CutJob job = CutJobs[i];
            try
            {
                if (Advance(job))
                    continue;
            }
            catch (Exception ex)
            {
                Log.Write($"Cut: FAILED for decal {job.Decal.Id}: {ex}");
                if (job.Decal.Pieces?.Contains(job.Patch) == true)
                    job.Patch.Next ??= new Shot(DecalTexture.Get(job.Decal.Asset.Id));      // rather too much of it than nothing
                else if (job.Patch is { Waiting: true, Main: null })
                    Reveal(job.Patch, new Shot(DecalTexture.Get(job.Decal.Asset.Id)));
            }
            job.Pin?.Dispose();
            CutJobs.RemoveAt(i);
        }
        while (HasRoom() && CutQueue.TryDequeue(out var next))
        {
            var (decal, patch) = next;
            patch.CutPending = false;
            if (patch.Destroyed || patch.Held)      // that one is cut when it was looked at
                continue;
            (DecalAsset asset, CutMap cuts) = (decal.Asset, CutsOf(decal, patch));
            bool clear = decal.Coverage.HasClear || decal.Coverage.HasOthersIn(patch.Index);
            // Welding and fights make many of these: from some point on less sharp ones, until the block is repaired.
            bool worn = decal.Coverage.IsFadedIn(patch.Index), small = worn && (DecalTexture.Written(TextureUse.Worn) > ManyWornBytes || !TextureSlots.ForExtras);
            if (!_cutsUsual && !worn && asset.Width * asset.Height > Dds.MaxExact && DecalTexture.Written(TextureUse.Decal) > ManyCutBytes)
            {
                _cutsUsual = true;
                Log.Write("Cut: many large pictures were cut since the start, from now on those that lose a block are less sharp until the world is loaded again after a restart.");
            }
            long budget = small ? PicturePieces.Few : worn || _cutsUsual ? PicturePieces.Usual : PicturePieces.Budget((long)asset.Width * asset.Height);
            PicturePieces.Piece piece = PieceOf(decal, patch, budget);
            if (small && !_wornSmall)
                Log.Write("Wear: many pictures for damaged blocks were made since the start, from now on they are less sharp. Repaired blocks are not affected.");
            _wornSmall |= small;
            CutJobs.Add(new CutJob(decal, patch, Crew.Run(() => WrapMasks.Write(asset, cuts, patch.Masked || clear, patch.Skew, piece, worn ? TextureUse.Worn : TextureUse.Decal)), Stopwatch.GetTimestamp()));
        }
    }

    /// <summary>Whether one more picture may be begun. While the world is loaded only those count that are still being made: the others wait for the game to load them, all at once.</summary>
    private static bool HasRoom()
    {
        int open = CutJobs.Count(j => !j.Applied);
        return open < MaxCutJobs || (LoadingScreen.On && open < MaxLoading && CutJobs.Count(j => !j.Picture.IsCompleted) < MaxMaking);
    }
    private const int MaxLoading = 128, MaxMaking = 6;

    /// <summary>What decals still wait for before they look as they should. Null: nothing.</summary>
    /// <param name="parts">Also moving parts that are not there yet.</param>
    public static string? Missing(bool parts)
    {
        int pictures = CutQueue.Count + CutJobs.Count(j => !j.Applied), looks = Looking.Count(l => l.Held.Count > 0), away = parts ? Following.Sum(d => d.Parts.Count(f => f.Entity == null && d.Patches.Any(p => ReferenceEquals(p.Part, f) && !p.Destroyed))) : 0;
        return pictures + looks + away == 0 ? null : $"{pictures} picture(s), {looks} decal(s) beside new blocks, {away} moving part(s)";
    }

    /// <summary>Behind the loading screen: goes on with pictures and waits for those that are being made, for that long at the most.</summary>
    public static void Hurry(double milliseconds)
    {
        long started = Stopwatch.GetTimestamp();
        FindParts();
        while (true)
        {
            Task[] making = [.. CutJobs.Where(j => !j.Picture.IsCompleted).Select(j => j.Picture)];
            int left = (int)(milliseconds - Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            if (making.Length == 0 || left <= 0)
                return;
            Task.WaitAny(making, left);
            CutNext();
        }
    }

    /// <summary>What its own picture holds, as sharp as those of the others that need one.</summary>
    private static PicturePieces.Piece PieceOf(PlacedDecal decal, Patch patch, long budget)
    {
        // A slice instead of what it is of, and mostly much smaller.
        (Slice? slice, patch) = (patch.Slice, patch.Main ?? patch);
        int at = Enumerable.Range(0, decal.Patches.Count).First(i => ReferenceEquals(decal.Patches[i], patch));
        return SavedCuts.PieceOf(decal.Asset.Width, decal.Asset.Height, decal.Coverage, [.. decal.Patches.Select(p => new SavedCuts.Box(p.Index, p.Masked, p.Bare, p.Skew))], at, budget, slice?.Keep.Rest());
    }

    /// <summary>
    /// Gives a decal that was placed with small masks sharp ones, all of them in the same frame: one after the other they would be seen changing.
    /// One decal at a time.
    /// </summary>
    private static void SharpenNext()
    {
        if (!Blurred.TryPeek(out var next))
            return;
        PlacedDecal decal = next.Decal;
        try
        {
            if (!decal.Destroyed)
            {
                _sharp ??= next.Small.Sharp();
                if (!_sharp.Ready)
                    return;
                foreach (Patch patch in decal.Patches)
                {
                    // One that has lost a block meanwhile, or lies on a damaged one, gets or has a sharp picture for that.
                    if (!(patch.Masked || decal.Coverage.HasClear) || patch.Destroyed || decal.Coverage.HasCutsIn(patch.Index) || decal.Coverage.HasOthersIn(patch.Index) || decal.Coverage.IsFadedIn(patch.Index))
                        continue;
                    if (_sharp[patch.Index] is { } shot)
                        Reveal(patch, shot);
                }
                Log.Write($"Sharpen: decal id={decal.Id}, {decal.Patches.Count(p => p.Masked)} surface(s) at once, {_sharp.Took:0} ms after it was begun, {_sharp.Making:0} of that to make the pictures and the rest to load them | {_sharp.Steps}");
            }
        }
        catch (Exception ex) { Log.Write($"Sharpen: FAILED for decal {decal.Id}, it stays a little soft: {ex}"); }
        if (_sharp != null)
            Retire(_sharp);
        _sharp = null;
        Blurred.Dequeue();
    }

    /// <summary>False when there is nothing more to do.</summary>
    private static bool Advance(CutJob job)
    {
        if (!job.Picture.IsCompleted)
            return true;
        // A newer picture of the same patch knows more about its blocks: never put an older one over it.
        if (job.Patch.Destroyed || (!job.Applied && CutJobs.Any(j => j.Started > job.Started && j.Applied && ReferenceEquals(j.Patch, job.Patch))))
            return false;
        if (job.Pin == null)
        {
            var (id, area) = job.Picture.GetAwaiter().GetResult();
            job.Shot = new Shot(DecalTexture.Get(id), area);
            job.Pin = new TexturePin(job.Shot.Texture);
        }
        if (!job.Pin.Ready)
            return true;
        // What leaves it must be there already.
        if (!job.Applied && job.Patch.Slices.Any(s => CutJobs.Any(j => !j.Applied && ReferenceEquals(j.Patch, s))))
            return true;
        if (!job.Applied)
        {
            job.Applied = true;
            if (job.Decal.Pieces?.Contains(job.Patch) == true)
                job.Patch.Next = job.Shot;
            else
                Reveal(job.Patch, job.Shot);
            Log.Write($"Cut: decal id={job.Decal.Id}{(job.Decal.Wrapped ? $" surface {job.Patch.Index}" : "")}{(job.Patch.Main != null ? " (slice)" : "")} {(job.Decal.Coverage.HasCutsIn(job.Patch.Index) ? "no longer shows where its removed blocks were" : job.Decal.Coverage.IsFadedIn(job.Patch.Index) ? "washed out or hidden on damaged blocks" : job.Decal.Coverage.HasOthersIn(job.Patch.Index) ? "keeps clear of blocks that came later" : job.Patch.Masked ? "masked" : job.Decal.Coverage.HasClear ? "keeps clear of screens and lamps" : "whole")} | "
                      + $"{job.Shot.Texture}, {Stopwatch.GetElapsedTime(job.Started).TotalMilliseconds:0} ms");
        }
        return job.Pin.Age < 5 || (job.Decal.Pieces != null && !job.Decal.Destroyed);     // by then the decal itself keeps it loaded
    }

    private static void SplitNext()
    {
        foreach (PlacedDecal decal in Following)
            if (decal.Pieces is { } pieces && pieces.All(p => p.Destroyed || p.Next != null))
                Split(decal, pieces);
    }

    /// <summary>
    /// A decal on moving parts was placed as the preview showed it, in one piece. Now all its pieces have their own pictures and take over in one frame:
    /// one after the other, or each with the whole picture first, they would be seen flickering.
    /// </summary>
    private static void Split(PlacedDecal decal, IReadOnlyList<Patch> pieces)
    {
        decal.Pieces = null;
        foreach (Patch patch in pieces.Where(p => !p.Destroyed))
            (patch.Shot, patch.Next, patch.Waiting) = (patch.Next!.Value, null, false);
        foreach (Patch patch in decal.Patches.Where(p => !p.Destroyed && (p.Joined || pieces.Contains(p))))
        {
            DropLeaving(patch);
            patch.Joined = false;
            if (!patch.Lent)
                Dress(patch);
        }
        Log.Write($"Parts: decal id={decal.Id} is in {pieces.Count(p => !p.Destroyed)} piece(s) now, all at once.");
    }

    /// <summary>
    /// The size must come first: only when it is given a texture, the renderer works out from the size at that moment how sharp it has to be.
    /// For one that is still <see cref="Unseen"/> it would keep only the smallest version, and show that later.
    /// </summary>
    private static void Reveal(Patch patch, Shot shot)
    {
        if (patch.Destroyed)
            return;
        DropLeaving(patch);
        bool other = patch.Waiting || patch.Shot.Area != shot.Area;
        (patch.Waiting, patch.Shot) = (false, shot);
        if (patch.Lent)
            return;
        if (other)
        {
            patch.Render.UpdateTransform(patch.ShownAt);
            patch.Render.SetSize(patch.ShownSize);
        }
        patch.Render.SetMaterial(shot.Texture.Material);
    }

    private static void Destroy(PlacedDecal decal)
    {
        decal.Destroyed = true;
        if (Following.Remove(decal))
            foreach (Follower follower in decal.Parts)
                Leave(follower);
        foreach (Patch patch in decal.Patches)
            Destroy(patch);
        if (decal.Patches.Any(p => p.Lent))
            DecalPreview.EditedGone(decal);     // now, before the render root goes
    }

    private static void Destroy(Patch patch)
    {
        DestroySlices(patch);
        if (patch.Destroyed)
            return;
        patch.Destroyed = true;
        _patchesGone++;
        if (!patch.Lent)
            Dispose(patch.Render);
    }

    private static void Dispose(DecalEntity render)
    {
        try
        {
            if (render.IsValid)
                render.Dispose();
        }
        catch (Exception ex)
        {
            Log.Write($"Destroy: failed for {render.Id}: {ex.Message}");
        }
    }

    /// <summary>created = destroyed + live must always hold; live 0 must mean watched 0 and no surfaces.</summary>
    /// <summary>For the log: what the placed decals take, and what is still to be done for them.</summary>
    public static string Memory() => $"{Totals()}, {(Ledger.Decals.Sum(d => d.Coverage.Bytes) + (1 << 19)) >> 20} MB of maps, {CutQueue.Count + CutJobs.Count + Blurred.Count + Retired.Count} job(s), {History.UndoCount + History.RedoCount} step(s) to undo or redo";

    /// <summary>What the placed decals show, or will in a moment.</summary>
    public static IEnumerable<DecalTexture> Textures() => Ledger.Decals.SelectMany(d => d.Patches).SelectMany(p => p.Slices.Concat(p.Leaving).Append(p)).Where(p => !p.Destroyed).SelectMany(p => p.Next is { } next ? [p.Texture, next.Texture] : new[] { p.Texture });

    private static string Totals() =>
        $"created {Ledger.Created}, destroyed {Ledger.Destroyed}, live {Ledger.Count} on {_patchesMade - _patchesGone} surface(s), watched {Ledger.Watched}";

    private static bool Same(PlacedDecal d, Placement p, DecalAsset asset) =>
        ReferenceEquals(d.Grid, p.Grid) && d.Asset.Id == asset.Id && d.Wrapped == (p.Wrap != null)
        // Around a missing block the rest of the surfaces can be others: then the one under the centre decides.
        && (d.Coverage.HasCuts && d.Patches[0] is { Index: 0, Bare: false } first ? SameBox(first, p)
            : d.Patches.All(x => x.Bare || SameBox(x, p)) && (d.Coverage.HasCuts || d.Patches.Count(x => x.Part == null) == p.Boxes.Count));

    private static bool SameBox(Patch x, Placement p) =>
        x.Box < p.Boxes.Count && Placement.Same(x.InGrid, x.Size, p.Boxes[x.Box].Local, p.Boxes[x.Box].Size);

    /// <summary>Removes one decal.</summary>
    public static void Remove(PlacedDecal decal)
    {
        if (!Ledger.RemoveFirst(d => ReferenceEquals(d, decal), out PlacedDecal removed))
            return;
        WorldStore.Changed();
        History.Did($"removing \"{removed.Record.Name}\"", [], [new Kept(removed)]);
        Log.Write($"Remove: decal id={removed.Id} \"{removed.Record.Name}\" removed | {Totals()}");
    }

    /// <summary>A decal under the crosshair.</summary>
    public readonly record struct Target(PlacedDecal Decal, Patch Patch, Vector3D Position, float Distance);

    /// <summary>All decals under the crosshair, the one to take first: those whose picture has something there before those that are only near, and the newest before older ones.</summary>
    public static List<Target> Aimed(Session client, float range, float usual)
    {
        var found = new List<Target>();
        if (Ledger.Count == 0 || Aim(client, range, usual) is not { } hit)
            return found;
        Vector3 at = (Vector3)WorldTransform.TransformInv(hit.Position, hit.Grid.Data.GetWorldTransform());
        var empty = new List<Target>();
        foreach (PlacedDecal d in Ledger.Decals)
            if (ReferenceEquals(d.Grid, hit.Grid) && PatchAt(d, at, hit.Part) is var (patch, x, y))
                (DecalInk.MayShow(d.Asset, x, y) ? found : empty).Add(new(d, patch, hit.Position, hit.Distance));
        found.AddRange(empty);
        return found;
    }

    /// <summary>The part of the decal that shows at this point, and where in the picture that is, or null.</summary>
    /// <param name="part">The moving part that the point is on, or null.</param>
    private static (Patch Patch, float X, float Y)? PatchAt(PlacedDecal decal, Vector3 gridLocal, Entity? part)
    {
        foreach (Patch patch in decal.Patches)
        {
            // One from before Phase 6.1 knows nothing of parts and can be taken anywhere.
            if (patch.Destroyed || patch.Bare || patch.Part is { Entity: null } || (decal.Parts.Count > 0 && !ReferenceEquals(patch.Part?.Entity, part)))
                continue;
            Vector3 p = RelativeTransform.TransformInv(gridLocal, patch.InGrid);
            if (MathF.Abs(p.X) > patch.Size.X * 0.5f || MathF.Abs(p.Y) > patch.Size.Y * 0.5f || p.Z > 0f || p.Z < -patch.Size.Z)
                continue;
            float x = p.X / patch.Size.X, y = p.Y / patch.Size.Y;
            if (patch.Skew is { } skew)
            {
                (x, y) = skew.ToPicture(new(x, y)) is var at ? (at.X, at.Y) : default;
                if (MathF.Abs(x) > 0.5f || MathF.Abs(y) > 0.5f)
                    continue;
            }
            if (!decal.Coverage.IsHidden(x, y) && (!patch.Masked || decal.Coverage.PatchAt(x, y) == patch.Index))
                return (patch, x, y);
        }
        return null;
    }

    /// <summary>In the whole world, also those whose grid is not here.</summary>
    public static int Count => Ledger.Count + WorldStore.WaitingCount + WorldStore.PlannedCount();
    /// <summary>With those that show once their blocks are built.</summary>
    public static int CountOn(Entity? grid) => grid == null ? 0 : Ledger.Decals.Count(d => ReferenceEquals(d.Grid, grid)) + WorldStore.PlannedCount(grid);

    public static void RemoveOn(Entity? grid)
    {
        var removed = new List<IUndoable>();
        while (grid != null && Ledger.RemoveFirst(d => ReferenceEquals(d.Grid, grid), out PlacedDecal decal))
            removed.Add(new Kept(decal));
        removed.Reverse();      // they come back oldest first
        if (grid != null)
            removed.AddRange(WorldStore.ForgetPlanned(grid));
        if (removed.Count == 0)
            return;
        WorldStore.Changed();
        History.Did($"removing all {removed.Count} of one grid", [], removed);
        Log.Write($"Remove: all {removed.Count} decal(s) of grid {grid!.DEntity} | {Totals()}");
    }

    /// <summary>In the whole world, also those whose grid is not here.</summary>
    public static void RemoveAll() => History.Did("removing all", [], TakeAll("chosen on the wheel"));

    /// <summary>Takes away every decal of the world. The caller tells the history.</summary>
    private static List<IUndoable> TakeAll(string reason)
    {
        List<IUndoable> removed = Ledger.Decals.Reverse().Select(d => (IUndoable)new Kept(d)).ToList();
        ClearAll(reason);
        removed.AddRange(WorldStore.ForgetWaiting());
        removed.AddRange(WorldStore.ForgetPlanned());
        return removed;
    }

    /// <summary>Recovered decals come in, as one step for undo.</summary>
    /// <param name="add">Adds them.</param>
    /// <param name="replace">All others go first.</param>
    public static void Recover(Session client, Func<List<IUndoable>> add, bool replace)
    {
        Use(client);
        List<IUndoable> removed = replace ? TakeAll("replaced by recovered ones") : [];
        History.Did("recovering", add(), removed);
    }

    /// <summary>Whether a decal that was just restored has lost blocks that the saved one still had.</summary>
    public static bool HasLostMore(SavedDecal saved) =>
        Ledger.Decals.Any(d => ReferenceEquals(d.Record.Mark, saved.Mark) && d.Coverage.Gone.Count > saved.Gone.Length);

    // ---- Undo and redo

    /// <summary>
    /// A decal that can go and come back. It keeps only what a save would, and the picture, which all its copies share: the decal itself is made anew.
    /// </summary>
    private sealed class Kept(PlacedDecal decal) : IUndoable
    {
        private readonly DecalAsset _asset = decal.Asset;
        private readonly WeakReference<Entity> _grid = new(decal.Grid);
        private SavedDecal _record = decal.Record;

        public bool TakeAway()
        {
            if ((Take(_record.Mark, _grid) ?? WorldStore.Forget(_record.Mark)) is not { } gone)
                return false;
            _record = gone;         // it may have lost a part
            return true;
        }

        public bool PutBack()
        {
            if (IsThere(_record.Mark))
                return false;       // it came back with the game's own undo
            try
            {
                _record = WorldStore.Renumber(_record);
                Entity? grid = GridOf(_record, _grid);
                RestoreResult result = grid == null ? RestoreResult.NotYet : Restore(_session!, _record, _asset, grid, true);
                if (result == RestoreResult.Restored || (result == RestoreResult.NotYet && WorldStore.Wait(_record, _asset)))
                    return true;
                Log.Write($"History: \"{_record.Name}\" cannot come back, {(result == RestoreResult.Lost ? "all blocks under it are gone" : "its grid is not here")}.");
            }
            catch (Exception ex) { Log.Write($"History: \"{_record.Name}\" could not come back: {ex}"); }
            return false;
        }
    }

    /// <summary>The very same grid, or the only one with its number after it went and came back.</summary>
    private static Entity? GridOf(SavedDecal record, WeakReference<Entity> last)
    {
        List<Entity> grids = _session!.GetEntitiesOfType<CubeGridComponent>().ToList();
        Entity? grid = last.TryGetTarget(out Entity? own) ? grids.Find(g => ReferenceEquals(g, own)) : null;
        if (grid != null || record.Grid < 0)
            return grid;
        List<Entity> numbered = grids.FindAll(g => GridHelper.GetGridId(g.Data) == record.Grid);
        return numbered.Count == 1 ? numbered[0] : null;
    }

    /// <summary>A decal that was changed: undo puts the one before in its place, redo the one after. There is always exactly one of the two.</summary>
    private sealed class Change(PlacedDecal before, PlacedDecal after) : IUndoable
    {
        private sealed class Side(PlacedDecal decal)
        {
            public readonly DecalAsset Asset = decal.Asset;
            public readonly WeakReference<Entity> Grid = new(decal.Grid);
            public SavedDecal Record = decal.Record;
        }

        private readonly Side _before = new(before), _after = new(after);

        public bool TakeAway() => Turn(_after, _before);
        public bool PutBack() => Turn(_before, _after);

        private static bool Turn(Side from, Side to)
        {
            PlacedDecal? there = Placed(from.Record.Mark);
            if (there != null)
                from.Grid.SetTarget(there.Grid);
            if ((there?.Record ?? WorldStore.Forget(from.Record.Mark)) is not { } now)
                return false;
            from.Record = now;          // it may have lost a part
            to.Record = WorldStore.Renumber(to.Record);
            try
            {
                Entity? grid = GridOf(to.Record, to.Grid);
                RestoreResult result = grid == null ? RestoreResult.NotYet : Restore(_session!, to.Record, to.Asset, grid, true, there);
                if (result == RestoreResult.Restored)
                    return true;
                if (result == RestoreResult.NotYet && WorldStore.Wait(to.Record, to.Asset))
                {
                    if (there != null)
                        Take(now.Mark);
                    return true;
                }
                Log.Write($"History: \"{to.Record.Name}\" cannot be as it was, {(result == RestoreResult.Lost ? "all blocks under it are gone" : "its grid is not here")}.");
            }
            catch (Exception ex) { Log.Write($"History: \"{to.Record.Name}\" could not be changed back: {ex}"); }
            if (there == null)
                WorldStore.Wait(now, from.Asset);
            return false;
        }
    }

    /// <summary>A decal came back with the game's undo and is now on top. Those that lay above it are made anew, so that they do again.</summary>
    public static void Raise(Session client, SavedDecal back, IReadOnlyList<object> order)
    {
        if (Placed(back.Mark)?.Grid is not { } grid)
            return;
        List<PlacedDecal> drawn = Ledger.Decals.Reverse().Where(d => ReferenceEquals(d.Grid, grid)).ToList();
        foreach (SavedDecal above in TakenDecals.Above(back, order, drawn.Select(d => d.Record)))
        {
            PlacedDecal old = drawn.First(d => ReferenceEquals(d.Record.Mark, above.Mark));
            if (old.Patches.Any(p => p.Lent))
                continue;       // the player is just changing it
            try
            {
                if (Restore(client, above, old.Asset, grid, true) == RestoreResult.Restored)
                    Ledger.RemoveFirst(d => ReferenceEquals(d, old), out _);
            }
            catch (Exception ex) { Log.Write($"Undo: \"{above.Name}\" stays below one that it lay on: {ex}"); }
        }
    }

    public static PlacedDecal? Placed(object mark) => Ledger.Decals.FirstOrDefault(d => ReferenceEquals(d.Record.Mark, mark));

    /// <summary>Drawn, or waiting for its grid.</summary>
    public static bool IsThere(object mark) => Placed(mark) != null || WorldStore.IsWaiting(mark);

    /// <summary>Removes a placed decal known by its mark: it may have been made anew since, also because its grid went and came back. Null: it is not there.</summary>
    /// <param name="grid">Is set to the grid it was on.</param>
    public static SavedDecal? Take(object mark, WeakReference<Entity>? grid = null)
    {
        if (!Ledger.RemoveFirst(d => ReferenceEquals(d.Record.Mark, mark), out PlacedDecal gone))
            return null;
        grid?.SetTarget(gone.Grid);
        return gone.Record;
    }

    public static void Undo(Session client) => Move(client, true);
    public static void Redo(Session client) => Move(client, false);

    private static void Move(Session client, bool undo)
    {
        Use(client);
        string name = undo ? "Undo" : "Redo";
        if ((undo ? History.Undo() : History.Redo()) is not { } result)
        {
            Log.Write($"{name}: nothing left.");
            return;
        }
        WorldStore.Changed();
        Log.Write($"{name}: {result.What}, {result.Changed} changed{(result.Failed > 0 ? $", {result.Failed} NOT POSSIBLE" : "")} | {History.UndoCount} to undo, {History.RedoCount} to redo | {Totals()}");
    }

    public static void ClearAll(string reason)
    {
        if (Ledger.Count == 0)
            return;
        int count = Ledger.Clear();
        WorldStore.Changed();
        Log.Write($"Clear ({reason}): removed {count} decal(s) | {Totals()}");
    }

    /// <param name="usual">See <see cref="VisibleSurface.CastAim"/>.</param>
    public static VisibleSurface.Hit? Aim(Session client, float range, float? usual = null)
    {
        WorldTransform camera = RenderEngineComponent.Instance.RenderContracts.GetSettings().CameraTransform;
        return VisibleSurface.CastNearest(client, camera.Position, camera.Orientation.GetForward(), usual ?? range, range);
    }

    public static Vector3D CameraPosition => RenderEngineComponent.Instance.RenderContracts.GetSettings().CameraTransform.Position;

    public static string Fmt(Vector3 v) => $"({v.X:0.000}, {v.Y:0.000}, {v.Z:0.000})";
}
