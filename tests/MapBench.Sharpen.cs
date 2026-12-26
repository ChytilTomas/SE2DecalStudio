using System.Diagnostics;
using SE2DecalStudio;
using SE2DecalStudio.Content;

internal static partial class CutBench
{
    /// <summary>"bench-sharpen picture.png folder [threads]": what a placed wrapped decal waits for, step by step, as in the game: three surfaces at a time, written to the disk.</summary>
    public static void Sharpen(string picture, string folder, int threads)
    {
        ThreadPool.GetMinThreads(out _, out int io);
        if (threads > 0)
        {
            ThreadPool.SetMinThreads(1, io);
            ThreadPool.SetMaxThreads(threads, Math.Max(io, 1));
        }
        for (int round = 0; round < 3; round++)
        {
            PictureStore.Clear();
            var clock = Stopwatch.StartNew();
            DecalAsset asset = DecalAsset.Of(ImageImport.Read(picture).Picture);
            PictureStore.Clear();
            clock.Restart();
            _ = PictureStore.Get(asset);
            double decode = clock.Elapsed.TotalMilliseconds;
            clock.Restart();
            Raster less = PictureStore.Get(asset, 0.9);
            double resize = clock.Elapsed.TotalMilliseconds;
            clock.Restart();
            _ = less.ToPng();
            double png = clock.Elapsed.TotalMilliseconds;
            CoverageMap<string> hull = new((x, _) => x < -0.1f ? ("a", 0) : x < 0.15f ? ("b", 1) : x < 0.3f ? ("c", 2) : ("d", 3), []);
            var plan = PicturePieces.Plan(asset.Width, asset.Height, hull.Extents(4).Select(e => (e, (PictureSkew?)null)).ToArray(), PicturePieces.Budget((long)asset.Width * asset.Height));
            double[] cut = new double[4], id = new double[4], pack = new double[4], write = new double[4];
            clock.Restart();
            Crew.Run(() => { Crew.For(4, i =>
            {
                long t = Stopwatch.GetTimestamp();
                Raster made = PicturePieces.Make(PicturePieces.Source(asset, plan[i].Scale), hull.Cuts(i, true), true, null, plan[i]);
                cut[i] = Stopwatch.GetElapsedTime(t).TotalMilliseconds;
                t = Stopwatch.GetTimestamp();
                _ = made.Id;
                id[i] = Stopwatch.GetElapsedTime(t).TotalMilliseconds;
                t = Stopwatch.GetTimestamp();
                using var memory = new MemoryStream();
                Dds.Write(memory, made, plan[i].Compress);
                pack[i] = Stopwatch.GetElapsedTime(t).TotalMilliseconds;
                t = Stopwatch.GetTimestamp();
                using (var file = new FileStream(Path.Combine(folder, $"bench{i}.dds"), FileMode.Create))
                    memory.WriteTo(file);
                write[i] = Stopwatch.GetElapsedTime(t).TotalMilliseconds;
            }, 3); return 0; }).Wait();
            Console.WriteLine($"{(threads > 0 ? threads : "all")} threads: unpack {decode:0}, make smaller {resize:0}, pack as PNG {png:0} | all surfaces {clock.ElapsedMilliseconds} ms | each: cut {Show(cut)}, id {Show(id)}, compress {Show(pack)}, disk {Show(write)}");
        }
        foreach (int i in Enumerable.Range(0, 4))
            File.Delete(Path.Combine(folder, $"bench{i}.dds"));
        static string Show(double[] v) => string.Join("/", v.Select(x => x.ToString("0")));
    }
}
