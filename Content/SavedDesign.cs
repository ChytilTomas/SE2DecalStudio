using System.Text.Json;
using System.Text.Json.Serialization;

namespace SE2DecalStudio.Content;

/// <summary>A text or an icon that the player saved in the library, with its size, so that it can be placed or edited again.</summary>
internal sealed record SavedDesign
{
    public const string Extension = ".decal";
    private const int MaxFile = 64 * 1024;
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };

    public TextSpec? Text { get; init; }
    public IconSpec? Icon { get; init; }
    /// <summary>In metres.</summary>
    public float Width { get; init; }
    public float Height { get; init; }
    /// <summary>How much larger than its own size that is. Only decides how fine the picture is.</summary>
    public float Scale { get; init; } = 1f;

    public byte[] ToBytes() => JsonSerializer.SerializeToUtf8Bytes(this, Json);

    /// <summary>Throws <see cref="ContentException"/> with a reason for the player.</summary>
    public static SavedDesign Load(string path)
    {
        try
        {
            var file = new FileInfo(path);
            if (!file.Exists)
                throw new ContentException("The file does not exist.");
            if (file.Length <= MaxFile && JsonSerializer.Deserialize<SavedDesign>(File.ReadAllBytes(path), Json) is { } design
                && (design.Text != null) != (design.Icon != null)
                && design.Width is > 0f and <= 1000f && design.Height is > 0f and <= 1000f && design.Scale is > 0f and <= 1000f)
                return design;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            throw new ContentException("This decal cannot be read.", ex);
        }
        throw new ContentException("This decal cannot be read.");
    }

    /// <summary>For lists. A picture file works as well.</summary>
    public static Raster Thumbnail(string path, int width, int height)
    {
        if (!path.EndsWith(Extension, StringComparison.OrdinalIgnoreCase))
            return ImageImport.Load(path, out _).Shrunk(width, height);
        SavedDesign design = Load(path);
        return (design.Text != null ? TextRaster.Render(design.Text, 0.01f).Picture : IconRaster.Render(design.Icon!, 0.01f).Picture).Shrunk(width, height);
    }
}
