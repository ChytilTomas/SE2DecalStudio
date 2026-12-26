using System.Diagnostics;
using SE2DecalStudio;

/// <summary>What the game's thread does for each surface of a wrapped decal: when a preview comes to rest, when a block is lost, damaged or repaired.</summary>
internal static class MapBench
{
    public static void Run()
    {
        Console.WriteLine("surfaces | blocks | ms for one, half / 99 % / most: what it shows, the same on damaged blocks, as rectangles, all extents");
        foreach (var (patches, blocks) in new[] { (2, 8), (16, 64), (60, 400) })
        {
            CoverageMap<string> map = Map(patches, blocks), worn = Map(patches, blocks);
            foreach (string block in worn.Blocks)
                worn.Fade(block, 0.5f);
            Console.WriteLine($"{patches} | {blocks} | {Time(i => map.Cuts(i % patches, true))}, {Time(i => worn.Cuts(i % patches, true))}, {Time(i => map.Cuts(i % patches, true).Shown(1024))}, {Time(i => Map(patches, blocks), i => map.Extents(patches + i % 2))}");
        }
        CoverageMap<string> thousand = Map(16, 64);
        var all = Enumerable.Range(0, 1000).Select(_ => Map(3, 12)).ToArray();
        Console.WriteLine($"1000 decals, whether a block of each was damaged: {Time(_ => { foreach (var m in all) foreach (string b in m.AllBlocks!) m.Fade(b, 1f); })} ms");
    }

    private static CoverageMap<string> Map(int patches, int blocks)
    {
        int side = (int)Math.Ceiling(Math.Sqrt(blocks));
        string[] names = [.. Enumerable.Range(0, side * side).Select(i => $"b{i}")];
        return new((x, y) =>
        {
            int column = Math.Min((int)((x + 0.5f) * side), side - 1), row = Math.Min((int)((y + 0.5f) * side), side - 1), i = row * side + column;
            return (names[i], i * patches / (side * side));
        }, []);
    }

    private static string Time(Action<int> prepare, Action<int>? action = null)
    {
        action ??= prepare;
        for (int i = 0; i < 100; i++)
            action(i);
        var times = new double[400];
        for (int i = 0; i < times.Length; i++)
        {
            long t = Stopwatch.GetTimestamp();
            action(i);
            times[i] = Stopwatch.GetElapsedTime(t).TotalMilliseconds;
        }
        Array.Sort(times);
        return $"{times[200]:0.000} / {times[395]:0.000} / {times[^1]:0.000}";
    }
}
