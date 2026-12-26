using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace SE2DecalStudio.Content;

/// <summary>The decals of one ship while it is copied, held by the player or kept in a blueprint. Never changed once made.</summary>
/// <param name="Decals">Oldest first, as in a world.</param>
/// <param name="Pictures">The PNG of each picture they show, by its id.</param>
internal sealed record ShipDecals(IReadOnlyList<SavedDecal> Decals, IReadOnlyDictionary<string, byte[]> Pictures)
{
    /// <summary>It is known that the ship has none. That is not the same as not knowing it.</summary>
    public static readonly ShipDecals None = new([], new Dictionary<string, byte[]>());

    public static ShipDecals Of(IEnumerable<SavedDecal> decals, IReadOnlyDictionary<string, byte[]> pictures)
    {
        List<SavedDecal> known = decals.Where(d => pictures.ContainsKey(d.Asset)).ToList();
        return known.Count == 0 ? None : new(known, known.Select(d => d.Asset).Distinct().ToDictionary(a => a, a => pictures[a]));
    }

    /// <summary>Not for a copy: the ship had this number, went, and comes back with the game's own undo, and with it the very same decals.</summary>
    public int? Was { get; init; }

    /// <summary>That many more were too many for one placement.</summary>
    public int LeftOut { get; init; }

    /// <summary>For a new ship: decals of its own that look the same. What is done to them is not done to any others.</summary>
    public List<SavedDecal> For(int grid) => Decals.Select(d => (Was != null ? d : d.Anew([])) with { Grid = grid }).ToList();
}

/// <summary>
/// What a ship is built of: where each block is, which one it is and how it is turned. Saved with the decals as one fingerprint of the whole ship,
/// it tells later whether the ship beside them is still the one they were made for.
/// </summary>
internal sealed class ShipPlan
{
    private const int SketchBlocks = 256;

    private readonly ulong[] _blocks;       // a number for each block, sorted, equal ones once

    /// <summary>By the first cell of each block, see <see cref="SavedShip.Kinds"/>.</summary>
    public IReadOnlyDictionary<Cell, string> Kinds { get; }
    public int BlockCount { get; }
    /// <summary>Only a ship of exactly the same blocks, in the same places and turned the same way, has the same one.</summary>
    public string Fingerprint { get; }

    public ShipPlan(IEnumerable<(Cell Cell, string Kind)> blocks)
    {
        (Cell Cell, string Kind)[] all = blocks.ToArray();
        Array.Sort(all, static (a, b) => (a.Cell.X, a.Cell.Y, a.Cell.Z).CompareTo((b.Cell.X, b.Cell.Y, b.Cell.Z)) is not 0 and var order ? order : string.CompareOrdinal(a.Kind, b.Kind));
        BlockCount = all.Length;
        var (kinds, numbers) = (new Dictionary<Cell, string>(all.Length), new ulong[all.Length]);
        var known = new Dictionary<string, (byte[] Name, ulong Number)>(StringComparer.Ordinal);
        using var sum = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        Span<byte> place = stackalloc byte[16];
        for (int i = 0; i < all.Length; i++)
        {
            var (cell, kind) = all[i];
            if (!known.TryGetValue(kind, out var known1))
            {
                byte[] name = Encoding.UTF8.GetBytes(kind);
                known.Add(kind, known1 = (name, BinaryPrimitives.ReadUInt64LittleEndian(SHA256.HashData(name))));
            }
            BinaryPrimitives.WriteInt32LittleEndian(place, cell.X);
            BinaryPrimitives.WriteInt32LittleEndian(place[4..], cell.Y);
            BinaryPrimitives.WriteInt32LittleEndian(place[8..], cell.Z);
            BinaryPrimitives.WriteInt32LittleEndian(place[12..], known1.Name.Length);
            sum.AppendData(place);
            sum.AppendData(known1.Name);
            kinds[cell] = kind;
            numbers[i] = Number(cell, known1.Number);
        }
        Kinds = kinds;
        Fingerprint = Convert.ToHexStringLower(sum.GetHashAndReset());
        Array.Sort(numbers);
        _blocks = numbers.Distinct().ToArray();
    }

