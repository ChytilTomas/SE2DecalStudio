using System.Text.Json;

namespace SE2DecalStudio.Content;

/// <summary>A blueprint that was saved with decals.</summary>
/// <param name="Title">As the game shows it. Its folder can have another name.</param>
/// <param name="File">Its decal file.</param>
/// <param name="Time">When that was written (UTC).</param>
/// <param name="Ships">The main one and those with decals, as they were then: only what they are recognised by.</param>
/// <param name="Content">The same in two blueprints that have the same decals on the same blocks.</param>
internal sealed record DecoratedBlueprint(string Title, string File, DateTime Time, RecoverySource Source, IReadOnlyList<SavedShip> Ships, string Content);

/// <summary>A ship without decals that those of a blueprint would fit.</summary>
/// <param name="At">Where it is, in metres.</param>
/// <param name="Suggested">The plugin has found it, so the player can dismiss that. Otherwise the player aimed at it.</param>
/// <param name="Away">How far from the player, in metres. Null for the one aimed at.</param>
internal sealed record BareShip(int Number, string Name, double[] At, string Fingerprint, bool Suggested, double? Away);

/// <summary>
/// Looks for blueprints whose decals would fit a ship. That a ship is built the same does not prove that it was made from the blueprint: what is found here is
/// only ever offered to the player. The rules are those of loading a blueprint, see <see cref="BlueprintDecals"/>. Only reads. Slow: never on the game's threads.
/// </summary>
/// <param name="folders">Where blueprints are, each in a folder of its own.</param>
internal sealed class BlueprintScan(Func<IEnumerable<(string Folder, RecoverySource Source)>> folders, Action<string> log)
{
    /// <summary>For one ship.</summary>
    private const int MostBlueprints = 8;
    private const int MaxInfo = 4 << 20;
    private const int LongestName = 100;

    private sealed record Known(long Length, DateTime Written, IReadOnlyList<SavedShip> Ships, string Content);

    /// <summary>Files that were read already, by their path: they can be large, and there can be many. Locked.</summary>
    private readonly Dictionary<string, Known> _known = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>All blueprints with decals. Never throws.</summary>
    public List<DecoratedBlueprint> Find()
    {
        var found = new List<DecoratedBlueprint>();
        lock (_known)
            Try("the folders of the blueprints", () =>
            {
                foreach (var (folder, source) in folders())
                    if (Directory.Exists(folder))
                        Try(folder, () =>
                        {
                            foreach (string blueprint in Directory.GetDirectories(folder))
                                Try(blueprint, () =>
                                {
                                    var file = new FileInfo(Path.Combine(blueprint, SaveScan.FileName));
                                    if (file.Exists && Look(file) is { Ships.Count: > 0 } known)
                                        found.Add(new(TitleOf(blueprint), file.FullName, known.Written, source, known.Ships, known.Content));
                                });
                        });
            });
        return found;
    }

    private Known Look(FileInfo file)
    {
        if (_known.TryGetValue(file.FullName, out Known? known) && known.Length == file.Length && known.Written == file.LastWriteTimeUtc)
            return known;
        (IReadOnlyList<SavedShip> Ships, string Content) read = ([], "");
        try { read = BlueprintDecals.ShipsOf(Read(file.FullName)); }
        catch (ContentException ex) { log($"Blueprint: the decals in {file.FullName} cannot be used: {ex.Message}"); }     // said once, until the file changes
        return _known[file.FullName] = new(file.Length, file.LastWriteTimeUtc, read.Ships, read.Content);
    }

    private static byte[] Read(string path)
    {
        using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return BlueprintDecals.ReadAll(input) ?? throw new ContentException("there is more in it than is allowed");
    }

    /// <summary>Names of blueprints and ships can come from anybody: one line, and not too long.</summary>
    internal static string Tidy(string? name, int longest = LongestName)
    {
        string plain = string.Concat((name ?? "").Where(c => !char.IsControl(c))).Trim();
        return plain.Length <= longest ? plain : plain[..(longest - (char.IsHighSurrogate(plain[longest - 2]) ? 2 : 1))] + "…";
    }

