namespace SE2DecalStudio.Content;

internal enum RecoverySource { Copy, MainSave, GameBackup, Autosave, OtherSave, Blueprint, Workshop }

/// <summary>Decals that can be recovered.</summary>
/// <param name="WorldName">Or the blueprint's title.</param>
/// <param name="Time">When they were saved (UTC).</param>
/// <param name="Reason">Of a recovery copy.</param>
/// <param name="Lost">Decals in it that cannot be used, or that do not fit the ship.</param>
internal sealed record RecoveryEntry(string WorldName, DateTime Time, SavedWorld World, RecoverySource Source, WorldRelation Relation, RecoveryReason Reason = RecoveryReason.Saved, int Lost = 0)
{
    public string ContentId { get; } = World.ContentId();
    /// <summary>Only for the decals of a blueprint: the ship in the world that they are for. They have its number already.</summary>
    public BareShip? Ship { get; init; }
    /// <summary>And how many more the blueprint has on its other parts.</summary>
    public int Elsewhere { get; init; }
    /// <summary>Which of these are cut already, because blocks under them are others than in the blueprint.</summary>
    public IReadOnlySet<int> Cut { get; init; } = new HashSet<int>();
}

/// <summary>Looks for decals of a world in the game's saves and in the recovery copies. Only reads. Slow: never on the game's threads.</summary>
internal static class SaveScan
{
    public const string FileName = "decalstudio.vrb";

    /// <summary>A world that was started from one of the game's scenarios has no folder of its own before it is saved: the game says "$Content:..." then.</summary>
    public static bool IsFolder(string name) => name != "" && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0;

    public static string MainFile(string saves, string folder) => Path.Combine(saves, folder, FileName);

    /// <summary>For a file that lies in the world's own folder: there an old one that does not say where it is from belongs to it.</summary>
    public static WorldRelation InOwnFolder(WorldOrigin? file, WorldOrigin world) => file != null && WorldOrigin.OtherSeed(file, world) ? WorldRelation.Unrelated : WorldRelation.Same;

    /// <summary>When the decals in it were saved. Old files do not say; then the date of the file, which the game keeps when it copies one.</summary>
    public static DateTime SavedAt(SavedWorld? world, string path) => world?.Origin is { Saved.Year: > 2000 } origin ? origin.Saved : File.GetLastWriteTimeUtc(path);

    /// <summary>Everything with decals that comes from this world, newest first, equal ones once. Never throws.</summary>
    /// <param name="saves">The folder of all saves, or null if it is not known.</param>
    public static List<RecoveryEntry> Find(string? saves, WorldOrigin world, RecoveryStore copies, Action<string> log)
    {
        var found = new List<RecoveryEntry>();
        void Try(string what, Action action)
        {
            try { action(); }
            catch (Exception ex) { log($"Recovery: {what} cannot be used: {(ex is ContentException ? ex.Message : ex)}"); }
        }
        void Add(string path, string name, RecoverySource source, bool own) => Try(path, () =>
        {
            if (DecalFile.Examine(DecalFile.Load(path)) is not { State: DecalFileState.HasDecals, World: { } decals } file)
                return;
            WorldRelation relation = own ? InOwnFolder(decals.Origin, world) : decals.Origin?.To(world) ?? WorldRelation.Unrelated;
            if (relation != WorldRelation.Unrelated)
                found.Add(new(name, SavedAt(decals, path), decals, source, relation, Lost: file.Skipped));
        });

        Try("the list of recovery copies", () =>
        {
            foreach (RecoveryHeader copy in copies.List())
                if (copy.Origin.To(world) is var relation and not WorldRelation.Unrelated)
                    Try(copy.Path, () => found.Add(new(copy.Origin.Name, copy.Origin.Saved.Year > 2000 ? copy.Origin.Saved : copy.Taken, copies.Open(copy, out int lost), RecoverySource.Copy, relation, copy.Reason, lost)));
        });
        if (saves != null)
            Try("the folder of the saves", () =>
            {
                foreach (string folder in Directory.GetDirectories(saves))
                {
                    string name = Path.GetFileName(folder);
                    bool own = world.IsIn(name);
                    Add(Path.Combine(folder, FileName), own ? world.Name : name, own ? RecoverySource.MainSave : RecoverySource.OtherSave, own);
                    if (own)
                        foreach (var (sub, source) in new[] { (".backups", RecoverySource.GameBackup), (".autosaves", RecoverySource.Autosave) })
                            if (Directory.Exists(Path.Combine(folder, sub)))
                                foreach (string copy in Directory.GetDirectories(Path.Combine(folder, sub)))
                                    Add(Path.Combine(copy, FileName), world.Name, source, true);
                }
            });
        // Of equal ones the first: our own copies say most about themselves. One without a usable decal is of no use.
        return found.Where(e => e.World.Decals.Count > 0).DistinctBy(e => e.ContentId).OrderByDescending(e => e.Time).ToList();
    }
}