    /// <summary>The same in every run, and without order: those with the lowest ones are spread over the ship, and are the same in every ship that has these blocks.</summary>
    private static ulong Number(Cell cell, ulong kind)
    {
        const ulong some = (1UL << 21) - 1;     // 500 km of ship in each direction
        ulong h = kind ^ ((ulong)(uint)cell.X & some | ((ulong)(uint)cell.Y & some) << 21 | ((ulong)(uint)cell.Z & some) << 42) * 0x9E3779B97F4A7C15UL;
        h = (h ^ h >> 30) * 0xBF58476D1CE4E5B9UL;
        h = (h ^ h >> 27) * 0x94D049BB133111EBUL;
        return h ^ h >> 31;
    }

    /// <summary>The blocks with the lowest numbers, or all of a small ship.</summary>
    public byte[] Sketch()
    {
        var sketch = new byte[Math.Min(_blocks.Length, SketchBlocks) * 8];
        for (int i = 0; i < sketch.Length; i += 8)
            BinaryPrimitives.WriteUInt64LittleEndian(sketch.AsSpan(i), _blocks[i / 8]);
        return sketch;
    }

    /// <summary>
    /// How much of this ship and a saved one is the same: the blocks that both have, of all blocks that any of them has. 1 is all, 0 nothing.
    /// Exact for a saved ship of less than 256 blocks, otherwise about 3 % off.
    /// </summary>
    /// <param name="saved">The sketch of the saved one, see <see cref="Read"/>.</param>
    public double Shares(ulong[] saved)
    {
        if (saved.Length == 0)
            return 0;
        // A larger ship is only known up to its highest number. What this one has above that says nothing.
        int here = saved.Length < SketchBlocks ? _blocks.Length : Array.BinarySearch(_blocks, saved[^1]) is var at && at >= 0 ? at + 1 : ~at;
        int both = 0;
        foreach (ulong block in saved)
            if (Array.BinarySearch(_blocks, block) >= 0)
                both++;
        return (double)both / (saved.Length + here - both);
    }

    /// <summary>What <see cref="Sketch"/> made, to compare ships with it. Empty if it makes no sense.</summary>
    public static ulong[] Read(byte[]? sketch)
    {
        if (sketch is not { Length: > 0 and <= SketchBlocks * 8 } || sketch.Length % 8 != 0)
            return [];
        var blocks = new SortedSet<ulong>();
        for (int i = 0; i < sketch.Length; i += 8)
            blocks.Add(BinaryPrimitives.ReadUInt64LittleEndian(sketch.AsSpan(i)));
        return [.. blocks];
    }
}

/// <summary>One ship of a blueprint: a rotor's head with its own grid is one too.</summary>
/// <param name="Plan">Only worked out if there are decals to compare it with.</param>
/// <param name="At">Where it is from the main ship, in metres.</param>
/// <param name="Decals">When it is saved. Null: not known.</param>
internal sealed record BlueprintShip(Lazy<ShipPlan> Plan, double[] At, ShipDecals? Decals = null);

/// <summary>
/// The decal file of a blueprint. It is the one of a world, but its ships go by their place in the blueprint, and it says exactly what they are built of.
/// It can come from anyone, and it can lie beside a ship that was changed or replaced without the plugin. So nothing is taken for granted: everything is
/// counted before it is unpacked, and a decal is used only on a ship that is still the one it was made for. Whatever is wrong with the file, the blueprint
/// itself is not touched by it. Slow: not for the game's own threads.
/// </summary>
internal static class BlueprintDecals
{
    public const string FileName = "decalstudio";
    // With a number behind it, for decals that were replaced although they were not all on the ship any more. The game does not publish files with a dot at the front.
    // Two names, so that however often a ship is changed and saved, what was made for another ship stays: the player was told that it does.
    internal const string Previous = ".decalstudio-previous-", ForAnother = ".decalstudio-other-";
    private const int MaxKept = 5;                              // of each, as many as the game keeps of the ship itself

    // For a whole blueprint. The same when it is saved, so that whatever was saved can be loaded.
    public const long MaxFile = 64L << 20;
    public const int MaxDecals = 1000, MaxBoxes = 5000;
    private const int MaxClear = 1000;                          // boxes with places kept free for lamps and screens: 128 KB of memory each
    private const long MaxText = 12L << 20;                     // bytes, about, for the description of all decals
    private const long MaxPictures = 48L << 20;                 // bytes of all PNGs
    private const long MaxPixels = 128L << 20;                  // of all pictures: 170 MB on the graphics card if they are large ones, else four times that
    private const long MaxCut = 2731L << 20;                    // bytes on the graphics card, of the pictures made for boxes that show only a part, see PicturePieces
    private static readonly ReadLimits Limits = new(16 << 20, 128L << 20);
    private const int MaxLookedAt = 2 * MaxDecals;              // of the decals in a file, whether they are used or not
    private const int MaxCompared = 250_000;                    // pairs of a ship in the file and one in the blueprint

