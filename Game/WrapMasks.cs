using System.Collections.Concurrent;
using System.Diagnostics;
using Keen.VRage.Core;
using Keen.VRage.Library.Mathematics;
using SE2Core;
using SE2DecalStudio.Content;

namespace SE2DecalStudio.Game;

/// <summary>What a box shows: a texture, and the part of the box that it is for. The renderer is told only of that part, see <see cref="PicturePieces"/>.</summary>
internal readonly record struct Shot(DecalTexture Texture, PictureArea Area)
{
    /// <summary>A picture for the whole box.</summary>
    public Shot(DecalTexture texture) : this(texture, texture.Around) { }

    public RelativeTransform Place(in RelativeTransform box, Vector3 size) =>
        new(box.Position + Placement.Right(box) * (Area.Middle.X * size.X) + Placement.Up(box) * (Area.Middle.Y * size.Y), box.Orientation);

    public Vector3 Size(Vector3 box) => new(box.X * Area.Size.X, box.Y * Area.Size.Y, box.Z);
}

/// <summary>
/// The pictures for the masked boxes of a wrapped decal, each with only the part that belongs to it, and for all boxes of a decal over a screen or a lamp. Made in the background
/// and kept loaded until disposed. The preview makes them and the placed decal takes over the same ones. Client scene tick only.
/// </summary>
internal sealed class WrapMasks : IDisposable
{
    private readonly long _started = Stopwatch.GetTimestamp();
    private readonly Task<(string Id, PictureArea Area)?[]> _pictures;
    private readonly CutMap?[] _cuts;

    private Shot?[]? _shots;
    private TexturePin? _pin;
    private bool _failed;

    public Placement Placement { get; }
    public DecalAsset Asset { get; }
    /// <summary>Less sharp than they can be: a placed decal gets better ones, see <see cref="Sharp"/>.</summary>
    public bool Soft { get; }

    /// <param name="budget">See <see cref="PicturePieces"/>.</param>
    public WrapMasks(Placement placement, DecalAsset asset, long budget)
        : this(placement, asset, placement.Boxes.Select((_, i) => placement.Masked![i] || placement.Coverage?.HasClear == true ? placement.Coverage!.Cuts(i, placement.Masked[i]) : null).ToArray(), budget)
    {
    }

    /// <summary>The same in full quality.</summary>
    public WrapMasks Sharp() => new(Placement, Asset, _cuts, PicturePieces.Budget(Pixels(Asset)));
    /// <summary>For the log: what the background work took.</summary>
    public Steps Steps { get; } = new();

    private WrapMasks(Placement placement, DecalAsset asset, CutMap?[] cuts, long budget)
    {
        (Placement, Asset, _cuts) = (placement, asset, cuts);
        var extents = placement.Coverage!.Extents(cuts.Length);
        int[] made = [.. Enumerable.Range(0, cuts.Length).Where(i => cuts[i] != null)];
        var boxes = made.Select(i => (placement.Masked![i] ? extents[i] : PicturePieces.All, placement.Boxes[i].Skew)).ToArray();
        var pieces = PicturePieces.Plan(asset.Width, asset.Height, boxes, budget);
        long full = PicturePieces.Budget(Pixels(asset));
        Soft = budget < full && made.Length > 0 && PicturePieces.Plan(asset.Width, asset.Height, boxes, full)[0].Scale > pieces[0].Scale * 1.01;
        _pictures = Crew.Run(() =>
        {
            Steps.Begin();
            var pictures = new (string, PictureArea)?[cuts.Length];
            Crew.For(made.Length, n => pictures[made[n]] = Write(asset, cuts[made[n]]!, true, boxes[n].Skew, pieces[n], TextureUse.Decal, Steps), 3);
            Steps.End();
            return pictures;
        });
    }

    private static long Pixels(DecalAsset asset) => (long)asset.Width * asset.Height;

    /// <summary>Background thread. Returns the picture's id, and for which part of the box it is.</summary>
    /// <param name="smooth">For an edge that is not hidden by the end of a block.</param>
    /// <param name="skew">How the picture lies in the box, if it does not fill it.</param>
    public static (string Id, PictureArea Area) Write(DecalAsset asset, CutMap cuts, bool smooth, PictureSkew? skew, PicturePieces.Piece piece, TextureUse use, Steps? steps = null)
    {
        // The copies of a ship all need the same. The files stay until the game exits.
        string key = PicturePieces.Key(asset, cuts, smooth, skew, piece);
        Interlocked.Increment(ref _asked);
        Lazy<(string, PictureArea)> made = Made.GetOrAdd(key, _ => new(() =>
        {
            long started = Stopwatch.GetTimestamp();
            Raster source = PicturePieces.Source(asset, piece.Scale);
            long unpacked = Stopwatch.GetTimestamp();
            Raster cut = PicturePieces.Make(source, cuts, smooth, skew, piece);
            string id = cut.Id;
            long done = Stopwatch.GetTimestamp();
            bool compressed = DecalTexture.Write(cut, use, piece.Compress);
            steps?.Add(started, unpacked, done);
            return (id, (piece with { Compress = compressed }).Area);
        }));
        try { return made.Value; }
        catch
        {
            Made.TryRemove(new(key, made));       // the next one tries again
            throw;
        }
    }
    private static readonly ConcurrentDictionary<string, Lazy<(string, PictureArea)>> Made = new();

