using System.Diagnostics;
using SE2DecalStudio;
using SE2DecalStudio.Content;

/// <summary>Many decals, large pictures, and the same again and again: nothing may pile up, get lost or get worse. Offline: what the renderer does with it is seen in game only.</summary>
internal static class StressTests
{
    private static Raster Picture(int side, int seed)
    {
        var pixels = new byte[side * side * 4];
        for (int i = 0; i < side * side; i++)
            (pixels[i * 4], pixels[i * 4 + 1], pixels[i * 4 + 2], pixels[i * 4 + 3]) = ((byte)(i % side * 255 / side), (byte)(i / side * 255 / side), (byte)(seed * 37), (byte)((i / side / 16 + i % side / 16) % 5 == 0 ? 0 : 255));
        return new Raster(side, side, pixels);
    }

    private static long Settled()
    {
        for (int i = 0; i < 3; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }
        return GC.GetTotalMemory(true) >> 20;
    }

    private static CoverageMap<string> Hull(int sides) => new((x, y) =>
    {
        int side = Math.Min((int)((x + 0.5f) * sides), sides - 1), row = Math.Min((int)((y + 0.5f) * 8), 7);
        return (string.Intern($"b{side}-{row}"), side);
    }, []);

    public static void Run(Action<string, bool> report)
    {
        // Many decals of many pictures through a save, again and again.
        foreach (int count in new[] { 100, 500, 1000 })
        {
            DecalAsset[] assets = [.. Enumerable.Range(0, count / 10).Select(i => DecalAsset.Of(Picture(128, i)))];
            SavedDecal[] decals = [.. Enumerable.Range(0, count).Select(i => BlueprintTests.Decal(i) with { Asset = assets[i % assets.Length].Id })];
            var world = new SavedWorld(decals, new Dictionary<int, double[]>(), assets.ToDictionary(a => a.Id, a => a.Png));
            string first = world.ContentId();
            var time = Stopwatch.StartNew();
            byte[] file = WorldFile.Make(world);
            double made = time.Elapsed.TotalMilliseconds;
            int size = file.Length;
            time.Restart();
            for (int i = 0; i < 5; i++)
            {
                world = WorldFile.Read(file, out int skipped);
                file = WorldFile.Make(world);
            }
            report($"stress: {count} decals with {assets.Length} pictures, {size / 1024} KB, saved in {made:0} ms; five times loaded and saved ({time.ElapsedMilliseconds} ms) they are the same", world.ContentId() == first && file.Length == size
                && world.Pictures.All(p => DecalAsset.Restore(p.Key, p.Value).Picture.Id == p.Key));
        }

        // One picture on a thousand decals.
        Raster one = Picture(1024, 1);
        DecalAsset asset = DecalAsset.Of(one);
        report("stress: a thousand decals with the same picture share it", Enumerable.Range(0, 1000).AsParallel().All(_ => ReferenceEquals(DecalAsset.Of(one, asset.Png), asset)));

        // A preview that comes to rest 300 times, on hulls that differ.
        long before = Settled();
        CoverageMap<string>[] hulls = [.. new[] { 2, 5, 9 }.Select(Hull)];
        var known = new Dictionary<(int, int), string>();
        var clock = Stopwatch.StartNew();
        bool same = true;
        for (int i = 0; i < 300; i++)
        {
            CoverageMap<string> hull = hulls[i % 3];
            int sides = hull.Patches.Max() + 1, side = i % sides;
            PicturePieces.Piece piece = PicturePieces.Plan(1024, 1024, hull.Extents(sides).Select(e => (e, (PictureSkew?)null)).ToArray(), PicturePieces.Usual)[side];
            string id = PicturePieces.Make(PicturePieces.Source(asset, piece.Scale), hull.Cuts(side, true), true, null, piece).Id;
            same &= known.TryAdd((i % 3, side), id) || known[(i % 3, side)] == id;
        }
        long busy = clock.ElapsedMilliseconds;
        report($"stress: 300 masks in {busy} ms, equal ones are equal pictures: {known.Count} textures instead of 300", same && known.Count <= 16);
        PictureStore.Clear();
        long after = Settled();
        report($"... no memory is kept ({before} MB before, {after} MB after)", after - before < 8);

        // Blocks that are damaged, repaired and shot away, under many decals.
        CoverageMap<string>[] many = [.. Enumerable.Range(0, 1000).Select(i => Hull(1 + i % 4))];
        string[] blocks = [.. many[3].Blocks];
        clock.Restart();
        int changes = 0;
        for (int round = 0; round < 20; round++)
            foreach (CoverageMap<string> map in many)
                if (map.Fade(blocks[round % 8], round % 2 == 0 ? 0.4f : 1f))
                    changes++;
        double each = clock.Elapsed.TotalMilliseconds / 20;
        report($"stress: a hit under a thousand decals is known in {each:0.00} ms", each < 20 && changes > 0);
        foreach (CoverageMap<string> map in many)
            foreach (string block in blocks)
                map.Remove(block);
        report("... all blocks gone: nothing shows any more", many.All(m => Enumerable.Range(0, 4).All(p => !m.IsAlive(p) || m.Patches.Any(x => x == p))) && !many[3].ShowsAnything());

        // Asked for from several threads while it is let go of.
        DecalAsset[] shared = [.. Enumerable.Range(0, 6).Select(i => DecalAsset.Of(Picture(256, i + 40)))];
        bool right = true;
        Parallel.For(0, 600, i =>
        {
            DecalAsset a = shared[i % 6];
            if (i % 50 == 0)
                PictureStore.Clear();
            Raster r = PictureStore.Get(a, i % 3 == 0 ? 0.5 : 1);
            if (r.Width != (i % 3 == 0 ? 128 : 256))
                right = false;
        });
        PictureStore.Clear();
        report("stress: pictures are unpacked and let go of on many threads", right && PictureStore.Count == 0);

        // Of a narrow one a little smaller has the same width.
        DecalAsset narrow = DecalAsset.Of(new Raster(64, 1025, [.. Enumerable.Repeat((byte)200, 64 * 1025 * 4)]));
        Raster less = PictureStore.Get(narrow, 0.999), whole = PictureStore.Get(narrow);
        report("stress: two sizes with the same width are not mixed up", (less.Width, less.Height, whole.Height) == (64, 1024, 1025));
        PictureStore.Clear();

        // Pictures that nothing uses any more.
        int alive = Use();
        Settled();
        report($"stress: of 50 more pictures none stays in memory once unused ({alive} before, {DecalAsset.Alive} after)", DecalAsset.Alive <= alive - 50);
        GC.KeepAlive(shared);
        GC.KeepAlive(asset);

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        static int Use()
        {
            DecalAsset[] some = [.. Enumerable.Range(0, 50).Select(i => DecalAsset.Of(Picture(64, i + 100)))];
            int now = DecalAsset.Alive;
            GC.KeepAlive(some);
            return now;
        }
    }