    private const float MaxLength = 50f;        // metres. The largest decal is 10, the box around one on a slope was 17.
    private const int MaxName = 100;

    /// <summary>From here on two ships are the same one, changed. Below, they are two ships.</summary>
    private const double StillTheSame = 2.0 / 3.0;
    /// <summary>Many ships have the same rotor head. With fewer blocks than this a ship proves nothing alone.</summary>
    public const int Telling = 25;

    /// <param name="File">Null if there is nothing to save.</param>
    /// <param name="TooMuch">Decals that were left out because of a limit.</param>
    /// <param name="Unusable">Decals that make no sense.</param>
    internal sealed record Packed(byte[]? File, int Decals, int TooMuch, int Unusable);

    /// <param name="Ships">For each ship of the blueprint its decals. Null: it is not known what it should have.</param>
    /// <param name="Message">For the player; null if every decal is there, as it was.</param>
    internal sealed record Opened(IReadOnlyList<ShipDecals?> Ships, string? Message, string Log)
    {
        public bool Any => Ships.Any(s => s is { Decals.Count: > 0 });
        /// <summary>The marks of those that are cut, because blocks under them are others now.</summary>
        public IReadOnlySet<object> Cut { get; init; } = new HashSet<object>();
        /// <summary>How many of the decals on these ships are not among them.</summary>
        public int LeftOut { get; init; }
        /// <summary>How many are on ships of the blueprint that none of these is known as.</summary>
        public int Elsewhere { get; init; }
    }

    /// <summary>What has to be done with the decal file of a blueprint whose ship is saved.</summary>
    /// <param name="Write">Goes in its place.</param>
    /// <param name="Keep">First what is there is put aside under this name and a number, because not all of it is on the ship. Null: it is not.</param>
    /// <param name="Delete">The ship has no decals any more.</param>
    /// <param name="Message">For the player; null if every decal is saved and nothing of another ship was there.</param>
    /// <param name="Log">Null if there is nothing to be done, and never was.</param>
    internal sealed record Change(byte[]? Write, string? Keep, bool Delete, string? Message, string? Log);

    /// <summary>Changes nothing itself. Throws if the new file cannot be made: then everything has to stay as it is.</summary>
    /// <param name="old">The file that is there, or null.</param>
    public static Change Replace(Stream? old, IReadOnlyList<BlueprintShip> ships)
    {
        int all = ships.Sum(s => s.Decals?.Decals.Count ?? 0);
        if (all == 0 && old == null)
            return new(null, null, false, null, null);
        Packed packed = all == 0 ? new(null, 0, 0, 0) : Pack(ships);
        string? left = packed.Decals == all ? null
            : $"{(all == 1 ? "The decal was" : $"{all - packed.Decals} of {all} decals {(all - packed.Decals == 1 ? "was" : "were")}")} not saved with the blueprint: {Reasons((packed.TooMuch, Over), (packed.Unusable, Broken))}.";
        if (all > 0 && packed.File == null)
            return new(null, null, false, left, $"none of {all} decal(s) can be saved, what is there stays: {packed.TooMuch} over the limits, {packed.Unusable} unusable");
        byte[]? before = old == null ? null : ReadAll(old);
        if (before != null && packed.File != null && before.AsSpan().SequenceEqual(packed.File))
            return new(null, null, false, left, $"the same {packed.Decals} decal(s) as before");
        // What is all on this ship is an older state of it and not worth keeping. The rest is: nobody has seen it since it did not fit any more.
        Opened? there = old == null ? null : before == null ? Unknown(ships, "", "") : Open(before, ships);
        string? keep = there == null ? null : there is { Message: not null, Any: false } ? ForAnother : there.Message != null || all == 0 && there.Any ? Previous : null;
        string? kept = keep == ForAnother ? "The decals that were in this blueprint before are kept in its folder." : null;
        return new(packed.File, keep, all == 0, left == null || kept == null ? left ?? kept : $"{left} {kept}",
            (all == 0 ? "the ship has no decals any more" : $"{packed.Decals} of {all} decal(s) on {ships.Count} ship(s), {packed.File!.Length / 1024} KB") + (keep != null ? "; what was there is put aside" : ""));
    }

