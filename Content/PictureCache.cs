using System.Diagnostics;

namespace SE2DecalStudio.Content;

/// <summary>Where a small picture is: a part of a larger one with several of them.</summary>
/// <param name="Sheet">The id of the larger one.</param>
internal sealed record SheetPart(string Sheet, Texels Part);

/// <summary>
/// Small pictures for the window, made one after another in the background and kept while the game runs. What was asked
/// for last is made first. Many share one file: each file that the window shows takes one of the game's places for textures until the game
/// exits, and scrolling through all icons one by one would use them up.
/// </summary>
/// <param name="write">Makes the file that the window shows. In the background.</param>
/// <param name="log">Any thread.</param>
internal sealed class PictureCache(Action<Raster> write, Action<string> log)
{
    /// <summary>Of a sheet, in pixels. A larger picture gets one of its own.</summary>
    public const int Side = 1024;
    private const int Gap = 2;                                      // the card mixes neighbouring pixels
    private const double Soon = 0.25, Late = 4;                     // seconds

    private readonly Dictionary<object, SheetPart?> _made = [];     // null: could not be made
    private readonly LinkedList<(object Key, Func<Raster> Make)> _waiting = [];
    private bool _running;

    // Only the one thread that works.
    private readonly List<(object Key, Raster Picture, Texels Part)> _open = [];
    private int _x, _y, _row;

    public void Want(IReadOnlyList<(object Key, Func<Raster> Make)> pictures)
    {
        lock (_made)
        {
            for (int i = pictures.Count - 1; i >= 0; i--)
                if (!_made.ContainsKey(pictures[i].Key))
                    _waiting.AddFirst(pictures[i]);
            if (_running || _waiting.Count == 0)
                return;
            _running = true;
        }
        Task.Run(Work);
    }

    /// <summary>False while it is not made yet.</summary>
    /// <param name="part">Where it is, or null if it could not be made.</param>
    public bool TryGet(object key, out SheetPart? part)
    {
        lock (_made)
            return _made.TryGetValue(key, out part);
    }

    /// <summary>What failed is tried again, for example because a file was in use.</summary>
    public void ForgetFailures()
    {
        lock (_made)
            foreach (object key in _made.Where(m => m.Value == null).Select(m => m.Key).ToList())
                _made.Remove(key);
    }

    private void Work()
    {
        // The first ones are shown soon. While there is more to do, each sheet waits longer than the one before, so that slow pictures do not get many almost empty ones.
        double wait = Soon;
        var clock = Stopwatch.StartNew();
        while (true)
        {
            LinkedListNode<(object Key, Func<Raster> Make)>? next;
            lock (_made)
            {
                next = _waiting.First;
                if (next != null)
                    _waiting.Remove(next);
                else if (_open.Count == 0)
                {
                    _running = false;
                    return;
                }
                if (next != null && (_made.ContainsKey(next.Value.Key) || _open.Any(o => o.Key.Equals(next.Value.Key))))
                    continue;
            }
            if (next == null)
            {
                Finish();
                continue;
            }
            object key = next.Value.Key;
            Raster picture;
            try { picture = next.Value.Make(); }
            catch (Exception ex)        // choosing it tells the player why
            {
                log($"Window: no small picture for {key}: {(ex is ContentException ? ex.Message : ex)}");
                lock (_made)
                    _made[key] = null;
                continue;
            }
            if (!Fits(picture))
                Finish();
            _open.Add((key, picture, new(_x, _y, picture.Width, picture.Height)));
            _x += picture.Width + Gap;
            _row = Math.Max(_row, picture.Height + Gap);
            if (clock.Elapsed.TotalSeconds >= wait)
            {
                Finish();
                wait = Math.Min(wait * 2, Late);
                clock.Restart();
            }
        }
    }

    /// <summary>Whether there is room for one more. Goes on to the next row if needed.</summary>
    private bool Fits(Raster picture)
    {
        if (_open.Count == 0)
            return true;
        if (_x + picture.Width > Side)
            (_x, _y, _row) = (0, _y + _row, 0);
        return picture.Width <= Side && _y + picture.Height <= Side;
    }

    /// <summary>Writes the sheet, and its pictures can be shown.</summary>
    private void Finish()
    {
        string? id = null;
        try
        {
            if (_open.Count > 0)
            {
                Raster sheet = Together(_open);
                write(sheet);
                id = sheet.Id;
            }
        }
        catch (Exception ex) { log($"Window: {_open.Count} small picture(s) could not be written: {ex}"); }
        lock (_made)
            foreach (var (key, _, part) in _open)
                _made[key] = id == null ? null : new(id, part);
        _open.Clear();
        (_x, _y, _row) = (0, 0, 0);
    }

    private static Raster Together(List<(object Key, Raster Picture, Texels Part)> pictures)
    {
        if (pictures is [var only])
            return only.Picture;
        int width = pictures.Max(p => p.Part.X + p.Part.Width), height = pictures.Max(p => p.Part.Y + p.Part.Height);
        var pixels = new byte[width * height * 4];
        foreach (var (_, picture, part) in pictures)
            for (int y = 0; y < part.Height; y++)
                picture.Pixels.AsSpan(y * part.Width * 4, part.Width * 4).CopyTo(pixels.AsSpan(((part.Y + y) * width + part.X) * 4));
        return new Raster(width, height, pixels);
    }
}
