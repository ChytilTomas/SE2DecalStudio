using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace SE2DecalStudio.Content;

/// <summary>Why a recovery copy was made.</summary>
internal enum RecoveryReason
{
    /// <summary>The world was saved or opened with these decals.</summary>
    Saved,
    /// <summary>They were in the save, but this session did not know them, and a save was about to replace them.</summary>
    BeforeReplacing,
    /// <summary>The player recovered others.</summary>
    BeforeRecovery,
    /// <summary>Blocks under them were missing after loading.</summary>
    BeforeLoss,
}

/// <param name="Copies">For each world.</param>
/// <param name="Bytes">For all together.</param>
internal sealed record RecoveryLimits(int Copies = 10, long Bytes = 500L << 20);

/// <summary>What a recovery copy says about itself.</summary>
internal sealed record RecoveryHeader
{
    internal sealed record Picture(string Id, int Length, string Sha256);

    public WorldOrigin Origin { get; init; } = new();
    /// <summary>When the copy was made (UTC). When the decals were saved is in Origin.</summary>
    public DateTime Taken { get; init; }
    public RecoveryReason Reason { get; init; }
    public int Decals { get; init; }
    public string Content { get; init; } = "";
    public Picture[] Pictures { get; init; } = [];

    [System.Text.Json.Serialization.JsonIgnore]
    public string Path { get; init; } = "";
    [System.Text.Json.Serialization.JsonIgnore]
    public long Length { get; init; }
}

/// <summary>
/// Copies of the decals of all worlds, outside the game's saves, so that nothing the game does to its saves and backups can take the last one.
/// A folder for each world with one file for each copy: "SE2DECAL-RECOVERY", format and checksum in the first line, <see cref="RecoveryHeader"/> in the second,
/// the decals in the third. Pictures are beside them, each once for all copies and worlds. A copy always has decals: there is nothing to recover from none.
/// Any thread; several games at once.
/// </summary>
internal sealed class RecoveryStore(string root, Func<RecoveryLimits> limits, Action<string> log)
{
    public const int Format = 1;
    private const string Magic = "SE2DECAL-RECOVERY", Extension = ".decals", PictureFolder = "Pictures";

    private sealed record Body(IReadOnlyList<SavedDecal> Decals, IReadOnlyDictionary<int, double[]> Grids, IReadOnlyDictionary<int, SavedShip> Ships);

    public string Root => root;

    /// <summary>Makes a copy, unless the newest one of this world is the same. Throws if it could not be made.</summary>
    /// <returns>False if there already was one.</returns>
    public bool Keep(SavedWorld world, WorldOrigin origin, RecoveryReason reason)
    {
        if (world.Decals.Count == 0)
            return false;
        if (origin.World == Guid.Empty)
            throw new ArgumentException("a world without a number");
        using FileStream only = Lock();
        string folder = System.IO.Path.Combine(root, origin.World.ToString("N")), content = world.ContentId();
        List<RecoveryHeader> own = ListFolder(folder, out _);
        List<RecoveryHeader> same = own.Where(h => h.Content == content && IsWhole(h)).ToList();
        if (same.Count > 0 && ReferenceEquals(same[0], own[0]) && (reason == RecoveryReason.Saved || same[0].Reason != RecoveryReason.Saved))
            return false;

        string pictures = System.IO.Path.Combine(root, PictureFolder);
        Directory.CreateDirectory(folder);
        Directory.CreateDirectory(pictures);
        var listed = new List<RecoveryHeader.Picture>();
        foreach (string id in world.Decals.Select(d => d.Asset).Distinct())
        {
            if (!world.Pictures.TryGetValue(id, out byte[]? png))
                throw new ContentException($"picture {id} is missing");
            string sum = Sum(png);
            string path = PicturePath(id, sum);
            if (!IsPicture(path, png.Length, sum))
                WriteWhole(path, png);
            listed.Add(new(id, png.Length, sum));
        }
        DateTime taken = DateTime.UtcNow;
        if (own.Count > 0 && taken <= own[0].Taken)
            taken = own[0].Taken.AddMilliseconds(1);      // the clock was set back: the order stays
        var header = new RecoveryHeader { Origin = origin, Taken = taken, Reason = reason, Decals = world.Decals.Count, Content = content, Pictures = [.. listed] };
        byte[] rest = [.. JsonSerializer.SerializeToUtf8Bytes(header, WorldFile.Json), (byte)'\n', .. JsonSerializer.SerializeToUtf8Bytes(new Body(world.Decals, world.Grids, world.Ships), WorldFile.Json)];
        string file = System.IO.Path.Combine(folder, taken.ToString("yyyyMMdd-HHmmss-fffffff") + Extension);
        WriteWhole(file, [.. Encoding.ASCII.GetBytes($"{Magic} {Format} {Sum(rest)}\n"), .. rest]);
        Read(file);         // throws if it is not as it should be
        foreach (RecoveryHeader older in same)
            Delete(older.Path);
        try { Tidy(); }
        catch (Exception ex) { log($"Recovery: could not tidy up: {ex.Message}"); }       // the copy itself is made
        return true;
    }

