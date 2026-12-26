namespace SE2DecalStudio.Content;

/// <summary>
/// Which world a decal file or a recovery copy belongs to. The game has no lasting number for a world: its own id changes when an autosave is
/// continued and saved, and stays the same in a duplicate. So the plugin gives each save folder's world a number of its own and remembers where it came from.
/// </summary>
internal sealed record WorldOrigin
{
    /// <summary>Our own number of the world.</summary>
    public Guid World { get; init; }
    /// <summary>The numbers of the worlds it was copied from, oldest first.</summary>
    public Guid[] Earlier { get; init; } = [];
    /// <summary>The game's id at that time.</summary>
    public Guid Game { get; init; }
    /// <summary>The world's random seed: one for all copies of a world.</summary>
    public int? Seed { get; init; }
    public string Name { get; init; } = "";
    /// <summary>The save's folder. Alone it says nothing: folders are renamed and copied.</summary>
    public string Folder { get; init; } = "";
    /// <summary>When the decals were saved (UTC).</summary>
    public DateTime Saved { get; init; }

    public bool IsIn(string? folder) => folder != null && Folder.Equals(folder, StringComparison.OrdinalIgnoreCase);

    public WorldOrigin Copied(string folder) => this with { World = Guid.NewGuid(), Earlier = [.. Earlier, World], Folder = folder };

    /// <summary>What a world that was just opened is.</summary>
    /// <param name="file">From its decal file; null if there is none, or an old one.</param>
    /// <param name="now">What the game says. Its number is not used.</param>
    /// <param name="alsoIn">Whether that other folder still holds the world with this number: then this one is a copy.</param>
    public static WorldOrigin Enter(WorldOrigin? file, WorldOrigin now, Func<string, Guid, bool> alsoIn)
    {
        if (file == null || file.World == Guid.Empty)
            return now with { World = Guid.NewGuid(), Earlier = [] };
        bool copy = OtherSeed(file, now) || (now.Folder != "" && file.Folder != "" && !file.IsIn(now.Folder) && alsoIn(file.Folder, file.World));
        return copy ? (now with { World = file.World, Earlier = file.Earlier }).Copied(now.Folder) : now with { World = file.World, Earlier = file.Earlier };
    }

    /// <summary>Both are known and differ. A world downloaded from the Workshop gets a new one when it is first opened.</summary>
    public static bool OtherSeed(WorldOrigin a, WorldOrigin b) => a.Seed is { } x && b.Seed is { } y && x != y;

    public WorldRelation To(WorldOrigin other)
    {
        if (World != Guid.Empty && World == other.World)
            return OtherSeed(this, other) ? WorldRelation.Copy : WorldRelation.Same;
        if (Earlier.Append(World).Where(w => w != Guid.Empty).Intersect(other.Earlier.Append(other.World)).Any())
            return WorldRelation.Copy;
        if (OtherSeed(this, other))
            return WorldRelation.Unrelated;
        return (Game != Guid.Empty && Game == other.Game) || (Seed != null && Seed == other.Seed) ? WorldRelation.Copy : WorldRelation.Unrelated;
    }
}

internal enum WorldRelation
{
    Unrelated,
    /// <summary>Both come from one world, so ship numbers mean the same up to the moment they were copied, and something else after it.</summary>
    Copy,
    Same,
}

internal enum LoadAction
{
    /// <summary>The save's own decals.</summary>
    UseOwn,
    /// <summary>There are none.</summary>
    StartEmpty,
    /// <summary>The save has no file, those of the world's main save fit.</summary>
    UseMain,
    /// <summary>There are decals, but it is not sure that they belong here. Nothing is loaded; the player can recover them.</summary>
    Hold,
}

/// <param name="Reason">For the log and the player; null if there is nothing to say.</param>
/// <param name="Offer">Tell the player about "Recover".</param>
internal sealed record LoadDecision(LoadAction Action, string? Reason = null, bool Offer = false)
{
    /// <summary>What is known about a save that was opened.</summary>
    internal sealed record Facts
    {
        public DecalFileState Own { get; init; }
        /// <summary>Its own file has no decals, but was written while that was not clear.</summary>
        public bool OwnUnsettled { get; init; }
        /// <summary>The seed in the save's own file is another one than the world's.</summary>
        public bool OwnFromElsewhere { get; init; }
        /// <summary>When the opened save was made (UTC); null if that is not known.</summary>
        public DateTime? OpenedSaved { get; init; }
        /// <summary>An autosave or a backup was opened, not the main save.</summary>
        public bool IsCopyOfMain { get; init; }
        /// <summary>The decal file of the main save.</summary>
        public DecalFileState Main { get; init; }
        public DateTime MainSaved { get; init; }
        public WorldRelation MainRelation { get; init; }
        /// <summary>The decals in question whose ship is there, and those of them whose blocks are too.</summary>
        public int Checked { get; init; }
        public int Fitting { get; init; }
        /// <summary>Recovery copies of this world.</summary>
        public int Copies { get; init; }
    }

    public static LoadDecision Make(Facts f)
    {
        bool fits = f.Checked == 0 || f.Fitting * 2 >= f.Checked;
        switch (f.Own)
        {
            case DecalFileState.Empty when f.OwnUnsettled:
                return new(LoadAction.StartEmpty, "The decals of this world are still missing.", true);
            case DecalFileState.Empty:
                return new(LoadAction.UseOwn);          // removed on purpose
            case DecalFileState.HasDecals:
                return !f.OwnFromElsewhere || fits ? new(LoadAction.UseOwn) : new(LoadAction.Hold, "The decals in this save are from another world.", true);
            case DecalFileState.Damaged:
                return new(LoadAction.Hold, "The decals of this save are damaged.", true);
            case DecalFileState.OtherVersion:
                return new(LoadAction.Hold, "The decals of this save were made by another version of Decal Studio.");
        }
        DecalFileState main = f.IsCopyOfMain || f.OpenedSaved == null ? f.Main : DecalFileState.Missing;
        switch (main)
        {
            case DecalFileState.Empty:
                return new(LoadAction.StartEmpty);
            case DecalFileState.Damaged or DecalFileState.OtherVersion:
                return new(LoadAction.Hold, "This save has no decals, and those of the main save cannot be read.", true);
            case DecalFileState.HasDecals:
                if (f.MainRelation == WorldRelation.Unrelated)
                    return new(LoadAction.Hold, "This save has no decals, and those of the main save are from another world.", true);
                // The game's time and ours are taken a moment apart.
                if (f.OpenedSaved is { } opened && f.MainSaved > opened.AddSeconds(5))
                    return new(LoadAction.Hold, "This save is older than the decals of the main save.", true);
                if (!fits)
                    return new(LoadAction.Hold, "This save has no decals, and those of the main save do not fit its ships.", true);
                return new(LoadAction.UseMain, "This save has no decals, so those of the main save were used.");
        }
        return f.Copies > 0 ? new(LoadAction.StartEmpty, "This save has no decals, but there are recovery copies.", true) : new(LoadAction.StartEmpty);
    }
}
