namespace SE2DecalStudio.Content;

/// <summary>
/// Pictures that were unpacked a moment ago: when a world is loaded or a ship is damaged, many textures are made from the same few, and unpacking a large one for each of them
/// would take most of the time. Any thread.
/// </summary>
internal static class PictureStore
{
    private const long Most = 96L << 20;        // pixels kept for longer than they are used, 384 MB; one alone may be all of that
    private const long Kept = 15000;            // milliseconds

    private sealed class Entry(Func<Raster> make)
    {
        public readonly Lazy<Raster> Picture = new(make);
        public long Used = Environment.TickCount64;
    }

    private static readonly Dictionary<(string Id, (int Width, int Height) Size), Entry> Entries = [];
    // Also after a world was left: what was still being made then puts its pictures here.
    private static readonly Timer Tidying = new(static _ => Tidy(), null, 2000, 2000);

    /// <summary>Slow the first time.</summary>
    /// <param name="scale">Of its sides; 1: the picture itself.</param>
    public static Raster Get(DecalAsset asset, double scale = 1.0)
    {
        (int Width, int Height) size = scale >= 1.0 ? (asset.Width, asset.Height) : (Math.Max(1, (int)Math.Round(asset.Width * scale)), Math.Max(1, (int)Math.Round(asset.Height * scale)));
        Entry? entry;
        lock (Entries)
        {
            if (!Entries.TryGetValue((asset.Id, size), out entry))
                Entries.Add((asset.Id, size), entry = new Entry(() => size.Width == asset.Width && size.Height == asset.Height ? asset.Decode() : Get(asset).Resized(size.Width, size.Height)));
            entry.Used = Environment.TickCount64;
        }
        try
        {
            Raster picture = entry.Picture.Value;
            Interlocked.Exchange(ref entry.Used, Environment.TickCount64);      // later than the picture that it was made from: that one goes first
            Tidy();
            return picture;
        }
        catch
        {
            lock (Entries)
                Entries.Remove((asset.Id, size));
            throw;
        }
    }

    /// <summary>One that was unpacked or drawn just now and will be needed again.</summary>
    public static void Keep(DecalAsset asset, Raster picture)
    {
        var entry = new Entry(() => picture);
        _ = entry.Picture.Value;
        lock (Entries)
            Entries[(asset.Id, (asset.Width, asset.Height))] = entry;
        Tidy();
    }

    /// <summary>Lets go of what was not used for some seconds. Now and then, from any thread.</summary>
    public static void Tidy()
    {
        lock (Entries)
        {
            if (Entries.Count == 0)
                return;
            long now = Environment.TickCount64, pixels = 0;
            foreach (var (key, entry) in Entries.OrderByDescending(e => e.Value.Used).ToList())
            {
                pixels += entry.Picture.IsValueCreated ? (long)entry.Picture.Value.Width * entry.Picture.Value.Height : 0;
                if (now - entry.Used > Kept || (pixels > Most && Entries.Count > 1 && now != entry.Used))
                    Entries.Remove(key);
            }
        }
    }

    /// <summary>For the log and tests.</summary>
    public static int Count
    {
        get { lock (Entries) return Entries.Count; }
    }

    /// <summary>For the log.</summary>
    public static (int Count, long Pixels) InUse
    {
        get { lock (Entries) return (Entries.Count, Entries.Values.Sum(e => e.Picture.IsValueCreated ? (long)e.Picture.Value.Width * e.Picture.Value.Height : 0)); }
    }

    public static void Clear()
    {
        lock (Entries)
            Entries.Clear();
    }
}