    /// <summary>All copies of all worlds, newest first. Files that cannot be read are left out and stay on the disk.</summary>
    public IReadOnlyList<RecoveryHeader> List() => ListAll(out _);

    private List<RecoveryHeader> ListAll(out bool all)
    {
        var found = new List<RecoveryHeader>();
        all = true;
        if (!Directory.Exists(root))
            return found;
        foreach (string folder in Directory.GetDirectories(root).Where(d => System.IO.Path.GetFileName(d) != PictureFolder))
        {
            found.AddRange(ListFolder(folder, out bool whole));
            all &= whole;
        }
        return found.OrderByDescending(h => h.Taken).ToList();
    }

    private List<RecoveryHeader> ListFolder(string folder, out bool all)
    {
        var found = new List<RecoveryHeader>();
        all = true;
        if (!Directory.Exists(folder))
            return found;
        foreach (string path in Directory.GetFiles(folder, "*" + Extension))
            try
            {
                using var input = new StreamReader(path, Encoding.UTF8);
                CheckFirstLine(input.ReadLine());
                found.Add(ReadHeader(input.ReadLine()) with { Path = path, Length = new FileInfo(path).Length });
            }
            catch (Exception ex)
            {
                all = false;
                log($"Recovery: {path} cannot be read: {ex.Message}");
            }
        return found.OrderByDescending(h => h.Taken).ToList();
    }

    /// <summary>The decals of a copy. Throws if the copy is damaged. Decals whose picture is, are left out.</summary>
    public SavedWorld Open(RecoveryHeader copy, out int lost)
    {
        (RecoveryHeader header, Body body) = Read(copy.Path);
        var pictures = new Dictionary<string, byte[]>();
        foreach (RecoveryHeader.Picture picture in header.Pictures)
            if (DecalFile.Load(PicturePath(picture.Id, picture.Sha256)) is { } png && png.Length == picture.Length && Sum(png) == picture.Sha256)
                pictures[picture.Id] = png;
            else
                log($"Recovery: picture {picture.Id} of {copy.Path} is damaged or missing");
        List<SavedDecal> decals = body.Decals.Where(d => d is { IsUsable: true } && pictures.ContainsKey(d.Asset)).ToList();
        lost = body.Decals.Count - decals.Count;
        return new SavedWorld(decals, body.Grids, pictures) { Ships = body.Ships, Origin = header.Origin };
    }

    private (RecoveryHeader Header, Body Body) Read(string path)
    {
        byte[] file = File.ReadAllBytes(path);
        int first = Array.IndexOf(file, (byte)'\n'), second = first < 0 ? -1 : Array.IndexOf(file, (byte)'\n', first + 1);
        if (second < 0)
            throw new ContentException("the recovery copy is cut off");
        string sum = CheckFirstLine(Encoding.ASCII.GetString(file, 0, first));
        if (Sum(file.AsSpan(first + 1)) != sum)
            throw new ContentException("the recovery copy is damaged");
        RecoveryHeader header = ReadHeader(Encoding.UTF8.GetString(file, first + 1, second - first - 1));
        Body? body = JsonSerializer.Deserialize<Body>(file.AsSpan(second + 1), WorldFile.Json);
        return body is { Decals: not null, Grids: not null, Ships: not null } ? (header, body) : throw new ContentException("the recovery copy is damaged");
    }

    /// <returns>The checksum.</returns>
    private static string CheckFirstLine(string? line)
    {
        string[] words = (line ?? "").Split(' ');
        if (words.Length != 3 || words[0] != Magic)
            throw new ContentException("not a recovery copy");
        return words[1] == Format.ToString() ? words[2] : throw new ContentException($"made by another version of the plugin (format {words[1]})");
    }

