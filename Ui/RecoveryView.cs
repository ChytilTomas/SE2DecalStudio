using SE2DecalStudio.Content;

namespace SE2DecalStudio.Ui;

/// <param name="Fits">For each decal of the entry.</param>
internal sealed record RecoveryItem(RecoveryEntry Entry, FitResult[] Fits)
{
    public int Fitting => Fits.Count(f => f.Fit == DecalFit.Fits);
    public int Here => Fits.Count(f => f.Fit == DecalFit.Here);
    public bool CanRecover => Fits.Any(f => f.CanRecover);
    /// <summary>With those of a blueprint that are left out, because the ship has other blocks there.</summary>
    public int All => Fits.Length + (Entry.Ship != null ? Entry.Lost : 0);

    public string Status =>
        Here == All ? "Already here"
        : Fitting + Here == All ? "All fit"
        : CanRecover ? $"{Fitting + Here} of {All} fit"
        : Here > 0 ? "The others do not fit" : "None fits";

    public string Source => Entry.Source switch
    {
        RecoverySource.MainSave => "This save",
        RecoverySource.GameBackup => "Backup of the game",
        RecoverySource.Autosave => "Autosave",
        RecoverySource.OtherSave => "Another save",
        RecoverySource.Blueprint => "Blueprint",
        RecoverySource.Workshop => "Workshop blueprint",
        _ => Entry.Reason switch
        {
            RecoveryReason.BeforeReplacing => "Copy before saving over it",
            RecoveryReason.BeforeRecovery => "Copy before recovering",
            RecoveryReason.BeforeLoss => "Copy before blocks went missing",
            _ => "Recovery copy",
        },
    } + (Entry is { Source: RecoverySource.Copy, Relation: WorldRelation.Copy } ? ", another save" : "")
      + (Entry is { Ship: null, Lost: > 0 } ? $", {Entry.Lost} damaged" : "");

    /// <summary>The world and where its decals were found, or the ship that those of a blueprint are for.</summary>
    public string Where => Target == null ? $"{Entry.WorldName} · {Source}" : $"{Source} · for {Target}";

    /// <summary>Which ship those of a blueprint are for. Its name is not enough: all ships placed from a blueprint have the same one. Null for a state of the world.</summary>
    public string? Target
    {
        get
        {
            if (Entry.Ship is not { } ship)
                return null;
            string name = ship.Name == "" ? "" : $"\"{ship.Name}\"";
            return ship.Away is { } metres ? $"{(name == "" ? "a ship" : name)}, {metres:0} m away" : $"the aimed ship {name}".TrimEnd();
        }
    }

    /// <summary>The same decals, of which the same can come back.</summary>
    public bool IsLike(RecoveryItem other) => IsSame(other) && Fits.Select(f => f.Fit).SequenceEqual(other.Fits.Select(f => f.Fit));

    /// <summary>The same decals for the same ship: when it is looked for again, they are found anew.</summary>
    public bool IsSame(RecoveryItem other) => Entry.ContentId == other.Entry.ContentId && Entry.Ship?.Number == other.Entry.Ship?.Number;

    public static string Reason(DecalFit fit) => fit switch
    {
        DecalFit.Fits => "Fits",
        DecalFit.Here => "Already here",
        DecalFit.Partly => "Some blocks changed",
        DecalFit.BlocksGone => "Blocks are gone",
        DecalFit.ShipGone => "Ship is not here",
        DecalFit.OtherShip => "Another ship now",
        _ => "Cannot be checked",
    };
}

/// <summary>What "Recover" shows. Never changed once made.</summary>
internal sealed record RecoveryView
{
    /// <summary>First those of blueprints, for the ship that the player aims at and then for the nearest ones. Then those of this world, the newest first.</summary>
    public IReadOnlyList<RecoveryItem> Entries { get; init; } = [];
    /// <summary>Searching, or recovering.</summary>
    public bool Busy { get; init; }
    /// <summary>Those of blueprints are still to come.</summary>
    public bool Comparing { get; init; }
    /// <summary>Decals in the world now.</summary>
    public int Here { get; init; }
    public string? Result { get; init; }
    /// <summary>There is something to press in it: a decal that can come back, or a state to which the others can be reduced.</summary>
    public bool HasUse => Failed || Entries.Any(e => e.CanRecover || (e.Entry.Ship == null && e.Here > 0 && Here > e.Here));
    public bool Failed { get; init; }
}
