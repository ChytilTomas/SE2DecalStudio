using System.Buffers.Binary;
using Microsoft.VisualBasic.FileIO;

namespace SE2DecalStudio.Content;

/// <summary>A picture or a saved decal in the library.</summary>
internal sealed record LibraryPicture(string Path, string Name, DateTime Added, DateTime Changed, long Length)
{
    /// <summary>A text or an icon that can be edited.</summary>
    public bool Editable => Path.EndsWith(SavedDesign.Extension, StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// The pictures the player has used before and the decals they saved: plain PNG, JPG and .decal files in one folder on disk, and
/// the player's folders are its subfolders. So there is no index that could be damaged, and pictures can also be sorted in Windows Explorer.
/// Decals never depend on it: placed ones have their picture in the world's save.
/// Any thread. Methods throw <see cref="ContentException"/> with a reason for the player.
/// </summary>
/// <param name="recycle">Removes a file or folder, for tests. Normally it goes to the Windows recycle bin.</param>
internal sealed class PictureLibrary(string root, Action<string>? recycle = null)
{
    private const int MaxName = 60;
    private static readonly string[] Reserved = ["CON", "PRN", "AUX", "NUL", .. Enumerable.Range(1, 9).SelectMany(i => new[] { $"COM{i}", $"LPT{i}" })];

    private readonly string _root = Path.GetFullPath(root);
    private readonly Lock _lock = new();
    private int _version;

    /// <summary>Goes up with every change made here.</summary>
    public int Version => Volatile.Read(ref _version);

    public IReadOnlyList<string> Folders() => Reading(() => !Directory.Exists(_root) ? []
        : Directory.EnumerateDirectories(_root).Select(d => Path.GetFileName(d)).Order(StringComparer.CurrentCultureIgnoreCase).ToList());

    /// <summary>Newest first.</summary>
    /// <param name="folder">One of <see cref="Folders"/>, or null for those in no folder.</param>
    public IReadOnlyList<LibraryPicture> Pictures(string? folder) => List([folder == null ? _root : FolderPath(folder)]);

    /// <summary>From every folder, newest first.</summary>
    /// <param name="search">Only those with this in their name.</param>
    public IReadOnlyList<LibraryPicture> All(string search = "") => List([_root, .. Folders().Select(FolderPath)])
        .Where(p => p.Name.Contains(search.Trim(), StringComparison.CurrentCultureIgnoreCase)).ToList();

    private IReadOnlyList<LibraryPicture> List(IEnumerable<string> folders) => Reading(() =>
    {
        return folders.Where(Directory.Exists)
            .SelectMany(f => new DirectoryInfo(f).EnumerateFiles())
            .Where(f => f.Extension.Equals(SavedDesign.Extension, StringComparison.OrdinalIgnoreCase) || ImageImport.Extensions.Contains(f.Extension, StringComparer.OrdinalIgnoreCase))
            .Select(f => new LibraryPicture(f.FullName, Path.GetFileNameWithoutExtension(f.Name), f.CreationTimeUtc, f.LastWriteTimeUtc, f.Length))
            .OrderByDescending(p => p.Added).ThenBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    });

    /// <summary>The folder a picture is in, or null for none.</summary>
    public string? FolderOf(string path) =>
        Path.GetDirectoryName(Path.GetFullPath(path)) is { } folder && !folder.Equals(_root, StringComparison.OrdinalIgnoreCase) ? Path.GetFileName(folder) : null;

    /// <summary>Where a picture is after its folder was renamed.</summary>
    public string PathIn(string folder, string path) => Path.Combine(FolderPath(folder), Path.GetFileName(path));

    public bool Contains(string path)
    {
        try { return Path.GetFullPath(path).StartsWith(_root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException) { return false; }
    }

    /// <summary>Keeps a picture unless it is here already, in any folder and under any name.</summary>
    /// <param name="source">Where it came from: gives it its name.</param>
    /// <param name="folder">Where a new picture goes, or null for no folder.</param>
    /// <returns>Where it is in the library.</returns>
    public string Add(string source, byte[] png, string? folder = null) => Add(source, png, folder, [], out _);

    /// <param name="seen">What the pictures of the library show, for adding several: so that each is read only once. It is filled here.</param>
    /// <param name="known">It was here already.</param>
    public string Add(string source, byte[] png, string? folder, Dictionary<string, string?> seen, out bool known)
    {
        known = true;
        if (Contains(source))
            return Path.GetFullPath(source);
        string kept = "", target = folder == null ? _root : FolderPath(folder);
        // Comparing can take long, so not where the window may have to wait for it.
        var own = new Lazy<string?>(() => ShownBy(() => ImageImport.Decode(png, out _)));
        if (All().FirstOrDefault(p => IsSame(p.Path, p.Length, png, own, seen)) is { } same)
            return same.Path;
        known = false;
        Changing("The picture could not be kept in the library.", () =>
        {
            Directory.CreateDirectory(target);
            string part = Path.Combine(_root, $"{Guid.NewGuid():N}.part");
            try
            {
                File.WriteAllBytes(part, png);
                File.Move(part, kept = Free(target, FileName(Path.GetFileNameWithoutExtension(source)), ".png"));
            }
            finally { File.Delete(part); }
        });
        if (own.IsValueCreated)
            seen[kept] = own.Value;
        return kept;
    }

    /// <summary>The same file, or the same picture in another one: an earlier version kept pictures in files of its own making.</summary>
    private static bool IsSame(string path, long length, byte[] png, Lazy<string?> own, Dictionary<string, string?> seen)
    {
        try { return Compare(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }      // still being copied here, for example

        bool Compare()
        {
            if (length == png.Length && File.ReadAllBytes(path).AsSpan().SequenceEqual(png))
                return true;
            if (path.EndsWith(SavedDesign.Extension, StringComparison.OrdinalIgnoreCase) || PngFile.SizeOf(png) is not { } size)
                return false;
            if (!path.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
            {
                if (!ImageImport.CanBe(path, size.Width, size.Height))
                    return false;
            }
            else
            {
                Span<byte> start = stackalloc byte[24];
                using (FileStream file = File.OpenRead(path))
                    if (file.ReadAtLeast(start, start.Length, false) < start.Length)
                        return false;
                if ((BinaryPrimitives.ReadInt32BigEndian(start[16..]), BinaryPrimitives.ReadInt32BigEndian(start[20..])) != size)
                    return false;
            }
            if (!seen.TryGetValue(path, out string? shown))
                seen[path] = shown = ShownBy(() => ImageImport.Load(path, out _));
            return shown != null && shown == own.Value;
        }
    }

    private static string? ShownBy(Func<Raster> read)
    {
        try { return read().Id; }
        catch (ContentException) { return null; }
    }

    /// <summary>Where a folder is on the disk, for the player to open it. It is made if there is none yet.</summary>
    /// <param name="folder">Null, or one that is gone: the library itself.</param>
    public string Place(string? folder)
    {
        string path = folder != null && Folders().Contains(folder) ? FolderPath(folder) : _root;
        Changing("The folder could not be made.", () => Directory.CreateDirectory(path));
        return path;
    }

    /// <summary>Another number whenever something in the library changed, also from outside, such as in Windows Explorer. Reads all folders.</summary>
    public int Look()
    {
        var all = new HashCode();
        foreach (string folder in Folders())
            all.Add(folder);
        foreach (LibraryPicture picture in All())
            all.Add(picture);
        return all.ToHashCode();
    }

    /// <summary>Keeps a text or an icon.</summary>
    /// <param name="replace">The saved decal it was made from: may be replaced, when it still has this name. Or null.</param>
    /// <returns>Where it is in the library.</returns>
    public string Save(SavedDesign design, string name, string? folder, string? replace = null)
    {
        string target = folder == null ? _root : FolderPath(folder), path = Path.Combine(target, Usable(name) + SavedDesign.Extension);
        if (File.Exists(path) && !path.Equals(replace, StringComparison.OrdinalIgnoreCase))
            throw new ContentException("This name is already used.");
        Changing("The decal could not be saved.", () =>
        {
            Directory.CreateDirectory(target);
            string part = Path.Combine(_root, $"{Guid.NewGuid():N}.part");
            try
            {
                File.WriteAllBytes(part, design.ToBytes());
                if (File.Exists(path))
                    Recycle(path);      // the version before can be brought back
                File.Move(part, path);
            }
            finally { File.Delete(part); }
        });
        return path;
    }

    /// <summary>A name that <see cref="Save"/> takes, made from what the decal shows.</summary>
    public string Suggest(string name, string? folder) =>
        Path.GetFileNameWithoutExtension(Free(folder == null ? _root : FolderPath(folder), FileName(name.TrimEnd('…')), SavedDesign.Extension));

    /// <returns>The folder's name as it was made.</returns>
    public string CreateFolder(string name)
    {
        name = Usable(name);
        if (Folders().Contains(name, StringComparer.OrdinalIgnoreCase))
            throw new ContentException("This name is already used.");
        Changing("The folder could not be made.", () => Directory.CreateDirectory(FolderPath(name)));
        return name;
    }

    /// <param name="folder">Null: out of its folder.</param>
    /// <returns>Where the picture is now.</returns>
    public string Move(string path, string? folder)
    {
        Require(path);
        string target = folder == null ? _root : FolderPath(folder), now = path;
        if (string.Equals(Path.GetDirectoryName(Path.GetFullPath(path)), target, StringComparison.OrdinalIgnoreCase))
            return path;
        Changing("The picture could not be moved.", () => File.Move(path, now = Free(target, Path.GetFileNameWithoutExtension(path), Path.GetExtension(path))));
        return now;
    }

    /// <returns>Where the picture is now.</returns>
    public string Rename(string path, string name)
    {
        Require(path);
        name = Usable(name);
        path = Path.GetFullPath(path);
        string now = Path.Combine(Path.GetDirectoryName(path)!, name + Path.GetExtension(path));
        if (now == path)
            return path;
        if (File.Exists(now) && !now.Equals(path, StringComparison.OrdinalIgnoreCase))
            throw new ContentException("This name is already used.");
        Changing("The picture could not be renamed.", () => File.Move(path, now));
        return now;
    }

    /// <returns>The folder's new name.</returns>
    public string RenameFolder(string folder, string name)
    {
        name = Usable(name);
        if (name == folder)
            return name;
        if (!name.Equals(folder, StringComparison.OrdinalIgnoreCase) && Folders().Contains(name, StringComparer.OrdinalIgnoreCase))
            throw new ContentException("This name is already used.");
        Changing("The folder could not be renamed.", () => Directory.Move(FolderPath(folder), FolderPath(name)));
        return name;
    }

    public void Remove(string path)
    {
        Require(path);
        Changing("The picture could not be removed.", () => Recycle(path));
    }

    /// <summary>With everything in it.</summary>
    public void RemoveFolder(string folder) => Changing("The folder could not be removed.", () => Recycle(FolderPath(folder)));

    private void Recycle(string path)
    {
        if (recycle != null)
            recycle(path);
        else if (Directory.Exists(path))
            FileSystem.DeleteDirectory(path, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin);
        else
            FileSystem.DeleteFile(path, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin);
    }

    /// <summary>Never the library itself, nor anything outside of it.</summary>
    private string FolderPath(string folder) => folder.Length > 0 && folder is not ("." or "..") && folder == Path.GetFileName(folder)
        ? Path.Combine(_root, folder) : throw new ContentException("There is no such folder.");

    private void Require(string path)
    {
        if (!Contains(path) || !File.Exists(path))
            throw new ContentException("The picture is not in the library any more.");
    }

    /// <summary>A name the player typed, or the reason why it cannot be used.</summary>
    private static string Usable(string name)
    {
        name = name.Trim();
        return name.Length == 0 ? throw new ContentException("Enter a name.")
            : name.Length > MaxName || name != FileName(name) ? throw new ContentException("This name cannot be used.") : name;
    }

    /// <summary>A name Windows accepts for a file or folder.</summary>
    private static string FileName(string name)
    {
        char[] invalid = Path.GetInvalidFileNameChars();
        name = string.Concat(name.Select(c => invalid.Contains(c) ? '_' : c));
        if (name.Length > MaxName)
            name = name[..(char.IsHighSurrogate(name[MaxName - 1]) ? MaxName - 1 : MaxName)];
        name = name.Trim().TrimEnd('.', ' ');
        return name.Length == 0 ? "Picture" : Reserved.Contains(name.Split('.')[0].TrimEnd(), StringComparer.OrdinalIgnoreCase) ? "_" + name : name;
    }

    private static string Free(string folder, string name, string extension)
    {
        string path = Path.Combine(folder, name + extension);
        for (int i = 2; File.Exists(path); i++)
            path = Path.Combine(folder, $"{name} ({i}){extension}");
        return path;
    }

    private static T Reading<T>(Func<T> read)
    {
        try { return read(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { throw new ContentException("The library cannot be read.", ex); }
    }

    private void Changing(string failed, Action change)
    {
        lock (_lock)
        {
            try { change(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OperationCanceledException) { throw new ContentException(failed, ex); }
            finally { Interlocked.Increment(ref _version); }
        }
    }
}