    /// <summary>Under which name the next file is put aside, and which older ones go for it. Both without ".vrb".</summary>
    /// <param name="name">See <see cref="Change.Keep"/>.</param>
    /// <param name="files">The names of all files that are there.</param>
    public static (string Name, IReadOnlyList<string> Gone) NextKept(string name, IEnumerable<string> files)
    {
        List<int> kept = files.Select(f => f.Length > name.Length + 4 && f.StartsWith(name, StringComparison.OrdinalIgnoreCase) && f.EndsWith(".vrb", StringComparison.OrdinalIgnoreCase)
            && int.TryParse(f.AsSpan(name.Length..^4), NumberStyles.None, CultureInfo.InvariantCulture, out int number) ? number : 0).Where(n => n is > 0 and < 1_000_000).Distinct().Order().ToList();
        return ($"{name}{kept.LastOrDefault() + 1}", kept.SkipLast(MaxKept - 1).Select(n => $"{name}{n}").ToList());
    }

    /// <summary>The file for these ships, the main one first. Throws if it cannot be made.</summary>
    public static Packed Pack(IReadOnlyList<BlueprintShip> ships)
    {
        var sieve = new Sieve();
        for (int i = 0; i < ships.Count; i++)
            foreach (SavedDecal decal in ships[i].Decals?.Decals ?? [])
                sieve.Add(decal, ships[i].Decals!.Pictures[decal.Asset], tidy => (i, tidy));
        List<SavedDecal> decals = sieve.Left().Select(u => u.Decal with { Grid = u.Ship }).ToList();
        if (decals.Count == 0)
            return new(null, 0, sieve.TooMuch, sieve.Unusable);
        ILookup<int, SavedDecal> on = decals.ToLookup(d => d.Grid);
        // The main ship always: it tells whether this is still the same blueprint.
        List<int> known = on.Select(g => g.Key).Append(0).Distinct().Order().ToList();
        byte[] file = WorldFile.Make(new SavedWorld(decals, known.ToDictionary(i => i, i => ships[i].At), sieve.Pictures)
        {
            Ships = known.ToDictionary(i => i, i => Describe(ships[i].Plan.Value, on[i])),
        }, Limits);
        return file.Length <= MaxFile ? new(file, decals.Count, sieve.TooMuch, sieve.Unusable) : throw new ContentException($"the decals need {file.Length >> 20} MB, at most {MaxFile >> 20} are allowed");
    }

    /// <summary>Without its name, and nothing about the world it was in.</summary>
    private static SavedShip Describe(ShipPlan plan, IEnumerable<SavedDecal> decals)
    {
        var under = new Dictionary<Cell, string>();
        foreach (Cell cell in decals.SelectMany(CellsOf))
            if (plan.Kinds.TryGetValue(cell, out string? kind))
                under[cell] = kind;
        return SavedShip.Of("", plan.BlockCount, under, new Dictionary<Cell, string>()) with { Fingerprint = plan.Fingerprint, Sketch = plan.Sketch() };
    }

    /// <summary>The whole file, or null if it is larger than any this plugin writes. Then it is not read to its end.</summary>
    public static byte[]? ReadAll(Stream input)
    {
        using var bytes = new MemoryStream();
        var part = new byte[1 << 16];
        for (int read; (read = input.Read(part)) > 0; bytes.Write(part, 0, read))
            if (bytes.Length + read > MaxFile)
                return null;
        return bytes.ToArray();
    }

    /// <summary>The same, straight from the blueprint. The file can be of any size.</summary>
    public static Opened Open(Stream file, IReadOnlyList<BlueprintShip> ships)
    {
        byte[]? all;
        try { all = ReadAll(file); }
        catch (Exception ex) { return Unknown(ships, "the file cannot be read", ex.ToString()); }
        return all != null ? Open(all, ships) : Unknown(ships, "there is more in it than is allowed", $"larger than {MaxFile >> 20} MB");
    }

    private static Opened Unknown(IReadOnlyList<BlueprintShip> ships, string why, string log) =>
        new(new ShipDecals?[ships.Count], $"The decals of this blueprint cannot be shown: {why}. The ship itself is complete.", log);

