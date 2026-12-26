using System.Buffers.Binary;
using System.Numerics;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SE2DecalStudio.Content;

/// <summary>One projection box of a wrapped decal, see <see cref="SavedDecal"/>.</summary>
/// <param name="Masked">It shows only the parts of the picture that belong to it.</param>
/// <param name="Skew">How the picture lies in it, see <see cref="PictureSkew"/>. Left out if it fills the box.</param>
internal sealed record SavedPatch(float[] Position, float[] Orientation, float[] Size, float Front, float FalloffZ, bool Masked,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] float[]? Skew = null);

/// <summary>The piece of a decal on a moving part of a block, for example on a door leaf.</summary>
/// <param name="Box">The box of the decal that it is a piece of; 0 for a flat one.</param>
/// <param name="Id">Which part of its block.</param>
/// <param name="Position">Where that box is as seen from the part, wherever the part is.</param>
internal sealed record SavedPart(int Box, string Id, float[] Position, float[] Orientation);

/// <summary>One placed decal in a save. Lengths in metres, everything in the space of its grid.</summary>
internal sealed record SavedDecal
{
    /// <summary>The game's own number of the grid, which it keeps in the save.</summary>
    public int Grid { get; init; }
    public string Asset { get; init; } = "";
    public ContentKind Kind { get; init; }
    public string Name { get; init; } = "";
    public TextSpec? Text { get; init; }
    public IconSpec? Icon { get; init; }
    /// <summary>The projection box.</summary>
    public float[] Position { get; init; } = [];
    public float[] Orientation { get; init; } = [];
    public float[] Size { get; init; } = [];
    /// <summary>Width and height of the picture. Only if the box is larger, because it lies on a slope of a hull that the picture is straight on.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public float[]? Picture { get; init; }
    /// <summary>How far the box starts above the surface point it was placed on.</summary>
    public float Front { get; init; }
    public float FalloffZ { get; init; }
    public float FalloffAngle { get; init; }
    /// <summary>A cell of each block it covers; empty where that is not known.</summary>
    public int[][] Blocks { get; init; } = [];
    /// <summary>Which of these were removed: their part is cut away.</summary>
    public int[] Gone { get; init; } = [];
    /// <summary>For each box the places where it never shows, because a screen or a lamp is there, or null. Versions before Phase 6.2 do not know them and show the decal there.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string?[]? KeptClear { get; init; }
    public string Cells { get; init; } = "";
    /// <summary>A cell of each block that was already in its boxes when it was placed and carries no part of it. Any other block there came later: the decal keeps clear of it.
    /// Null in files from before Phase 9: then it is every block that is there when the decal comes.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int[][]? Beside { get; init; }
    /// <summary>Only for a wrapped decal: all its boxes. The one above is the first of them, for versions that know no others.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SavedPatch[]? Patches { get; init; }
    /// <summary>For each of the blocks: the box that lies on it. A block under two boxes is listed twice.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int[]? PatchOfBlock { get; init; }

    /// <summary>The pieces on moving parts of blocks. Versions before Phase 6.1 do not know them and show the rest.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SavedPart[]? Parts { get; init; }
    /// <summary>Only with these, for each of the blocks: the piece that this entry is about, or -1 if it is about the block itself.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int[]? PartOfBlock { get; init; }

    /// <summary>Where the player placed its middle, the surface's direction there, and that of the picture's top: nine numbers. Not in files from before Phase 6.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public float[]? Aim { get; init; }

    /// <summary>The same, or worked out from the first box. For a large wrapped one that is straight on another surface than the one
    /// aimed at, that can be a point in the air.</summary>
    public (Vector3 Position, Vector3 Normal, Vector3 Top) AimedAt()
    {
        if (Aim is { Length: 9 } a && a.All(float.IsFinite))
        {
            var (position, normal, top) = (new Vector3(a[0], a[1], a[2]), new Vector3(a[3], a[4], a[5]), new Vector3(a[6], a[7], a[8]));
            if (MathF.Abs(normal.Length() - 1f) < 0.01f && MathF.Abs(top.Length() - 1f) < 0.01f && MathF.Abs(Vector3.Dot(normal, top)) < 0.01f)
                return (position, normal, top);
        }
        var turn = Quaternion.Normalize(new Quaternion(Orientation[0], Orientation[1], Orientation[2], Orientation[3]));
        Vector3 right = Vector3.Transform(Vector3.UnitX, turn), up = Vector3.Transform(Vector3.UnitY, turn), outward = Vector3.Transform(Vector3.UnitZ, turn);
        if (Patches is [{ } first, ..] && PictureSkew.Load(first.Skew)?.ToBox(Vector2.UnitY) is { } lies)
            up = Vector3.Normalize(right * (lies.X * Size[0]) + up * (lies.Y * Size[1]));
        return (new Vector3(Position[0], Position[1], Position[2]) - outward * Front, outward, up);
    }