    /// <summary>What the player calls the blueprint.</summary>
    internal static string TitleOf(string folder)
    {
        string name = Tidy(Path.GetFileName(folder));
        try
        {
            var info = new FileInfo(Path.Combine(folder, ".container-info"));
            if (!info.Exists || info.Length > MaxInfo)
                return name;
            using var input = new FileStream(info.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using JsonDocument json = JsonDocument.Parse(input);
            return Text(json.RootElement, "$Value", "Meta", "BaseMetadata", "Title") ?? Text(json.RootElement, "$Value", "Meta", "UserInfo", "DisplayName", "RawText") ?? name;
        }
        catch (Exception) { return name; }          // written by another version, or just now

        static string? Text(JsonElement at, params string[] path)
        {
            foreach (string step in path)
                if (at.ValueKind != JsonValueKind.Object || !at.TryGetProperty(step, out at))
                    return null;
            return at.ValueKind == JsonValueKind.String && Tidy(at.GetString()) is { Length: > 0 } plain ? plain : null;
        }
    }

    /// <summary>
    /// The decals of blueprints for each of these ships, the most likely ones first. Every file is read again and checked as if its blueprint was placed: what does
    /// not fit is left out, and what lies on changed blocks is cut there. Never throws.
    /// </summary>
    public List<RecoveryEntry> Match(IEnumerable<(BareShip Ship, ShipPlan Plan)> ships, IReadOnlyList<DecoratedBlueprint> blueprints)
    {
        var found = new List<RecoveryEntry>();
        var opened = new Dictionary<(string File, string Ship), BlueprintDecals.Opened?>();      // a ship can be there many times
        foreach (var (ship, plan) in ships)
        {
            var own = new List<RecoveryEntry>();
            var looked = new HashSet<string>();         // there can be many versions of a blueprint with the same decals
            foreach (var (blueprint, _) in blueprints.Select(b => (Blueprint: b, Like: b.Ships.Max(s => BlueprintDecals.Likeness(plan, s)))).Where(b => b.Like > 0)
                         .OrderByDescending(b => b.Like == 1).ThenByDescending(b => b.Blueprint.Title == ship.Name).ThenByDescending(b => b.Like).ThenByDescending(b => b.Blueprint.Time))
            {
                if (own.Count == MostBlueprints)
                    break;
                if (looked.Contains(blueprint.Content))
                    continue;
                if (!opened.TryGetValue((blueprint.File, plan.Fingerprint), out BlueprintDecals.Opened? decals))
                {
                    Try(blueprint.File, () => decals = BlueprintDecals.Open(Read(blueprint.File), [new(new(plan), [0, 0, 0])]));
                    opened.Add((blueprint.File, plan.Fingerprint), decals);
                }
                if (decals?.Ships[0] is not { Decals.Count: > 0 } on)
                    continue;
                var entry = new RecoveryEntry(blueprint.Title, blueprint.Time, new SavedWorld(on.For(ship.Number), new Dictionary<int, double[]> { [ship.Number] = ship.At }, on.Pictures)
                {
                    Ships = new Dictionary<int, SavedShip> { [ship.Number] = new() { Name = ship.Name, BlockCount = plan.BlockCount } },
                }, blueprint.Source, WorldRelation.Same, Lost: decals.LeftOut)
                {
                    Ship = ship, Elsewhere = decals.Elsewhere, Cut = Enumerable.Range(0, on.Decals.Count).Where(i => decals.Cut.Contains(on.Decals[i].Mark)).ToHashSet(),
                };
                looked.Add(blueprint.Content);
                if (own.All(e => e.ContentId != entry.ContentId))
                    own.Add(entry);         // the same decals only once, whatever the blueprint is called
            }
            found.AddRange(own);
        }
        return found;
    }

    /// <summary>
    /// Which decals of a blueprint can come onto the ship now. Null if none can, or if the ship has others: it has got decals in some other way, and these may
    /// be the same ones, moved.
    /// </summary>
    /// <param name="here">All decals of the world.</param>
    public static FitResult[]? Judge(RecoveryEntry entry, IEnumerable<SavedDecal> here)
    {
        if (entry.Ship is not { } ship)
            return null;
        SavedDecal[] on = here.Where(d => d.Grid == ship.Number).ToArray();
        FitResult[] fits = entry.World.Decals.Select((d, i) =>
            new FitResult(on.Any(h => ShipCheck.IsSame(h, d)) ? DecalFit.Here : entry.Cut.Contains(i) ? DecalFit.Partly : DecalFit.Fits, [], ship.At)).ToArray();
        return on.All(h => entry.World.Decals.Any(d => ShipCheck.IsSame(h, d))) && fits.Any(f => f.CanRecover) ? fits : null;
    }

    private void Try(string what, Action action)
    {
        try { action(); }
        catch (Exception ex) { log($"Blueprint: {what} cannot be used: {(ex is ContentException or IOException or UnauthorizedAccessException ? ex.Message : ex)}"); }
    }
}
