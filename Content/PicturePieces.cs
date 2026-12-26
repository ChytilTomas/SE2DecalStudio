using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Numerics;

namespace SE2DecalStudio.Content;

/// <summary>The part of a box that a texture covers, in fractions of the box, -0.5..0.5, y up. It can reach a little beyond the box, where the texture is empty.</summary>
internal readonly record struct PictureArea(float X1, float Y1, float X2, float Y2)
{
    public Vector2 Middle => new((X1 + X2) / 2f, (Y1 + Y2) / 2f);
    public Vector2 Size => new(X2 - X1, Y2 - Y1);
}

/// <summary>
/// Cuts the textures for the boxes of a decal out of its picture. Each holds only the part that its box shows, and the box is made that much smaller. So all sides of a
/// hull show the picture as sharp as it is, where a texture with the whole picture for each of them would need many times the memory. Always made from the picture
/// itself. Any thread; slow except for <see cref="Plan"/>.
/// </summary>
internal static class PicturePieces
{
    /// <summary>What to make for one box.</summary>
    /// <param name="Scale">Of the picture's own sharpness.</param>
    /// <param name="Full">The size that a texture for the whole box would have.</param>
    /// <param name="Part">What is made of it, without the border of its texture.</param>
    /// <param name="Compress">See <see cref="Dds"/>.</param>
    public readonly record struct Piece(double Scale, (int Width, int Height) Full, Texels Part, bool Compress)
    {
        /// <summary>Of its texture.</summary>
        public PictureArea Area
        {
            get
            {
                (int width, int height) = Dds.Framed(Part.Width, Part.Height, Compress);
                int left = Part.X - Dds.Border, top = Part.Y - Dds.Border;
                return new((float)left / Full.Width - 0.5f, 0.5f - (float)(top + height) / Full.Height, (float)(left + width) / Full.Width - 0.5f, 0.5f - (float)top / Full.Height);
            }
        }
    }

    /// <summary>Pixels of all pieces of one decal together. 43 MB on the graphics card and quickly made; and 6 MB.</summary>
    public const long Usual = 1L << 23, Few = 1L << 20;

    /// <summary>The same in full quality. For a large picture the pieces are compressed: 21 to 128 MB, half as much again as the picture itself.</summary>
    public static long Budget(long pixels) => pixels <= Dds.MaxExact ? Usual : pixels * 3 / 2;

    /// <summary>Bytes on the graphics card for the pieces of one decal, at the most.</summary>
    /// <param name="pixels">Of its picture.</param>
    public static long Memory(int boxes, long pixels) => Math.Min(boxes * pixels, Budget(pixels)) * (pixels <= Dds.MaxExact ? 4 : 1) * 4 / 3;

    /// <summary>Everything, for a box that is not masked.</summary>
    public static readonly (float, float, float, float) All = (-0.5f, -0.5f, 0.5f, 0.5f);

    /// <summary>For each box what to make, all equally sharp. Quick.</summary>
    /// <param name="boxes">What each shows at the most, in fractions of the picture, see <see cref="CoverageMap{TBlock}.Extents"/>, and how the picture lies in it.</param>
    /// <param name="budget">See <see cref="Usual"/> and <see cref="Budget"/>.</param>
    public static Piece[] Plan(int width, int height, IReadOnlyList<((float X1, float Y1, float X2, float Y2) Shows, PictureSkew? Skew)> boxes, long budget)
    {
        bool compress = false;
        double pixels = boxes.Sum(b => Of(b.Shows, b.Skew, 1.0) is var p ? (double)p.Part.Width * p.Part.Height : 0);
        double scale = Math.Min(1.0, Math.Sqrt(budget / Math.Max(pixels, 1)));
        compress = pixels * scale * scale > Usual * 1.01;
        return boxes.Select(b => Of(b.Shows, b.Skew, scale)).ToArray();

        Piece Of((float X1, float Y1, float X2, float Y2) shows, PictureSkew? skew, double scale)
        {
            // Across and down the box as many pixels as the picture has on that way.
            (double wide, double high) = skew is { } s ? (Way(s.XX, s.YX), Way(s.XY, s.YY)) : (width, height);
            double fit = Math.Min(scale, Math.Min(Raster.MaxSide / wide, Raster.MaxSide / high));
            (int Width, int Height) full = (Math.Max(1, (int)Math.Round(wide * fit)), Math.Max(1, (int)Math.Round(high * fit)));
            Vector2 min = new(shows.X1, shows.Y1), max = new(shows.X2, shows.Y2);
            if (skew is { } lies)
            {
                Vector2[] corners = [lies.ToBox(min), lies.ToBox(new(max.X, min.Y)), lies.ToBox(max), lies.ToBox(new(min.X, max.Y))];
                (min, max) = (corners.Aggregate(Vector2.Min), corners.Aggregate(Vector2.Max));
            }
            int left = Pixel(min.X, full.Width, false), right = Pixel(max.X, full.Width, true), top = Pixel(-max.Y, full.Height, false), bottom = Pixel(-min.Y, full.Height, true);
            return new(fit, full, new(left, top, Math.Max(right - left, 1), Math.Max(bottom - top, 1)), compress);
        }

        double Way(float x, float y) => Math.Max(Math.Sqrt((double)x * x * width * width + (double)y * y * height * height), 1);

        // One more on each side: the card mixes a pixel with the next.
        static int Pixel(float at, int side, bool end) => end ? Math.Min((int)Math.Ceiling((Math.Clamp(at, -0.5f, 0.5f) + 0.5) * side) + 1, side) : Math.Max((int)Math.Floor((Math.Clamp(at, -0.5f, 0.5f) + 0.5) * side) - 1, 0);
    }