    /// <summary>The same for all versions of one decal, also after it lost a part or was taken away and put back. Not in the save.</summary>
    [JsonIgnore]
    public object Mark { get; private init; } = new();

    /// <summary>Another decal that looks the same.</summary>
    /// <param name="gone">Which of its blocks are gone besides those it knows of.</param>
    public SavedDecal Anew(int[] gone) => this with { Mark = new(), Gone = [.. Gone.Union(gone).Order()] };

    [JsonIgnore]
    public bool IsUsable =>
        Asset is { Length: > 0 } && Cells != null && Gone != null && float.IsFinite(FalloffAngle)
        && IsBox(Position, Orientation, Size, Front, FalloffZ) && (Picture is null or [> 0f and < 1000f, > 0f and < 1000f])
        && Blocks != null && Blocks.All(b => b is { Length: 0 or 3 })
        && (Beside == null || Beside.Length <= MaxBeside && Beside.All(b => b is { Length: 3 }))
        && (Patches == null
            ? PatchOfBlock == null
            : Patches.Length is > 0 and <= 64 && Patches.All(p => p != null && IsBox(p.Position, p.Orientation, p.Size, p.Front, p.FalloffZ) && PictureSkew.IsUsable(p.Skew))
              && PatchOfBlock != null && PatchOfBlock.Length == Blocks.Length && PatchOfBlock.All(p => p >= 0 && p < Patches.Length))
        && (Parts == null
            ? PartOfBlock == null
            : Parts.Length is > 0 and <= MaxParts && Parts.All(p => p is { Id: not null } && p.Box >= 0 && p.Box < (Patches?.Length ?? 1) && IsBox(p.Position, p.Orientation, Size, 0f, 0f))
              && PartOfBlock != null && PartOfBlock.Length == Blocks.Length && PartOfBlock.All(p => p >= -1 && p < Parts.Length));

    private const int MaxParts = 1024;
    public const int MaxBeside = 20000;

    /// <summary>All its boxes on the hull.</summary>
    public IEnumerable<BoxReach> Boxes() => Patches?.Select(p => BoxReach.Of(p.Position, p.Orientation, p.Size)) ?? [BoxReach.Of(Position, Orientation, Size)];

    private static bool IsBox(float[] position, float[] orientation, float[] size, float front, float falloffZ) =>
        position is { Length: 3 } && orientation is { Length: 4 } && size is { Length: 3 }
        && position.Concat(orientation).Concat(size).Append(front).Append(falloffZ).All(float.IsFinite)
        && size.All(s => s is > 0f and < 1000f)
        && MathF.Abs(orientation.Sum(q => q * q) - 1f) < 0.01f;
}

/// <summary>Everything a world keeps about its decals.</summary>
/// <param name="Grids">Where each grid was, to tell copies of one ship apart if they share a number.</param>
/// <param name="Pictures">The PNG of every picture by its id.</param>
internal sealed record SavedWorld(IReadOnlyList<SavedDecal> Decals, IReadOnlyDictionary<int, double[]> Grids, IReadOnlyDictionary<string, byte[]> Pictures)
{
    public static readonly SavedWorld Empty = new([], new Dictionary<int, double[]>(), new Dictionary<string, byte[]>());

    /// <summary>What the decals are on, by the grid's number. Not in files from before Phase 5.1.</summary>
    public IReadOnlyDictionary<int, SavedShip> Ships { get; init; } = new Dictionary<int, SavedShip>();
    /// <summary>Which world they belong to. Null in files from before Phase 5.1.</summary>
    public WorldOrigin? Origin { get; init; }
    /// <summary>There are no decals only because it was not clear which ones belong here, not because they were removed.</summary>
    public bool Unsettled { get; init; }
    /// <summary>The highest number of a ship when this was saved. The game gives higher ones to new ships: those that have one came while the plugin was off. Null: not known.</summary>
    public int? LastShip { get; init; }
    /// <summary>Ships that came while the plugin was off and look like a blueprint with decals, until the player has decided about them.</summary>
    public IReadOnlyCollection<int> Suggested { get; init; } = [];
    /// <summary>Decals that wait until their blocks are built. They are not counted in <see cref="Decals"/>.</summary>
    public IReadOnlyList<HologramDecals> Holograms { get; init; } = [];