    private static RecoveryHeader ReadHeader(string? line) =>
        JsonSerializer.Deserialize<RecoveryHeader>(line ?? "", WorldFile.Json) is { Origin: { Earlier: not null, Name: not null, Folder: not null }, Content: not null, Pictures: not null } header
            && header.Pictures.All(p => p is { Id: not null, Sha256: not null })
            ? header : throw new ContentException("the recovery copy is damaged");

    /// <summary>Whether it can still be used, so that no second one is needed.</summary>
    private bool IsWhole(RecoveryHeader copy)
    {
        try
        {
            Open(copy, out int lost);
            return lost == 0;
        }
        catch (Exception) { return false; }
    }

    /// <summary>Deletes what is over the limits. Every world keeps its newest copy, whatever the limits are.</summary>
    private void Tidy()
    {
        (int copies, long bytes) = limits();
        copies = Math.Max(1, copies);
        List<RecoveryHeader> all = ListAll(out bool readable);
        foreach (var world in all.GroupBy(h => System.IO.Path.GetDirectoryName(h.Path)).ToList())
            foreach (RecoveryHeader old in OverLimit(world.ToList(), copies))
            {
                Delete(old.Path);
                all.Remove(old);
            }
        long total = 0;
        while ((total = all.Sum(h => h.Length) + all.SelectMany(h => h.Pictures).DistinctBy(p => p.Sha256).Sum(p => (long)p.Length)) > bytes)
        {
            RecoveryHeader? oldest = all.GroupBy(h => System.IO.Path.GetDirectoryName(h.Path)).Where(w => w.Count() > 1).Select(w => w.Last()).MinBy(h => h.Taken);
            if (oldest == null)
            {
                log($"Recovery: {total >> 20} MB are in use, more than the limit, but every world has only one copy left.");
                break;
            }
            Delete(oldest.Path);
            all.Remove(oldest);
        }
        foreach (string left in Directory.GetFiles(root, "*.tmp", SearchOption.AllDirectories).Where(f => File.GetLastWriteTimeUtc(f) < DateTime.UtcNow.AddDays(-1)))
            Delete(left);
        if (!readable)
            return;         // it is not known which pictures the unreadable ones need
        HashSet<string> used = all.SelectMany(h => h.Pictures).Select(p => PicturePath(p.Id, p.Sha256)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (string picture in Directory.GetFiles(System.IO.Path.Combine(root, PictureFolder), "*.png").Where(p => !used.Contains(p)))
            Delete(picture);
    }

    /// <summary>The oldest ones, but the last one made for each kind of safety stays as long as there is room.</summary>
    /// <param name="world">Newest first.</param>
    private static IEnumerable<RecoveryHeader> OverLimit(List<RecoveryHeader> world, int copies)
    {
        if (world.Count <= copies)
            return [];
        // First the newest, then those for safety, then what else there is room for.
        IEnumerable<RecoveryHeader> safe = world.Where(h => h.Reason != RecoveryReason.Saved).DistinctBy(h => h.Reason);
        return world.Except(world.Take(1).Concat(safe).Concat(world).Distinct().Take(Math.Max(1, copies))).ToList();
    }

    /// <summary>With the checksum of the file, because equal pictures can be packed in different ways.</summary>
    private string PicturePath(string id, string sum) =>
        id.Length > 0 && sum.Length == 64 && (id + sum).All(char.IsAsciiLetterOrDigit) ? System.IO.Path.Combine(root, PictureFolder, $"{id}-{sum[..16]}.png") : throw new ContentException("a picture has an impossible name");

    private static bool IsPicture(string path, int length, string sum) =>
        File.Exists(path) && new FileInfo(path).Length == length && DecalFile.Load(path) is { } png && Sum(png) == sum;

    private static string Sum(ReadOnlySpan<byte> bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    /// <summary>All of it or nothing, also when the power fails.</summary>
    private static void WriteWhole(string path, byte[] bytes)
    {
        string temp = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write))
            {
                output.Write(bytes);
                output.Flush(true);
            }
            File.Move(temp, path, true);
        }
        catch
        {
            Delete(temp);
            throw;
        }
    }

    private static void Delete(string path)
    {
        try { File.Delete(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }       // the next time
    }

    /// <summary>One at a time, also with a second game.</summary>
    private FileStream Lock()
    {
        Directory.CreateDirectory(root);
        for (int i = 0; ; i++)
            try { return new FileStream(System.IO.Path.Combine(root, ".lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException) when (i < 100) { Thread.Sleep(30); }
    }
}
