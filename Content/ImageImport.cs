using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats.Png;
using SixLabors.ImageSharp.PixelFormats;

namespace SE2DecalStudio.Content;

/// <summary>A reason the player can read and act on.</summary>
internal sealed class ContentException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>Reads and checks a PNG chosen by the player. Slow: never on the game's threads.</summary>
internal static class ImageImport
{
    private const long MaxFile = 64L << 20;
    private const int MaxSourceSide = 16384;
    private const long MaxSourcePixels = 64L << 20;     // 256 MB while decoding

    /// <summary>For a picture as it is stored: so that a blueprint can hold it, see BlueprintDecals.</summary>
    public const int MaxStored = 48 << 20;

    /// <summary>Throws <see cref="ContentException"/>. Pictures over the size limit are made smaller.</summary>
    /// <param name="note">What was changed, or null.</param>
    public static Raster Load(string path, out string? note)
    {
        (Raster picture, note) = Decode(FileOf(path), 1.0);
        return picture;
    }

    /// <summary>The same, with the file that it is kept as: the player's own without anything that is not the picture, if nothing had to be changed.</summary>
    public static (Raster Picture, byte[] Png, string? Note) Read(string path)
    {
        byte[] file = FileOf(path);
        // Always from the file: a picture that was made smaller once must not be made smaller again.
        for (double scale = 1.0; ;)
        {
            (Raster picture, string? note) = Decode(file, scale);
            byte[] png = note == null && PngFile.Plain(file) is { Length: <= MaxStored } own && PngFile.SizeOf(own) == (picture.Width, picture.Height)
                // What was taken out may have said how to turn or colour it.
                && (own.Length == file.Length || Decode(own, 1.0).Picture.Id == picture.Id) ? own : picture.ToPng();
            if (png.Length <= MaxStored)
                return (picture, png, note);
            scale *= Math.Sqrt((double)MaxStored / png.Length) * 0.97;
        }
    }

    private static byte[] FileOf(string path)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists)
                throw new ContentException("The file does not exist.");
            if (info.Length > MaxFile)
                throw new ContentException($"The file is too large ({info.Length >> 20} MB, at most {MaxFile >> 20} MB).");
            return File.ReadAllBytes(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            throw new ContentException("The file cannot be read.", ex);
        }
    }

    public static Raster Decode(byte[] file, out string? note)
    {
        (Raster picture, note) = Decode(file, 1.0);
        return picture;
    }

    /// <param name="scale">1: as large as it may be.</param>
    private static (Raster Picture, string? Note) Decode(byte[] file, double scale)
    {
        string? note = null;
        try
        {
            // The size is in the header: check it before the memory for the pixels is used.
            IImageInfo? info = Image.Identify(file, out var format);
            if (info == null || format is not PngFormat)
                throw new ContentException("This is not a PNG file.");
            if (info.Width > MaxSourceSide || info.Height > MaxSourceSide || (long)info.Width * info.Height > MaxSourcePixels)
                throw new ContentException($"The picture is too large ({info.Width} x {info.Height}).");

            using Image<Rgba32> image = Image.Load<Rgba32>(file);
            var (width, height) = Fit(image.Width, image.Height);
            (width, height) = (Math.Max(1, (int)(width * scale)), Math.Max(1, (int)(height * scale)));
            if (width != image.Width || height != image.Height)
            {
                note = $"Made smaller: {image.Width} x {image.Height} to {width} x {height}";
                Raster.Resize(image, width, height);
            }
            var raster = Raster.From(image);
            return raster.Visible ? (raster, note) : throw new ContentException("The picture is completely transparent.");
        }
        catch (Exception ex) when (ex is ImageFormatException or NotSupportedException or IndexOutOfRangeException
                                       or EndOfStreamException or InvalidDataException or ArgumentException or OverflowException
                                       or NullReferenceException or SixLabors.ImageSharp.Memory.InvalidMemoryOperationException or OutOfMemoryException)
        {
            throw new ContentException("The PNG file is damaged or uses a format that is not supported.", ex);
        }
    }

    /// <summary>The largest size within the limits with the same shape.</summary>
    internal static (int Width, int Height) Fit(int width, int height)
    {
        double scale = Math.Min(1.0, Math.Min((double)Raster.MaxSide / Math.Max(width, height), Math.Sqrt((double)Raster.MaxPixels / ((long)width * height))));
        return scale >= 1.0 ? (width, height) : (Math.Max(1, (int)(width * scale)), Math.Max(1, (int)(height * scale)));
    }
}