    /// <summary>
    /// The main ship of a blueprint and those with decals, as they were when it was saved: only what they are recognised by. And a short name for the decals and the
    /// blocks under them: with the same one it makes no difference which of two files is used. Throws if the file cannot be used.
    /// </summary>
    public static (IReadOnlyList<SavedShip> Ships, string Content) ShipsOf(byte[] file)
    {
        SavedWorld saved = WorldFile.Read(file, out _, Limits);
        if (saved.Decals.Count == 0)
            return ([], "");
        List<SavedShip> ships = saved.Decals.Select(d => d.Grid).Append(0).Distinct().Where(saved.Ships.ContainsKey).Take(MaxDecals + 1).Select(i => saved.Ships[i]).ToList();
        var content = new StringBuilder(saved.ContentId());
        foreach (SavedShip ship in ships)
        {
            content.Append('|');
            foreach (var (cell, kind) in ship.KindsUnderDecals())
                content.Append(CultureInfo.InvariantCulture, $"{cell.X},{cell.Y},{cell.Z},{kind};");
        }
        return (ships.Select(s => new SavedShip { BlockCount = s.BlockCount, Fingerprint = s.Fingerprint, Sketch = s.Sketch }).ToList(),
            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(content.ToString()))));
    }

    /// <summary>
    /// How much of a ship in the world is the same as in a blueprint: 1 if not a single block is different, 0 if it is another ship. By the rules for loading a
    /// blueprint, but a small ship has to be exactly the same here: nothing else says that the two belong together.
    /// </summary>
    public static double Likeness(ShipPlan ship, SavedShip saved)
    {
        if (ship.BlockCount == 0)
            return 0;
        if (ship.Fingerprint == saved.Fingerprint)
            return 1;
        double shares = ship.BlockCount < Telling ? 0 : ship.Shares(ShipPlan.Read(saved.Sketch));
        return shares < StillTheSame ? 0 : Math.Min(shares, 0.999);     // of a large ship not every block is known
    }

    private static IEnumerable<Cell> CellsOf(SavedDecal decal) => decal.Blocks.Where(b => b.Length == 3).Select(b => new Cell(b[0], b[1], b[2]));

    /// <summary>Finds the decals in a file that belong to the ships it came with. Never throws, and never changes the file.</summary>
    public static Opened Open(byte[] file, IReadOnlyList<BlueprintShip> ships)
    {
        try
        {
            if (WorldFile.IsOtherVersion(file))
                return new(new ShipDecals?[ships.Count], "The decals of this blueprint need a newer version of Decal Studio. The ship itself is complete.", "made by a newer version");
            SavedWorld saved = WorldFile.Read(file, out int skipped, Limits);
            int all = saved.Decals.Count + skipped;
            if (all == 0)
                return new(ships.Select(_ => ShipDecals.None).ToList(), null, "no decals");

            List<SavedDecal> decals = saved.Decals.Take(MaxLookedAt).ToList();
            Dictionary<int, Known> found = Recognise(saved, decals, ships);
            var sieve = new Sieve { Unusable = skipped, TooMuch = saved.Decals.Count - decals.Count };
            foreach (SavedDecal decal in decals)
                sieve.Add(decal, saved.Pictures[decal.Asset], tidy => found.TryGetValue(decal.Grid, out Known? ship) && ship.Fit(tidy) is { } fitting ? (ship.Index, fitting) : null);
            var used = sieve.Left();

            HashSet<object> marks = used.Where(u => u.Cut).Select(u => u.Decal.Mark).ToHashSet();
            int cut = marks.Count;
            ILookup<int, SavedDecal> on = used.ToLookup(u => u.Ship, u => u.Decal);
            return new(Enumerable.Range(0, ships.Count).Select(i => ShipDecals.Of(on[i], sieve.Pictures)).ToList(),
                Explain(all, sieve.NotFitting, sieve.TooMuch, sieve.Unusable, cut, found.Count == 0),
                $"{used.Count} of {all} decal(s) used, {sieve.Pictures.Count} picture(s) | {sieve.NotFitting} do not fit, {sieve.TooMuch} over the limits, {sieve.Unusable} unusable, {cut} cut"
                + $" | {saved.Ships.Count} ship(s) in the file: {string.Join(", ", saved.Ships.Keys.Order().Take(8).Select(s => found.TryGetValue(s, out Known? k) ? $"{s} is {k.Index}{(k.Same ? "" : $", {k.Shares * 100:0} % the same")}" : $"{s} not found"))}{(saved.Ships.Count > 8 ? ", ..." : "")}")
            {
                Cut = marks, LeftOut = decals.Count(d => found.ContainsKey(d.Grid)) - used.Count, Elsewhere = decals.Count(d => !found.ContainsKey(d.Grid)),
            };
        }
        catch (Exception ex)
        {
            return ex is ContentException ? Unknown(ships, ex.Message, ex.Message) : Unknown(ships, "the file is damaged", ex.ToString());
        }
    }

    private static readonly (string One, string More)
        Foreign = ("no longer fits the ship", "no longer fit the ship"), Over = ("is more than a blueprint can have", "are more than a blueprint can have"), Broken = ("is damaged", "are damaged");

    /// <summary>"they no longer fit the ship", or with several reasons "2 no longer fit the ship, 1 is damaged".</summary>
    private static string Reasons(params (int Count, (string One, string More) Why)[] reasons)
    {
        int all = reasons.Sum(r => r.Count);
        return string.Join(", ", reasons.Where(r => r.Count > 0).Select(r => (r.Count < all ? $"{r.Count} " : r.Count == 1 ? "it " : "they ") + (r.Count == 1 ? r.Why.One : r.Why.More)));
    }

    private static string? Explain(int all, int notFitting, int tooMuch, int unusable, int cut, bool another)
    {
        if (another && notFitting == all)
            return "The decals of this blueprint were made for another ship, so they are not shown. They stay in the blueprint.";
        var text = new List<string>();
        if (notFitting + tooMuch + unusable is > 0 and var missing)
            text.Add($"{(all == 1 ? "The decal of this blueprint is" : $"{missing} of {all} decals of this blueprint {(missing == 1 ? "is" : "are")}")} not shown: "
                     + $"{Reasons((notFitting, Foreign), (tooMuch, Over), (unusable, Broken))}. {(missing == 1 ? "It stays" : "They stay")} in the blueprint.");
        if (cut > 0)
            text.Add($"Blocks under {(cut == 1 ? "1 decal" : $"{cut} decals")} have changed: only the rest of {(cut == 1 ? "it" : "them")} is shown.");
        return text.Count > 0 ? string.Join(' ', text) : null;
    }

    // ---- Which ship is which

    /// <summary>A ship of the file that is in the blueprint.</summary>
    /// <param name="Index">Which one it is there.</param>
    /// <param name="Same">Not a single block is different.</param>
    private sealed record Known(int Index, bool Same, double Shares, ShipPlan Now, SavedShip Was)
    {
        private readonly Dictionary<Cell, string> _before = Same ? [] : Was.KindsUnderDecals();

        /// <summary>The same decal, or one that is cut away where another block is now, or none. Null if no block under it is the same.</summary>
        public SavedDecal? Fit(SavedDecal decal)
        {
            if (Same)
                return decal;
            HashSet<int> gone = [.. decal.Gone];
            var lost = new List<int>();
            bool any = false;
            for (int i = 0; i < decal.Blocks.Length; i++)
            {
                if (gone.Contains(i) || decal.Blocks[i] is not [int x, int y, int z])
                    continue;
                if (_before.TryGetValue(new(x, y, z), out string? was) && Now.Kinds.GetValueOrDefault(new(x, y, z)) == was)
                    any = true;
                else
                    lost.Add(i);
            }
            return !any ? null : lost.Count == 0 ? decal : decal.Anew([.. lost]);
        }
    }

    /// <summary>
    /// For each ship in the file the one in the blueprint that it is. The order does not count: the game leaves out ships that it cannot load.
    /// A ship that was built on is still the same, one that shares less than two thirds of all blocks is not, wherever its blocks are.
    /// </summary>
    private static Dictionary<int, Known> Recognise(SavedWorld saved, IEnumerable<SavedDecal> decals, IReadOnlyList<BlueprintShip> ships)
    {
        var found = new Dictionary<int, Known>();
        List<int> missing = decals.Select(d => d.Grid).Prepend(0).Distinct().Where(saved.Ships.ContainsKey).Take(MaxDecals + 1).ToList();
        // As a rule nothing has changed. Then each one is in its place, and the others need not be looked at.
        foreach (int number in missing)
            if (number >= 0 && number < ships.Count && IsSame(number, number) && Off(number, number) < 0.01)
                found.Add(number, new Known(number, true, 1.0, ships[number].Plan.Value, saved.Ships[number]));
        missing.RemoveAll(found.ContainsKey);
        HashSet<int> taken = [.. found.Keys];
        List<int> left = Enumerable.Range(0, ships.Count).Where(i => !taken.Contains(i)).Take(MaxCompared / Math.Max(1, missing.Count)).ToList();
        var pairs = new List<(int Number, int Index, bool Same, double Shares, double Off)>();
        foreach (int number in missing)
        {
            ulong[] sketch = ShipPlan.Read(saved.Ships[number].Sketch);
            foreach (int i in left)
            {
                bool same = IsSame(number, i);
                double shares = same ? 1.0 : ships[i].Plan.Value.Shares(sketch);
                if (shares >= StillTheSame)
                    pairs.Add((number, i, same, shares, Off(number, i)));
            }
        }
        // Ships that are built the same are told apart by where they are.
        foreach (var (number, i, same, shares, _) in pairs.OrderByDescending(p => p.Same).ThenByDescending(p => p.Shares).ThenBy(p => p.Off).ThenBy(p => Math.Abs((long)p.Number - p.Index)))
            if (!found.ContainsKey(number) && taken.Add(i))
                found.Add(number, new Known(i, same, shares, ships[i].Plan.Value, saved.Ships[number]));     // only now: it can take a lot of memory
        if (!found.ContainsKey(0))
            foreach (int number in found.Where(f => f.Value.Now.BlockCount < Telling).Select(f => f.Key).ToList())
                found.Remove(number);
        return found;

        bool IsSame(int number, int i) => ships[i].Plan.Value is { BlockCount: > 0 } now && now.Fingerprint == saved.Ships[number].Fingerprint;
        // How far from where it was, in metres.
        double Off(int number, int i) => saved.Grids.TryGetValue(number, out double[]? was) ? Math.Sqrt(was.Zip(ships[i].At, (x, y) => (x - y) * (x - y)).Sum()) : 0;
    }

    // ---- What is accepted

    /// <summary>What goes into a blueprint and what comes out of it goes through the same one: whatever was saved can be loaded.</summary>
    private sealed class Sieve
    {
        private readonly Budget _budget = new();
        private readonly List<(int Ship, SavedDecal Decal, bool Cut)> _used = [];
        private readonly Dictionary<string, byte[]> _pictures = [];
        private readonly Dictionary<string, (int Width, int Height)?> _sizes = [];      // a picture can have millions of parts, and thousands of decals can show it

        public int NotFitting, TooMuch, Unusable;
        /// <summary>Of the decals that were <see cref="Left"/>.</summary>
        public IReadOnlyDictionary<string, byte[]> Pictures => _pictures;

        /// <param name="place">On which ship it goes, and as what, if a part of it does not fit there; null if none of it does.</param>
        public void Add(SavedDecal decal, byte[] png, Func<SavedDecal, (int Ship, SavedDecal Decal)?> place)
        {
            if (!_sizes.TryGetValue(decal.Asset, out var known))
                _sizes.Add(decal.Asset, known = PngFile.SizeOf(png));
            if (known is not { } size || Tidy(decal) is not { } tidy)
                Unusable++;
            else if (place(tidy) is not var (ship, fitting))
                NotFitting++;
            else if (!_budget.Take(fitting, size, png.Length))
                TooMuch++;
            else
            {
                _used.Add((ship, fitting, !ReferenceEquals(fitting, tidy)));
                _pictures[decal.Asset] = png;
            }
        }

        /// <summary>Last, and only for these, what takes the most time and memory: whether the pictures are whole and the decals can be shown.</summary>
        public IReadOnlyList<(int Ship, SavedDecal Decal, bool Cut)> Left()
        {
            foreach (string damaged in _pictures.AsParallel().WithDegreeOfParallelism(3).Where(p => !IsWhole(p.Key, p.Value)).Select(p => p.Key).ToList())
                _pictures.Remove(damaged);
            Unusable += _used.RemoveAll(u => !_pictures.ContainsKey(u.Decal.Asset) || !CanBeCut(u.Decal));
            return _used;
        }
    }

    /// <summary>The decal with only what makes sense, or null. The files of worlds are read more generously, because the player's own plugin wrote them.</summary>
    private static SavedDecal? Tidy(SavedDecal decal)
    {
        if (!decal.IsUsable)
            return null;
        SavedPatch[] boxes = decal.Patches ?? [new(decal.Position, decal.Orientation, decal.Size, decal.Front, decal.FalloffZ, false)];
        List<Cell> cells = CellsOf(decal).ToList();
        bool fine = Enum.IsDefined(decal.Kind) && cells.Count > 0 && decal.Blocks.Length <= CoverageMap<object>.Side * CoverageMap<object>.Side
                    && decal.Gone.Length <= decal.Blocks.Length && decal.Gone.All(g => g >= 0 && g < decal.Blocks.Length)
                    && (decal.KeptClear?.Length ?? 0) <= boxes.Length && decal.FalloffAngle is >= 0f and <= 1.5708f
                    && IsNear(decal.Position) && IsShort(decal.Size) && (decal.Picture == null || IsShort(decal.Picture))
                    && boxes.All(b => IsNear(b.Position) && IsShort(b.Size) && MathF.Abs(b.Front) <= MaxLength && b.FalloffZ is >= 0f and <= 0.5f)
                    && (decal.Parts == null || decal.Parts.All(p => p.Id.Length <= 1000 && IsShort(p.Position)));
        if (!fine)
            return null;
        IconSpec? icon = decal.Icon is { Id: { } id } && IconPack.Find(id) != null ? decal.Icon.Clean() : null;
        return decal with
        {
            Kind = decal.Icon != null && icon == null ? ContentKind.Image : decal.Kind,     // from a version with more icons: it shows, but cannot be drawn again
            Name = Tidy(decal.Name), Text = decal.Text?.Clean(), Icon = icon,
            Aim = decal.Aim is { Length: 9 } aim && aim.All(float.IsFinite) && IsNear(aim) ? aim : null,
        };

        // Metres on both sides: a cell is 25 cm wide.
        bool IsNear(float[] position) => cells.Any(c => Math.Abs((c.X + 0.5) * 0.25 - position[0]) <= MaxLength && Math.Abs((c.Y + 0.5) * 0.25 - position[1]) <= MaxLength && Math.Abs((c.Z + 0.5) * 0.25 - position[2]) <= MaxLength);
        static bool IsShort(float[] lengths) => lengths.All(l => MathF.Abs(l) <= MaxLength);
    }

    /// <summary>One line, and never where a file was on somebody's PC.</summary>
    private static string Tidy(string? name)
    {
        string plain = string.Concat((name ?? "").Where(c => !char.IsControl(c)));
        if (Path.IsPathRooted(plain))
            plain = Path.GetFileName(plain);
        return plain.Length <= MaxName ? plain : plain[..(char.IsHighSurrogate(plain[MaxName - 1]) ? MaxName - 1 : MaxName)];
    }

    /// <summary>Whether it is really the picture that it is called.</summary>
    private static bool IsWhole(string id, byte[] png)
    {
        try { return DecalAsset.Restore(id, png).Asset.Id == id; }
        catch (Exception) { return false; }
    }

    /// <summary>Whether it is known which part of it is on which block. Tried here, or the decal would wait for that on the ship for ever.</summary>
    private static bool CanBeCut(SavedDecal decal)
    {
        try
        {
            int boxes = decal.Patches?.Length ?? 1;
            var map = new CoverageMap<object>(decal.Cells, decal.Blocks.Select(_ => new object()), decal.Gone,
                decal.PartOfBlock == null ? decal.PatchOfBlock : PartNumbers.Patches(decal.PatchOfBlock, decal.PartOfBlock, boxes), decal.KeptClear);
            return PartNumbers.Of(map.Patches, boxes, (decal.Parts ?? []).Select(p => p.Box)).Shared.Length == boxes;
        }
        catch (Exception) { return false; }
    }

    /// <summary>What all decals of a blueprint may take together.</summary>
    private sealed class Budget
    {
        private readonly HashSet<string> _pictures = [];
        private readonly long[] _left = [MaxDecals, MaxBoxes, MaxClear, MaxText, MaxPictures, MaxPixels, MaxCut];

        /// <returns>False if it does not fit in any more. A later one still may.</returns>
        public bool Take(SavedDecal decal, (int Width, int Height) size, int bytes)
        {
            int boxes = (decal.Patches?.Length ?? 1) + (decal.Parts?.Length ?? 0), clear = decal.KeptClear?.Count(c => c != null) ?? 0;
            long pixels = (long)size.Width * size.Height, text = 1000 + decal.Cells.Length + (decal.KeptClear?.Sum(c => c?.Length ?? 0) ?? 0) + 32L * (decal.Blocks.Length + (decal.Beside?.Length ?? 0)) + 400L * boxes;
            bool first = !_pictures.Contains(decal.Asset);
            bool cut = clear > 0 || decal.Gone.Length > 0 || decal.Parts != null || decal.Patches?.Any(p => p.Masked || p.Skew != null) == true;
            long[] needed = [1, boxes, clear, text, first ? bytes : 0, first ? pixels : 0, cut ? PicturePieces.Memory(boxes, pixels) : 0];
            for (int i = 0; i < needed.Length; i++)
                if (needed[i] > _left[i])
                    return false;
            for (int i = 0; i < needed.Length; i++)
                _left[i] -= needed[i];
            _pictures.Add(decal.Asset);
            return true;
        }
    }
}