    /// <summary>Background thread, while the world is loaded: makes what saved decals will ask for. Only the files; if they need others in the end, these stay unused.</summary>
    /// <param name="asset">All of them have this picture.</param>
    public static void WriteAhead(IEnumerable<SavedDecal> saved, DecalAsset asset, Func<bool> stop)
    {
        SavedCuts.Cut[] cuts = [.. saved.SelectMany(d => SavedCuts.Of(d, asset.Width, asset.Height))];
        Crew.For(cuts.Length, i =>
        {
            if (stop())
                return;
            Write(asset, cuts[i].Cuts, cuts[i].Smooth, cuts[i].Skew, cuts[i].Piece, TextureUse.Decal);
            Interlocked.Increment(ref _ahead);
        }, 4);
    }

    private static int _asked, _ahead;
    /// <summary>For the log: how many were made or found by <see cref="WriteAhead"/>.</summary>
    public static int Ahead => _ahead;
    /// <summary>For the log: how many cut pictures were needed, and how many of these had to be made.</summary>
    public static int Asked => _asked;
    public static int Different => Made.Count;

    /// <summary>There are none: every box shows the whole picture.</summary>
    public bool Failed => _failed;

    /// <summary>Loaded, or it cannot be made. Call every frame until then.</summary>
    public bool Ready
    {
        get
        {
            if (_failed)
                return true;
            if (_shots == null)
            {
                if (!_pictures.IsCompleted)
                    return false;
                try
                {
                    _shots = Array.ConvertAll(_pictures.GetAwaiter().GetResult(), p => p is var (id, area) ? new Shot(DecalTexture.Get(id), area) : (Shot?)null);
                    Making = Stopwatch.GetElapsedTime(_started).TotalMilliseconds;
                    _pin = new TexturePin([.. _shots.Where(s => s != null).Select(s => s!.Value.Texture)]);
                }
                catch (Exception ex)
                {
                    (_failed, _shots) = (true, null);
                    Log.Write($"Wrap: the masks could not be made, the decal may also show beside its surface: {ex}");
                    return true;
                }
            }
            if (!_pin!.Ready)
                return false;
            if (Took == 0)
                Took = Stopwatch.GetElapsedTime(_started).TotalMilliseconds;
            return true;
        }
    }

    public double Took { get; private set; }
    /// <summary>Of that until the files were there; the rest is the game loading them.</summary>
    public double Making { get; private set; }
    /// <summary>For one box, or null if it shows the whole picture.</summary>
    public Shot? this[int box] => _shots?[box];

    public void Dispose()
    {
        _pin?.Dispose();
        _pin = null;
    }
}

/// <summary>How long the steps of making pictures took, and how busy the computer was. Any thread.</summary>
internal sealed class Steps
{
    private readonly long _asked = Stopwatch.GetTimestamp();
    private readonly object _lock = new();
    private double _began, _all, _unpack, _cut, _file, _processor;
    private TimeSpan _used;

    public void Begin() => (_began, _used) = (Stopwatch.GetElapsedTime(_asked).TotalMilliseconds, Environment.CpuUsage.TotalTime);

    /// <summary>The slowest surface of each.</summary>
    public void Add(long started, long unpacked, long cut)
    {
        lock (_lock)
            (_unpack, _cut, _file) = (Math.Max(_unpack, Stopwatch.GetElapsedTime(started, unpacked).TotalMilliseconds), Math.Max(_cut, Stopwatch.GetElapsedTime(unpacked, cut).TotalMilliseconds), Math.Max(_file, Stopwatch.GetElapsedTime(cut).TotalMilliseconds));
    }

    public void End()
    {
        _all = Stopwatch.GetElapsedTime(_asked).TotalMilliseconds - _began;
        _processor = (Environment.CpuUsage.TotalTime - _used).TotalMilliseconds / Math.Max(_all, 1);
    }

    public override string ToString() =>
        $"started after {_began:0} ms, then {_all:0}: unpacking {_unpack:0}, cutting {_cut:0}, compressing and writing {_file:0} | {Crew.Size} of {Environment.ProcessorCount} threads, the game kept {_processor:0.0} busy meanwhile";
}