    /// <summary>The same for what <see cref="Make"/> would make the same picture of.</summary>
    public static string Key(DecalAsset asset, CutMap cuts, bool smooth, PictureSkew? skew, Piece piece)
    {
        using var sum = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        sum.AppendData(Encoding.UTF8.GetBytes(FormattableString.Invariant($"{asset.Id} {smooth} {piece.Scale:R} {piece.Full} {piece.Part.X} {piece.Part.Y} {piece.Part.Width} {piece.Part.Height} {piece.Compress} ")));
        if (skew is { } lies)
            sum.AppendData(MemoryMarshal.AsBytes(lies.Save().AsSpan()));
        sum.AppendData([0]);
        cuts.AddTo(sum);
        return Convert.ToHexStringLower(sum.GetHashAndReset());
    }

    /// <summary>The picture in the sharpness of a piece: itself, or made smaller.</summary>
    public static Raster Source(DecalAsset asset, double scale) => PictureStore.Get(asset, scale);

    /// <param name="source">See <see cref="Source"/>.</param>
    /// <param name="smooth">For an edge that is not hidden by the end of a block.</param>
    public static Raster Make(Raster source, CutMap cuts, bool smooth, PictureSkew? skew, Piece piece)
    {
        if (skew is not { } lies)
            return Cut(source, cuts, smooth, piece.Part);
        // First what is needed of the picture, then that as it lies in the box.
        Texels part = piece.Part;
        Vector2 min = new(float.MaxValue), max = new(float.MinValue);
        foreach (var (x, y) in new[] { (part.X, part.Y), (part.X + part.Width, part.Y), (part.X, part.Y + part.Height), (part.X + part.Width, part.Y + part.Height) })
        {
            Vector2 p = At(x, y);
            (min, max) = (Vector2.Min(min, p), Vector2.Max(max, p));
        }
        int left = (int)Math.Clamp(MathF.Floor(min.X) - 2, 0, source.Width - 1), top = (int)Math.Clamp(MathF.Floor(min.Y) - 2, 0, source.Height - 1);
        int right = (int)Math.Clamp(MathF.Ceiling(max.X) + 2, left + 1, source.Width), bottom = (int)Math.Clamp(MathF.Ceiling(max.Y) + 2, top + 1, source.Height);
        var needed = new Texels(left, top, right - left, bottom - top);
        byte[] flat = Pixels(source, cuts, smooth, needed);
        var pixels = new byte[part.Width * part.Height * 4];
        Crew.For(part.Height, row =>
        {
            for (int column = 0; column < part.Width; column++)
            {
                Vector2 p = At(part.X + column + 0.5f, part.Y + row + 0.5f) - new Vector2(left + 0.5f, top + 0.5f);
                Raster.Sample(flat, needed.Width, needed.Height, p.X, p.Y, pixels.AsSpan((row * part.Width + column) * 4, 4));
            }
        });
        return new Raster(part.Width, part.Height, pixels);

        // From pixels of the box to pixels of the picture.
        Vector2 At(float x, float y)
        {
            Vector2 p = lies.ToPicture(new(x / piece.Full.Width - 0.5f, 0.5f - y / piece.Full.Height));
            return new((p.X + 0.5f) * source.Width, (0.5f - p.Y) * source.Height);
        }
    }

    private static Raster Cut(Raster source, CutMap cuts, bool smooth, Texels part) => new(part.Width, part.Height, Pixels(source, cuts, smooth, part));

    private static byte[] Pixels(Raster source, CutMap cuts, bool smooth, Texels part)
    {
        var pixels = new byte[part.Width * part.Height * 4];
        const int Together = 256;       // rows
        Crew.For((part.Height + Together - 1) / Together, strip =>
        {
            int first = strip * Together, rows = Math.Min(Together, part.Height - first), across = Math.Min(part.Width, source.Width - part.X);
            var own = new Texels(part.X, part.Y + first, part.Width, rows);
            bool[] cut = cuts.Texels(source.Width, source.Height, smooth, own);
            byte[]? left = cuts.Faded(source.Width, source.Height, own);
            for (int row = 0; row < rows; row++)
            {
                int y = own.Y + row, to = (first + row) * part.Width * 4;
                bool beyond = y >= source.Height;
                source.Pixels.AsSpan((Math.Min(y, source.Height - 1) * source.Width + part.X) * 4, across * 4).CopyTo(pixels.AsSpan(to));
                for (int x = 0; x < part.Width; x++)
                {
                    int at = to + x * 4, i = row * part.Width + x;
                    if (beyond || x >= across || cut[i])
                        pixels[at + 3] = 0;
                    else if (left != null)
                        pixels[at + 3] = (byte)((pixels[at + 3] * left[i] + 127) / 255);
                }
            }
        });
        return pixels;
    }
}
