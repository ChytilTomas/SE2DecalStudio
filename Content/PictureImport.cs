namespace SE2DecalStudio.Content;

/// <summary>Adds several pictures to the library, one after another in the background. It goes on when the window is closed, and one that cannot be used does not stop the others.</summary>
internal sealed class PictureImport
{
    private readonly List<(string Name, string Reason)> _failed = [];
    private int _done, _added, _known;

    /// <param name="folder">The library folder they go to, or null.</param>
    /// <param name="log">Any thread.</param>
    public PictureImport(PictureLibrary library, IReadOnlyList<string> paths, string? folder, Action<string> log)
    {
        Total = paths.Count;
        // The library shows the newest first: from the last name to the first they stand there in order.
        var order = paths.OrderByDescending(p => Path.GetFileName(p), StringComparer.CurrentCultureIgnoreCase).ToList();
        Work = Task.Run(() =>
        {
            var seen = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
            foreach (string path in order)
            {
                try
                {
                    byte[] png = ImageImport.Read(path).Png;
                    // It may have been renamed or deleted meanwhile: it must not come back.
                    library.Add(path, png, folder != null && library.Folders().Contains(folder) ? folder : null, seen, out bool known);
                    _ = known ? _known++ : _added++;
                }
                catch (Exception ex)
                {
                    _failed.Add((Path.GetFileName(path), ex is ContentException ? ex.Message : "Something went wrong, see the log."));
                    log($"Library: {Path.GetFileName(path)} was not added: {(ex is ContentException { InnerException: null } ? ex.Message : ex)}");
                }
                Interlocked.Increment(ref _done);
            }
            log($"Library: {_added} picture(s) added, {_known} were there already, {_failed.Count} could not be added.");
        });
    }

    public Task Work { get; }
    public bool Running => !Work.IsCompleted;
    public int Total { get; }
    public int Done => Volatile.Read(ref _done);

    /// <summary>For the player, once it is finished.</summary>
    public (string Text, bool Problem) Result()
    {
        string text = _added == 1 ? "1 picture added." : $"{_added} pictures added.";
        if (_known > 0)
            text += $" {_known} already in the library.";
        // First what went wrong: the line may be cut off at its end.
        return _failed.Count == 0 ? (text, false) : ($"{_failed.Count} of {Total} not added: {string.Join(" ", _failed.Select(f => $"{f.Name}: {f.Reason}"))}", true);
    }
}
