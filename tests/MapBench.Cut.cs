using System.Diagnostics;
using SE2DecalStudio;
using SE2DecalStudio.Content;

internal static partial class CutBench
{
    public static void Run()
    {
        var pixels = new byte[7232 * 7232 * 4];
        new Random(1).NextBytes(pixels);
        var source = new Raster(7232, 7232, pixels);
        CoverageMap<string> hull = new((x, _) => (string.Intern($"b{(int)((x + 0.5f) * 39.9f)}"), (int)((x + 0.5f) * 39.9f)), []);
        var part = new Texels(200, 0, 464, 7232);
        CutMap cuts = hull.Cuts(1, true);
        for (int i = 0; i < 4; i++)
        {
            long t = Stopwatch.GetTimestamp();
            cuts.Texels(7232, 7232, true, part);
            double texels = Stopwatch.GetElapsedTime(t).TotalMilliseconds;
            t = Stopwatch.GetTimestamp();
            Raster made = PicturePieces.Make(source, cuts, true, null, new(1, (7232, 7232), part, true));
            double make = Stopwatch.GetElapsedTime(t).TotalMilliseconds;
            t = Stopwatch.GetTimestamp();
            _ = made.Id;
            Console.WriteLine($"texels on one thread {texels:0}, make {make:0}, id {Stopwatch.GetElapsedTime(t).TotalMilliseconds:0} ms");
        }
    }
}