    /// <summary>The same for the same decals. Where ships are does not count: that changes all the time.</summary>
    public string ContentId() => Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(Decals, WorldFile.Json)))[..32];

    /// <summary>Only some of the decals, with what belongs to them. Without those that wait.</summary>
    public SavedWorld Only(IEnumerable<SavedDecal> decals)
    {
        List<SavedDecal> kept = decals.ToList();
        HashSet<string> pictures = kept.Select(d => d.Asset).ToHashSet();
        HashSet<int> grids = kept.Select(d => d.Grid).ToHashSet();
        return this with
        {
            Decals = kept, Holograms = [], Pictures = Pictures.Where(p => pictures.Contains(p.Key)).ToDictionary(),
            Grids = Grids.Where(g => grids.Contains(g.Key)).ToDictionary(), Ships = Ships.Where(g => grids.Contains(g.Key)).ToDictionary(),
        };
    }
}

/// <summary>What the decal file of a save is. Only <see cref="Empty"/> means that the player wants no decals.</summary>
internal enum DecalFileState { Missing, Empty, HasDecals, Damaged, OtherVersion }

/// <param name="World">Null unless it could be read.</param>
/// <param name="Skipped">Decals in it that make no sense.</param>
internal sealed record DecalFile(DecalFileState State, SavedWorld? World = null, int Skipped = 0, string? Problem = null)
{
    public static readonly DecalFile Missing = new(DecalFileState.Missing);

    /// <summary>Never throws.</summary>
    public static DecalFile Examine(byte[]? file)
    {
        if (file == null)
            return Missing;
        if (WorldFile.IsOtherVersion(file))
            return new(DecalFileState.OtherVersion, Problem: "made by another version of the plugin");
        try
        {
            SavedWorld world = WorldFile.Read(file, out int skipped);
            // Without a single usable one it is not the player's wish that there are none.
            return world.Decals.Count > 0 ? new(DecalFileState.HasDecals, world, skipped)
                : skipped == 0 ? new(DecalFileState.Empty, world) : new(DecalFileState.Damaged, Skipped: skipped, Problem: "none of its decals can be used");
        }
        catch (Exception ex) { return new(DecalFileState.Damaged, Problem: ex is ContentException ? ex.Message : ex.ToString()); }
    }

    /// <summary>From the disk, without keeping anyone from changing the file. A file that is there but cannot be opened throws.</summary>
    public static byte[]? Load(string path)
    {
        try
        {
            using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var bytes = new MemoryStream();
            input.CopyTo(bytes);
            return bytes.ToArray();
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return null; }
    }
}

/// <summary>For a file that somebody else may have made.</summary>
/// <param name="Json">Bytes of its description.</param>
/// <param name="Memory">Bytes that this may take once it is read, about.</param>
internal sealed record ReadLimits(int Json, long Memory);

/// <summary>
/// The file in a world's save folder: "SE2DECAL", version, length of the JSON, the JSON, then the PNGs in the order the
/// JSON lists them, then a checksum of all that. Decals and pictures are in one file so that they always belong together, and a
/// picture is in it once however many decals show it. Versions from before the checksum read the file all the same.
/// </summary>
internal static class WorldFile
{
    public const int Version = 1;
    private const int MaxJson = 256 << 20, MaxPicture = 64 << 20;
    /// <summary>Bytes of all pictures of a world up to which more can be placed. A file of twice that could not be written.</summary>
    public const long MostPictures = 1L << 30;
    private static ReadOnlySpan<byte> Magic => "SE2DECAL"u8;

    private sealed record Picture(string Id, int Length);
    /// <param name="Checked">A checksum follows the pictures.</param>
    private sealed record Index(List<Picture> Pictures, IReadOnlyList<SavedDecal> Decals, IReadOnlyDictionary<int, double[]> Grids,
        IReadOnlyDictionary<int, SavedShip>? Ships = null, WorldOrigin? Origin = null, bool Checked = false, bool Unsettled = false,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? LastShip = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyCollection<int>? Suggested = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<Hologram>? Holograms = null);

