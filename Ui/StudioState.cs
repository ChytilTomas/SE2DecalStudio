using SE2DecalStudio.Content;

namespace SE2DecalStudio.Ui;

internal enum StudioTab { Text, Icon, Library }

/// <summary>What the player chose, kept between openings of the window.</summary>
internal sealed class StudioState(Action<Raster> write, Action<string> log)
{
    public StudioTab Tab;
    public TextSpec Text = new() { Text = "TEXT" };
    public IconSpec Icon = new();
    /// <summary>The saved decal that the text or the icon was opened from for editing.</summary>
    public string? TextFile, IconFile;
    /// <summary>The chosen picture or saved decal in the library.</summary>
    public string? Picture;
    /// <summary>What it shows; its file may be gone by now.</summary>
    public DecalContent? PictureContent;
    /// <summary>The last picture whose place in the library was looked up.</summary>
    public PreparedContent? Imported;
    /// <summary>The library folder that is open, or null.</summary>
    public string? Folder;
    /// <summary>Pictures that are being added, or were and the player was not told yet.</summary>
    public PictureImport? Adding;
    public bool KeepShape = true;
    public readonly PictureCache Pictures = new(write, log);

    /// <summary>Adds pictures to the open folder of the library.</summary>
    public void Add(PictureLibrary library, IReadOnlyList<string> paths) => Adding = new PictureImport(library, paths, Folder, log);

    /// <summary>The text or icon being edited was changed outside the window. One from the library is not being edited.</summary>
    public void Changed(ContentRequest request)
    {
        if (request.FromLibrary)
            return;
        Text = request.Text ?? Text;
        Icon = request.Icon ?? Icon;
    }

    /// <summary>A placed decal was copied or is being changed: the window opens with it. It is no decal of the library, so saving it makes a new one.</summary>
    public void PickedUp(ContentRequest request)
    {
        if (request.Text is { } text)
            (Tab, Text, TextFile) = (StudioTab.Text, text, null);
        else if (request.Icon is { } icon)
            (Tab, Icon, IconFile) = (StudioTab.Icon, icon, null);
        else
            (Tab, Picture, PictureContent) = (StudioTab.Library, null, request.Existing);
    }

    /// <summary>For closing without using what was changed.</summary>
    /// <returns>Brings back what is chosen now. What was saved in the library stays there.</returns>
    public Action Remember()
    {
        var (tab, text, icon, content, imported) = (Tab, Text, Icon, PictureContent, Imported);
        string?[] files = [TextFile, IconFile, Picture];
        _remembered.RemoveAll(r => !r.TryGetTarget(out _));
        _remembered.Add(new(files));
        return () => (Tab, Text, Icon, PictureContent, Imported, TextFile, IconFile, Picture) = (tab, text, icon, content, imported, files[0], files[1], files[2]);
    }

    // These files can be renamed and deleted meanwhile. Several: what was in hand before a placed decal is edited, and before the window was opened for that.
    private readonly List<WeakReference<string?[]>> _remembered = [];

    private void Remembered(Func<string, string?> now)
    {
        foreach (WeakReference<string?[]> reference in _remembered)
            if (reference.TryGetTarget(out string?[]? files))
                for (int i = 0; i < files.Length; i++)
                    files[i] = files[i] is { } file ? now(file) : null;
    }

    /// <summary>For files that are deleted: one made later under the same name is not the same decal.</summary>
    public void Forget(Func<string, bool> deleted)
    {
        TextFile = TextFile is { } a && deleted(a) ? null : TextFile;
        IconFile = IconFile is { } b && deleted(b) ? null : IconFile;
        Remembered(f => deleted(f) ? null : f);
    }

    /// <summary>Follows files that got a new place or name.</summary>
    /// <param name="now">Gives a file's new path, or the same one.</param>
    public void Moved(Func<string, string> now)
    {
        Picture = Picture is { } a ? now(a) : null;
        TextFile = TextFile is { } b ? now(b) : null;
        IconFile = IconFile is { } c ? now(c) : null;
        Remembered(now);
    }
}
