using System.Diagnostics;
using SE2DecalStudio;
using SE2DecalStudio.Content;

/// <summary>What the plugin does now, called the way the plugin calls it. Only this file differs between the versions that are compared.</summary>
internal static partial class PictureBench
{
    private static DecalAsset Keep(byte[] file, Raster r)
    {
        string path = Path.GetTempFileName();
        try
        {
            File.WriteAllBytes(path, file);
            var (picture, png, _) = ImageImport.Read(path);     // reads it once more; that is in the first time already
            return DecalAsset.Of(picture, png);
        }
        finally { File.Delete(path); }
    }

    private static (long Bytes, Raster Shown) Texture(Raster r)
    {
        using var output = new MemoryStream();
        Dds.Write(output, r);
        return (output.Length, Bc7Reader.Picture(output.ToArray(), r.Width, r.Height));
    }

    /// <summary>A picture over several sides of a hull: how sharp each part is, compared with the picture itself.</summary>
    public static void Wrapped()
    {
        Console.WriteLine("picture | sides of the hull | per side | share of the sharpness | VRAM MB | ms");
        foreach (int side in new[] { 1024, 2048, 4096, 8192 })
        {
            DecalAsset asset = DecalAsset.Of(ImageImport.Decode(Png(side, Kinds[4].Draw(side)), out _));
            foreach (int faces in new[] { 2, 4, 8, 16 })
            {
                var blocks = Enumerable.Range(0, faces).Select(_ => new object()).ToArray();
                var map = new CoverageMap<object>((x, y) => (int)Math.Clamp((x + 0.5f) * faces, 0, faces - 1) is var i ? (blocks[i], i) : default);
                long t = Stopwatch.GetTimestamp(), bytes = 0;
                PicturePieces.Piece[] pieces = PicturePieces.Plan(asset.Width, asset.Height, map.Extents(faces).Select(e => (e, (PictureSkew?)null)).ToArray(), PicturePieces.Budget((long)asset.Width * asset.Height));
                Raster whole = PicturePieces.Source(asset, pieces[0].Scale);
                Enumerable.Range(0, faces).AsParallel().WithDegreeOfParallelism(3).ForAll(i =>
                {
                    using var output = new MemoryStream();
                    Interlocked.Add(ref bytes, Dds.Write(output, PicturePieces.Make(whole, map.Cuts(i, true), true, null, pieces[i]), pieces[i].Compress));
                });
                Console.WriteLine(F($"E livery {side} | {faces} | {whole.Width}x{whole.Height} | {100.0 * whole.Width / side:0} % | {bytes / 1048576.0:0.0} | {Ms(t):0}"));
            }
        }
    }
}