    /// <summary>See <see cref="HologramDecals"/>. Versions before Phase 7.3 do not know them.</summary>
    /// <param name="Order">A decal by its place in the list of all, or, from -1 down, one of these.</param>
    private sealed record Hologram(int Number, int? Ship, IReadOnlyList<PlannedDecal> Decals, IReadOnlyList<int> Order);

    /// <summary>Those that wait. One that could not be read again must not keep the others from being saved.</summary>
    private static List<HologramDecals> Waiting(SavedWorld world) =>
        world.Holograms.Select(h => h with { Decals = h.Decals.Where(d => d.IsUsable && world.Pictures.ContainsKey(d.Decal.Asset)).ToList() }).Where(h => h.Decals.Count > 0).ToList();

    private static List<Hologram>? Numbered(IReadOnlyList<HologramDecals> waiting, IReadOnlyList<SavedDecal> decals)
    {
        if (waiting.Count == 0)
            return null;
        var all = new Dictionary<object, int>(ReferenceEqualityComparer.Instance);
        for (int i = 0; i < decals.Count; i++)
            all[decals[i].Mark] = i;
        return waiting.Select(h =>
        {
            var own = new Dictionary<object, int>(ReferenceEqualityComparer.Instance);
            for (int i = 0; i < h.Decals.Count; i++)
                own[h.Decals[i].Decal.Mark] = -1 - i;
            return new Hologram(h.Number, h.Ship, h.Decals, h.Order.Select(m => own.TryGetValue(m, out int at) || all.TryGetValue(m, out at) ? at : (int?)null).OfType<int>().ToList());
        }).ToList();
    }

    /// <summary>Whatever makes no sense is left out: the decals that show are more important than those that wait.</summary>
    private static List<HologramDecals> Named(IReadOnlyList<Hologram>? holograms, IReadOnlyList<SavedDecal> all, IReadOnlyDictionary<string, byte[]> pictures) =>
        (from h in holograms ?? []
         where h is { Decals: not null, Order: not null }
         let decals = h.Decals.Where(d => d is { IsUsable: true } && pictures.ContainsKey(d.Decal.Asset)).ToList()
         where decals.Count > 0
         select new HologramDecals(h.Number, h.Ship, decals, h.Order.Select(i =>
             i >= 0 ? (i < all.Count ? all[i]?.Mark : null) : i >= -h.Decals.Count ? h.Decals[-1 - i]?.Decal?.Mark : null).OfType<object>().ToList())).ToList();

    internal static readonly JsonSerializerOptions Json = new() { Converters = { new JsonStringEnumConverter() } };

    /// <summary>Writes only the pictures that a decal shows.</summary>
    public static void Write(Stream output, SavedWorld world)
    {
        List<HologramDecals> waiting = Waiting(world);
        List<string> used = world.Decals.Select(d => d.Asset).Concat(waiting.SelectMany(h => h.Decals).Select(d => d.Decal.Asset)).Distinct().Where(world.Pictures.ContainsKey).ToList();
        byte[] json = JsonSerializer.SerializeToUtf8Bytes(
            new Index(used.Select(id => new Picture(id, world.Pictures[id].Length)).ToList(), world.Decals, world.Grids, world.Ships, world.Origin, true, world.Unsettled,
                world.LastShip, world.Suggested.Count > 0 ? world.Suggested : null, Numbered(waiting, world.Decals)), Json);
        Span<byte> numbers = stackalloc byte[8];
        BinaryPrimitives.WriteInt32LittleEndian(numbers, Version);
        BinaryPrimitives.WriteInt32LittleEndian(numbers[4..], json.Length);
        using var sum = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        Put(output, sum, Magic);
        Put(output, sum, numbers);
        Put(output, sum, json);
        foreach (string id in used)
            Put(output, sum, world.Pictures[id]);
        output.Write(sum.GetHashAndReset());

        static void Put(Stream output, IncrementalHash sum, ReadOnlySpan<byte> part)
        {
            output.Write(part);
            sum.AppendData(part);
        }
    }

    /// <summary>The whole file, read again to be sure that it can be. Throws if not.</summary>
    public static byte[] Make(SavedWorld world, ReadLimits? limits = null)
    {
        using var file = new MemoryStream();
        Write(file, world);
        byte[] bytes = file.ToArray();
        SavedWorld read = Read(bytes, out int skipped, limits);
        return skipped == 0 && read.Decals.Count == world.Decals.Count && read.Holograms.Sum(h => h.Decals.Count) == Waiting(world).Sum(h => h.Decals.Count) ? bytes : throw new ContentException($"{skipped} of {world.Decals.Count} decals could not be read again");
    }