    public static void Large(Action<string, bool> report)
    {
        long before = Settled();
        DecalAsset asset = Work(report);
        PictureStore.Clear();
        long after = Settled();
        report($"... and gives it back ({before} MB before, {after} MB after)", after - before < 40);
        GC.KeepAlive(asset);
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static DecalAsset Work(Action<string, bool> report)
    {
        long peak = 0;
        Raster picture = Picture(8192, 3);
        var clock = Stopwatch.StartNew();
        byte[] png = picture.ToPng();
        long wrote = clock.ElapsedMilliseconds;
        clock.Restart();
        var (asset, read) = DecalAsset.Restore(picture.Id, png);
        PictureStore.Keep(asset, read);
        report($"large: 8192 x 8192 kept as {png.Length >> 20} MB in {wrote} ms and read again in {clock.ElapsedMilliseconds} ms, the same", read.Id == picture.Id);
        CoverageMap<string> hull = Hull(40);
        PicturePieces.Piece[] plan = PicturePieces.Plan(8192, 8192, hull.Extents(40).Select(e => (e, (PictureSkew?)null)).ToArray(), PicturePieces.Budget(8192L * 8192));
        clock.Restart();
        Raster source = PicturePieces.Source(asset, plan[0].Scale);
        Console.WriteLine($"     made smaller to {source.Width} in {clock.ElapsedMilliseconds} ms");
        clock.Restart();
        long bytes = 0, cutting = 0;
        for (int i = 0; i < 40; i++)
        {
            using var file = new MemoryStream();
            long t = clock.ElapsedMilliseconds;
            Raster piece = PicturePieces.Make(PicturePieces.Source(asset, plan[i].Scale), hull.Cuts(i, true), true, null, plan[i]);
            cutting += clock.ElapsedMilliseconds - t;
            bytes += Dds.Write(file, piece, plan[i].Compress);
            peak = Math.Max(peak, Environment.WorkingSet >> 20);
        }
        report($"large: on 40 surfaces in {clock.ElapsedMilliseconds} ms, of that {cutting} for cutting, {bytes >> 20} MB on the graphics card, as sharp as the picture ({plan[0].Scale:0.00}), the process took {peak} MB", plan[0].Scale > 0.85 && bytes < 140L << 20);
        report("... made smaller once, not for each surface", cutting < 3000);
        return asset;
    }
}
