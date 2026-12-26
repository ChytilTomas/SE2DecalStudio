using System.IO.Compression;

namespace SE2DecalStudio.Content;

/// <param name="Id">Its name in the pack, for example "rocket-launch".</param>
/// <param name="Path">An SVG path in a 24 x 24 box.</param>
internal sealed record Icon(string Id, string[] Words, string[] OtherWords, string Path)
{
    public string Name { get; } = char.ToUpperInvariant(Id[0]) + Id[1..].Replace('-', ' ');
}

/// <summary>The icons that come with the plugin: Material Design Icons (Apache 2.0), made by tools\make-icons.py. Any thread.</summary>
internal static class IconPack
{
    private const string Resource = "SE2DecalStudio.Assets.icons.txt.gz";

    // What suits a ship, shown first.
    private static readonly string[] First =
        ("star skull rocket-launch shield-star alert radioactive biohazard target sword-cross crown pirate ufo rocket fire lightning-bolt atom "
         + "hexagon circle triangle square shield arrow-up-bold chevron-triple-up crosshairs earth orbit satellite-variant space-station robot "
         + "airplane anchor medal flag cross medical-bag wrench cog hammer fuel battery key eye paw cat bird spider snake heart flower snowflake "
         + "weather-sunny moon-waning-crescent chess-knight fleur-de-lis space-invaders numeric-0 numeric-1 numeric-2 numeric-3 numeric-4 numeric-5 "
         + "numeric-6 numeric-7 numeric-8 numeric-9").Split(' ');

    private static readonly Lazy<Icon[]> Loaded = new(Load);
    private static readonly Lazy<Dictionary<string, Icon>> ById = new(() => Loaded.Value.ToDictionary(i => i.Id));

    /// <summary>The first use takes a moment.</summary>
    public static IReadOnlyList<Icon> All => Loaded.Value;

    public static Icon? Find(string id) => ById.Value.GetValueOrDefault(id);

    /// <summary>Icons whose name, other names or category have every word, or the beginning of it. Best matches first.</summary>
    public static IReadOnlyList<Icon> Search(string text)
    {
        string[] words = Split(text);
        if (words.Length == 0)
            return All;
        return All.Select(icon => (Icon: icon, Rank: Rank(icon, words))).Where(m => m.Rank < int.MaxValue).OrderBy(m => m.Rank)
            .Select(m => m.Icon).ToList();
    }

    /// <summary>Lower is better; MaxValue is no match.</summary>
    private static int Rank(Icon icon, string[] words)
    {
        int rank = icon.Words.Length;       // "star" before "star-circle-outline"
        foreach (string word in words)
        {
            int own = Array.FindIndex(icon.Words, w => w == word);
            if (own >= 0)
                rank += own == 0 ? 0 : 10;
            else if (icon.Words.Any(w => w.StartsWith(word, StringComparison.Ordinal)))
                rank += 20;
            else if (icon.OtherWords.Any(w => w.StartsWith(word, StringComparison.Ordinal)))
                rank += 40;
            else
                return int.MaxValue;
        }
        return rank;
    }

    private static string[] Split(string text) =>
        text.ToLowerInvariant().Split([' ', '-', ',', '/', '+'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static Icon[] Load()
    {
        using Stream stream = typeof(IconPack).Assembly.GetManifestResourceStream(Resource)
            ?? throw new InvalidOperationException($"embedded resource {Resource} missing");
        using var reader = new StreamReader(new GZipStream(stream, CompressionMode.Decompress));
        Icon[] icons = reader.ReadToEnd().Split('\n').Select(line => line.Split('\t'))
            .Select(f => new Icon(f[0], Split(f[0]), Split(f[1] + "," + f[2]), f[3])).ToArray();
        var order = First.Select((id, i) => (id, i)).ToDictionary(p => p.id, p => p.i);
        return [.. icons.OrderBy(i => order.GetValueOrDefault(i.Id, int.MaxValue)).ThenBy(i => i.Id, StringComparer.Ordinal)];
    }
}

/// <summary>What the player chose for an icon decal. Kept with the decal, so that it can be edited later.</summary>
internal sealed record IconSpec
{
    public string Id { get; init; } = "star";
    public uint Color { get; init; } = 0xFFFFFFFF;          // ARGB
    /// <summary>Outline thickness as a part of the icon's height; 0 = none.</summary>
    public float Outline { get; init; }
    public uint OutlineColor { get; init; } = 0xFF000000;

    public IconSpec Clean() => this with { Outline = float.IsFinite(Outline) ? Math.Clamp(Outline, 0f, TextSpec.MaxOutline) : 0f };
}
