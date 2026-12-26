namespace SE2DecalStudio.Content;

/// <summary>
/// Small pictures for the window, made one after another in the background and kept while the game runs. What was asked
/// for last is made first.
/// </summary>
/// <param name="write">Makes the file that the window shows. In the background.</param>
/// <param name="log">Any thread.</param>
internal sealed class PictureCache(Action<Raster> write, Action<string> log)
{
    private readonly Dictionary<object, string?> _made = [];        // null: could not be made
    private readonly LinkedList<(object Key, Func<Raster> Make)> _waiting = [];
    private bool _running;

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
    /// <param name="id">The picture's id, or null if it could not be made.</param>
    public bool TryGet(object key, out string? id)
    {
        lock (_made)
            return _made.TryGetValue(key, out id);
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
        while (true)
        {
            (object Key, Func<Raster> Make) next;
            lock (_made)
            {
                if (_waiting.First is not { } first)
                {
                    _running = false;
                    return;
                }
                next = first.Value;
                _waiting.RemoveFirst();
                if (_made.ContainsKey(next.Key))
                    continue;
            }
            string? id = null;
            try
            {
                Raster picture = next.Make();
                write(picture);
                id = picture.Id;
            }
            catch (Exception ex) { log($"Window: no small picture for {next.Key}: {(ex is ContentException ? ex.Message : ex)}"); }      // choosing it tells the player why
            lock (_made)
                _made[next.Key] = id;
        }
    }
}
