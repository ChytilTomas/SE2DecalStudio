using System.Diagnostics;
using System.Runtime.CompilerServices;
using SE2DecalStudio;
using SE2DecalStudio.Content;

/// <summary>World after world: what the plugin keeps of each. And the search for what holds on to one that was left.</summary>
internal static class MemoryTests
{
    private sealed class Block(string name)
    {
        public readonly string Name = name;
        public readonly byte[] Weight = new byte[1000];
    }

    private static long Settled()
    {
        for (int i = 0; i < 3; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }
        return GC.GetTotalMemory(true) >> 10;
    }

    public static void Run(Action<string, bool> report)
    {
        // Eight worlds with pictures of their own: loaded, cut for a hull, drawn over, saved, left.
        var worlds = new List<WeakReference>();
        var kept = new List<long>();
        var clock = Stopwatch.StartNew();
        for (int i = 0; i < 8; i++)
        {
            worlds.AddRange(Play(i));
            PictureStore.Clear();       // as when a world is left
            kept.Add(Settled());
        }
        long grown = kept[^1] - kept[1];
        report($"memory: eight worlds in {clock.ElapsedMilliseconds} ms, {string.Join(", ", kept)} KB after each", grown < 1024);
        report("... no block, map or picture of them is left", worlds.All(w => !w.IsAlive) && PictureStore.InUse == (0, 0L));

        // The search itself.
        Block gone = new("old"), there = new("new");
        (List<string> Found, bool All) Look() => Holds.Find([typeof(Statics)], o => ReferenceEquals(o, gone), t => t == typeof(Stranger));
        Statics.List.AddRange([there, there]);
        Statics.Weak.SetTarget(gone);
        Statics.Table.Add(gone, "x");
        Statics.Other = new Stranger { Holds = gone };
        Statics.Itself = Statics.Itself2 = new object[] { Statics.List, null! };
        ((object[])Statics.Itself)[1] = Statics.Itself;
        report("memory: weak references, circles and what others hold do not count", Look() is { Found.Count: 0, All: true });
        void Finds(string how, Action hold, Action let, string way)
        {
            hold();
            var with = Look();
            let();
            report($"... found in {how} ({string.Join(", ", with.Found)})", with.Found.Contains(way) && Look().Found.Count == 0);
        }
        Finds("a list", () => Statics.List.Add(gone), () => { Statics.List.Clear(); Statics.List.TrimExcess(); }, "Statics.List._items[]");
        Finds("a structure in a dictionary", () => Statics.Map["a"] = (1, gone), () => { Statics.Map.Clear(); Statics.Map.TrimExcess(); }, "Statics.Map._entries[].value.Item2");
        Finds("an action that was kept", () => Statics.Later = () => Console.WriteLine(gone.Name), () => Statics.Later = null, "Statics.Later._target.gone");
        Finds("a property", () => Statics.Shown = gone, () => Statics.Shown = null, "Statics.Shown");
    }

    private sealed class Stranger
    {
        public object? Holds;
    }

    private static class Statics
    {
        public static readonly List<Block> List = [];
        public static readonly Dictionary<string, (int, Block?)> Map = [];
        public static readonly WeakReference<Block> Weak = new(null!);
        public static readonly ConditionalWeakTable<Block, string> Table = [];
        public static Action? Later;
        public static object? Other, Itself, Itself2;
        public static Block? Shown { get; set; }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static List<WeakReference> Play(int number)
    {
        var all = new List<WeakReference>();
        for (int d = 0; d < 6; d++)
        {
            var pixels = new byte[512 * 512 * 4];
            new Random(number * 100 + d).NextBytes(pixels.AsSpan(0, 40000));
            Array.Fill(pixels, (byte)255, 40000, pixels.Length - 40000);
            DecalAsset asset = DecalAsset.Of(new Raster(512, 512, pixels));
            Block[] blocks = [.. Enumerable.Range(0, 8).Select(i => new Block($"{number} {i}"))];
            var map = new CoverageMap<Block>((x, _) => (blocks[(int)Math.Clamp((x + 0.5f) * 8, 0, 7)], x < 0 ? 0 : 1), []);
            PicturePieces.Piece[] plan = PicturePieces.Plan(512, 512, map.Extents(2).Select(e => (e, (PictureSkew?)null)).ToArray(), PicturePieces.Usual);
            for (int side = 0; side < 2; side++)
                Dds.Write(Stream.Null, PicturePieces.Make(PicturePieces.Source(asset, 1), map.Cuts(side, true), true, null, plan[side]), side == 1);
            map.Fade(blocks[0], 0.5f);
            map.Remove(blocks[7]);
            all.AddRange([new(asset), new(map), .. blocks.Select(b => new WeakReference(b))]);
        }
        return all;
    }
}
