namespace SE2DecalStudio.Content;

/// <summary>
/// A picture as it is stored with a world: a PNG in memory, known by the hash of its pixels. Decals that show the
/// same picture share one. It is freed when nothing uses it any more.
/// </summary>
internal sealed class DecalAsset
{
    private static readonly Dictionary<string, WeakReference<DecalAsset>> Known = new();

    public string Id { get; }
    public int Width { get; }
    public int Height { get; }
    public byte[] Png { get; }

    private DecalAsset(Raster picture, byte[] png) => (Id, Width, Height, Png) = (picture.Id, picture.Width, picture.Height, png);

    /// <summary>The asset for a picture; an existing one if the picture is known. Slow.</summary>
    /// <param name="png">Its file, if there is one already.</param>
    public static DecalAsset Of(Raster picture, byte[]? png = null) => Find(picture.Id) ?? Share(new DecalAsset(picture, png ?? picture.ToPng()));

    /// <summary>From a stored PNG. Throws <see cref="ContentException"/> unless it is exactly the picture it claims to be. Slow.</summary>
    public static (DecalAsset Asset, Raster Picture) Restore(string id, byte[] png)
    {
        Raster picture = ImageImport.Decode(png, out _);
        if (picture.Id != id)
            throw new ContentException($"stored picture {id} is damaged");
        return (Find(id) ?? Share(new DecalAsset(picture, png)), picture);
    }

    /// <summary>Slow.</summary>
    public Raster Decode() => ImageImport.Decode(Png, out _);

    /// <summary>How many are in use, for the log and tests.</summary>
    public static int Alive
    {
        get { lock (Known) return Known.Values.Count(r => r.TryGetTarget(out _)); }
    }

    /// <summary>For the log.</summary>
    public static (int Count, long Bytes) InUse
    {
        get
        {
            lock (Known)
            {
                var used = Known.Values.Select(r => r.TryGetTarget(out DecalAsset? asset) ? asset : null).OfType<DecalAsset>().ToList();
                return (used.Count, used.Sum(a => (long)a.Png.Length));
            }
        }
    }

    private static DecalAsset? Find(string id)
    {
        lock (Known)
            return Known.TryGetValue(id, out var reference) && reference.TryGetTarget(out DecalAsset? asset) ? asset : null;
    }

    private static DecalAsset Share(DecalAsset asset)
    {
        lock (Known)
        {
            if (Known.TryGetValue(asset.Id, out var reference) && reference.TryGetTarget(out DecalAsset? other))
                return other;       // another thread was faster
            foreach (string gone in Known.Where(k => !k.Value.TryGetTarget(out _)).Select(k => k.Key).ToList())
                Known.Remove(gone);
            Known[asset.Id] = new(asset);
            return asset;
        }
    }
}