    public static bool IsOtherVersion(byte[] file) =>
        file.Length >= 12 && file.AsSpan(0, 8).SequenceEqual(Magic) && BinaryPrimitives.ReadInt32LittleEndian(file.AsSpan(8)) > Version;

    /// <summary>Throws <see cref="ContentException"/> if this version cannot read all of it.</summary>
    /// <param name="skipped">Decals whose values make no sense.</param>
    /// <param name="limits">With these the checksum is needed too, and nothing is read before it was found right.</param>
    public static SavedWorld Read(byte[] file, out int skipped, ReadLimits? limits = null)
    {
        skipped = 0;
        if (file.Length < 16 || !file.AsSpan(0, 8).SequenceEqual(Magic))
            throw new ContentException("not a decal file");
        int version = BinaryPrimitives.ReadInt32LittleEndian(file.AsSpan(8)), length = BinaryPrimitives.ReadInt32LittleEndian(file.AsSpan(12));
        if (version != Version)
            throw new ContentException($"made by another version of the plugin (format {version}, this one reads {Version})");
        if (length is < 2 or > MaxJson || length > file.Length - 16)
            throw new ContentException("the file is cut off");
        if (limits != null && !IsWhole(file, file.Length - SHA256.HashSizeInBytes))
            throw new ContentException("the file is damaged");
        Index? index;
        try
        {
            if (limits != null && (length > limits.Json || Weight(file.AsSpan(16, length)) > limits.Memory))
                throw new ContentException("there is more in it than is allowed");
            index = JsonSerializer.Deserialize<Index>(file.AsSpan(16, length), Json);
        }
        catch (JsonException ex) { throw new ContentException("the file is damaged", ex); }
        if (index is not { Pictures: not null, Decals: not null, Grids: not null })
            throw new ContentException("the file is damaged");

        var pictures = new Dictionary<string, byte[]>();
        int at = 16 + length;
        foreach (Picture picture in index.Pictures)
        {
            if (picture is not { Id: not null, Length: > 0 and <= MaxPicture } || picture.Length > file.Length - at)
                throw new ContentException("a picture in the file is cut off");
            pictures[picture.Id] = file.AsSpan(at, picture.Length).ToArray();
            at += picture.Length;
        }
        if ((index.Checked || limits != null) && !IsWhole(file, at))
            throw new ContentException("the file is damaged, its checksum is wrong");
        List<SavedDecal> decals = index.Decals.Where(d => d is { IsUsable: true } && pictures.ContainsKey(d.Asset)).ToList();
        skipped = index.Decals.Count - decals.Count;
        return new SavedWorld(decals, index.Grids.Where(g => g.Value is { Length: 3 }).ToDictionary(), pictures)
        {
            Ships = index.Ships?.Where(s => s.Value != null).ToDictionary() ?? [], Unsettled = index.Unsettled, Origin = index.Origin is { Earlier: not null, Name: not null, Folder: not null } origin ? origin : null,
            LastShip = index.LastShip, Suggested = index.Suggested ?? [], Holograms = Named(index.Holograms, index.Decals, pictures),
        };
    }

    /// <summary>Whether the checksum of all that is before it is there, and nothing else after it.</summary>
    private static bool IsWhole(byte[] file, int at) =>
        at >= 0 && file.Length == at + SHA256.HashSizeInBytes && SHA256.HashData(file.AsSpan(0, at)).AsSpan().SequenceEqual(file.AsSpan(at));

    /// <summary>How much memory a description takes once it is read, rather too high: "{}," is a whole decal.</summary>
    private static long Weight(ReadOnlySpan<byte> json)
    {
        var reader = new Utf8JsonReader(json);
        long bytes = 0;
        while (reader.Read())
            bytes += reader.TokenType switch
            {
                JsonTokenType.StartObject => 400, JsonTokenType.StartArray => 48, JsonTokenType.PropertyName => 40, JsonTokenType.String => 32 + 2L * reader.ValueSpan.Length,
                JsonTokenType.EndObject or JsonTokenType.EndArray => 0, _ => 8,
            };
        return bytes;
    }
}
