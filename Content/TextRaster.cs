using static SE2DecalStudio.Content.GdiPlus;

namespace SE2DecalStudio.Content;

/// <summary>
/// Draws text from font outlines, so it is sharp at any resolution. Uses the fonts installed in Windows; characters a
/// font lacks come from others that Windows picks. Slow: never on the game's threads.
/// </summary>
internal static class TextRaster
{
    private const float Em = 100f;                  // layout units per font size
    private const int Pixel = 2, Bold = 1, Italic = 2;
    private const int NoFitBlackBox = 0x4, MeasureTrailingSpaces = 0x800, NoWrap = 0x1000, NoClip = 0x4000;
    private const string EmojiFont = "Segoe UI Emoji";
    private static readonly RectF Everywhere = new(0, 0, 0, 0);

    private static readonly Lazy<string[]> Installed = new(ListFonts);

    /// <summary>Every font that can be used, sorted by name. The first call takes a moment.</summary>
    public static IReadOnlyList<string> Fonts => Installed.Value;

    /// <summary>Decal size in metres and its picture, which is only as wide and high as the visible text.</summary>
    /// <param name="scale">The decal's size compared to what the font size gives. Only decides how fine the picture is.</param>
    public static (Raster Picture, float Width, float Height) Render(TextSpec spec, float scale = 1f) =>
        WithPath(spec, (path, s) => Paint(path, s.Size / Em, scale, s.Color, s.Outline * Em, s.OutlineColor));

    /// <summary>The same as white pictures to be tinted.</summary>
    public static Masks Masks(TextSpec spec, float scale = 1f) => WithPath(spec, (path, s) => PaintMasks(path, s.Size / Em, scale, s.Outline * Em));

    private static T WithPath<T>(TextSpec spec, Func<nint, TextSpec, T> use)
    {
        spec = spec.Clean();
        if (string.IsNullOrWhiteSpace(spec.Text))
            throw new ContentException("Enter some text.");
        Start();

        var release = new Stack<Action>();
        try
        {
            return use(Layout(spec, release), spec);
        }
        finally
        {
            while (release.TryPop(out Action? free))
                free();
        }
    }

    /// <summary>A path with its outline, cut to what is visible.</summary>
    /// <param name="metres">The size of one path unit.</param>
    /// <param name="outline">In path units.</param>
    internal static (Raster Picture, float Width, float Height) Paint(nint path, float metres, float scale, uint color, float outline,
        uint outlineColor)
    {
        var (width, height, pixels, left, top) = Frame(path, metres, scale, outline);
        var bytes = new byte[width * height * 4];
        Draw(bytes, width, height, path, pixels, left, top, color, outline, outlineColor);
        return (new Raster(width, height, bytes), width / pixels * metres, height / pixels * metres);
    }

    /// <summary>No larger than a window needs.</summary>
    internal static Masks PaintMasks(nint path, float metres, float scale, float outline)
    {
        var (width, height, pixels, left, top) = Frame(path, metres, scale, outline);
        float shrink = MathF.Min(1f, MathF.Min((float)ContentBuilder.PreviewWidth / width, (float)ContentBuilder.PreviewHeight / height));
        (width, height, pixels) = (Math.Max(1, (int)(width * shrink)), Math.Max(1, (int)(height * shrink)), pixels * shrink);
        return new Masks(Mask(0xFFFFFFFF, 0f), outline > 0f ? Mask(0, outline) : null);

        Raster Mask(uint fill, float line)
        {
            var bytes = new byte[width * height * 4];
            Draw(bytes, width, height, path, pixels, left, top, fill, line, 0xFFFFFFFF);
            for (int i = 0; i < bytes.Length; i += 4)
                bytes[i] = bytes[i + 1] = bytes[i + 2] = 255;       // also where nothing is, or edges would get dark
            return new Raster(width, height, bytes);
        }
    }

    /// <summary>The picture's size, and where the path goes in it.</summary>
    private static (int Width, int Height, float Pixels, float Left, float Top) Frame(nint path, float metres, float scale, float outline)
    {
        RectF ink = Bounds(path);
        if (!(ink.Width > 0f) || !(ink.Height > 0f))
            throw new ContentException("This text has no visible characters.");
        (ink.X, ink.Y) = (ink.X - outline, ink.Y - outline);
        (ink.Width, ink.Height) = (ink.Width + outline * 2f, ink.Height + outline * 2f);

        var (width, height, pixels) = Resolution(ink.Width, ink.Height, metres * scale);
        // The picture is a little larger than the text; put the text in its middle.
        return (width, height, pixels, (width / pixels - ink.Width) * 0.5f - ink.X, (height / pixels - ink.Height) * 0.5f - ink.Y);
    }

    /// <summary>Exactly around what is visible. Without making lines of the curves first, their handles count too.</summary>
    internal static RectF Bounds(nint path)
    {
        Check(GdipClonePath(path, out nint copy));
        try
        {
            Check(GdipFlattenPath(copy, 0, 0.01f));
            Check(GdipGetPathWorldBounds(copy, out RectF bounds, 0, 0));
            return bounds;
        }
        finally { GdipDeletePath(copy); }
    }

    /// <summary>
    /// At least 2 pixels per mm up to 4 m, where the limit for pictures is reached: in steps of 2, so that small changes of size keep the picture. Sides are multiples of 4, or what can be
    /// compressed if it is large, with a transparent edge of at least 2 pixels.
    /// </summary>
    internal static (int Width, int Height, float PixelsPerUnit) Resolution(float width, float height, float metresPerUnit)
    {
        const int edge = 4;
        double longest = Math.Max(width, height), side = Side(longest * metresPerUnit);
        side = Math.Min(side, longest * Math.Sqrt(0.97 * MaxDrawn / ((double)width * height)));     // less for the edge
        double pixels = (side - edge - 4) / longest;    // 4: room for rounding up
        (int w, int h) = (Up(width * pixels), Up(height * pixels));
        if (!Raster.IsUsable(w, h))
            (w, h) = Dds.Compressible(w, h);
        return (w, h, (float)pixels);

        static int Up(double value) => ((int)Math.Ceiling(value) + edge + 3) / 4 * 4;
    }

    /// <summary>Pixels of a drawn picture: 21 MB on the graphics card.</summary>
    internal const int MaxDrawn = 4096 * 4096;

    /// <summary>How many pixels the longer side of a text decal should have. Only a change of this needs a new picture.</summary>
    /// <param name="metres">The longer side of the decal.</param>
    public static int Side(double metres) =>
        (int)Math.Min(Math.Pow(2, Math.Ceiling(Math.Log2(Math.Max(metres * 2000.0, 256.0)))), Raster.MaxSide);

    private static nint Layout(TextSpec spec, Stack<Action> release)
    {
        nint main = Family(spec.Font, release) is var found and not 0 ? found
            : Family("Arial", release) is var arial and not 0 ? arial
            : throw new ContentException($"The font \"{spec.Font}\" is not installed.");
        nint emoji = Family(EmojiFont, release);
        int style = Style(main, (spec.Bold ? Bold : 0) | (spec.Italic ? Italic : 0));
        Check(GdipGetEmHeight(main, style, out ushort em));
        Check(GdipGetLineSpacing(main, style, out ushort spacing));
        float lineHeight = Em * spacing / Math.Max((ushort)1, em);

        Check(GdipCreatePath(1, out nint path));        // 1 = winding: overlapping letters do not cut holes
        release.Push(() => GdipDeletePath(path));
        Check(GdipStringFormatGetGenericTypographic(out nint typographic));     // no margin around each piece of text
        Check(GdipCloneStringFormat(typographic, out nint format));
        release.Push(() => GdipDeleteStringFormat(format));
        Check(GdipSetStringFormatFlags(format, NoFitBlackBox | MeasureTrailingSpaces | NoWrap | NoClip));
        Check(GdipCreateBitmapFromScan0(1, 1, 0, 0x26200A, 0, out nint dot));
        release.Push(() => GdipDisposeImage(dot));
        Check(GdipGetImageGraphicsContext(dot, out nint ruler));
        release.Push(() => GdipDeleteGraphics(ruler));
        nint mainFont = Font(main, style), emojiFont = emoji == 0 ? 0 : Font(emoji, 0);
        // Some fonts have a lot of empty space in every line. What counts is how high the letters are, and that lines
        // do not touch: only a line with accents on capitals below one with long letters needs more.
        string[] lines = spec.Text.Split('\n');
        if (lines.Length > 1 && Ink("Hgjpq") is { Height: > Em * 0.3f } letters)
        {
            float needed = letters.Height * 1.15f;
            RectF above = Ink(lines[0]);
            foreach (string line in lines.Skip(1))
            {
                RectF below = Ink(line);
                if (above.Height > 0f && below.Height > 0f)
                    needed = MathF.Max(needed, above.Y + above.Height - below.Y + Em * 0.08f);
                above = below;
            }
            lineHeight = MathF.Min(lineHeight, needed);
        }

        float y = 0f;
        foreach (string line in lines)
        {
            var runs = Runs(line, emoji != 0).Select(r => (r.Text, r.Emoji, Width: Measure(r.Text, r.Emoji ? emojiFont : mainFont))).ToList();
            float x = -runs.Sum(r => r.Width) * (spec.Align switch { TextAlign.Left => 0f, TextAlign.Right => 1f, _ => 0.5f });
            foreach (var (text, isEmoji, width) in runs)
            {
                if (text.Length > 0)
                    Check(GdipAddPathString(path, text, text.Length, isEmoji ? emoji : main, isEmoji ? 0 : style, Em, new RectF(x, y, 0, 0), format));
                x += width;
            }
            y += lineHeight;
        }
        return path;

        RectF Ink(string text)
        {
            Check(GdipCreatePath(1, out nint measured));
            try
            {
                if (text.Length > 0)
                    Check(GdipAddPathString(measured, text, text.Length, main, style, Em, Everywhere, format));
                return string.IsNullOrWhiteSpace(text) ? default : Bounds(measured);
            }
            finally { GdipDeletePath(measured); }
        }

        nint Font(nint family, int fontStyle)
        {
            Check(GdipCreateFont(family, Em, fontStyle, Pixel, out nint font));
            release.Push(() => GdipDeleteFont(font));
            return font;
        }

        float Measure(string text, nint font)
        {
            if (text.Length == 0)
                return 0f;
            Check(GdipMeasureString(ruler, text, text.Length, font, Everywhere, format, out RectF bounds, 0, 0));
            return bounds.Width;
        }
    }

    /// <summary>Splits a line where emoji begin and end: most fonts have none, and Windows does not replace them.</summary>
    internal static List<(string Text, bool Emoji)> Runs(string line, bool split)
    {
        var runs = new List<(string, bool)>();
        int start = 0;
        bool current = false;
        for (int i = 0; split && i < line.Length;)
        {
            bool pair = char.IsHighSurrogate(line[i]) && i + 1 < line.Length && char.IsLowSurrogate(line[i + 1]);
            int code = pair ? char.ConvertToUtf32(line[i], line[i + 1]) : line[i];
            bool joins = code is 0x200D or 0xFE0F or 0x20E3;        // glue between emoji: stays in its run
            bool emoji = joins ? current : code is >= 0x1F000 and <= 0x1FAFF;
            if (emoji != current)
            {
                if (i > start)
                    runs.Add((line[start..i], current));
                (start, current) = (i, emoji);
            }
            i += pair ? 2 : 1;
        }
        if (start < line.Length)
            runs.Add((line[start..], current));
        return runs;
    }

    internal static unsafe void Draw(byte[] bytes, int width, int height, nint path, float pixels, float left, float top,
        uint color, float outline, uint outlineColor)
    {
        fixed (byte* memory = bytes)
        {
            Check(GdipCreateBitmapFromScan0(width, height, width * 4, 0x26200A, (nint)memory, out nint bitmap));    // 32 bit ARGB
            nint graphics = 0, pen = 0, brush = 0;
            try
            {
                Check(GdipGetImageGraphicsContext(bitmap, out graphics));
                Check(GdipSetSmoothingMode(graphics, 5));       // 8 x 8 samples per pixel
                Check(GdipSetPixelOffsetMode(graphics, 4));     // pixel centres at .5
                Check(GdipScaleWorldTransform(graphics, pixels, pixels, 0));
                Check(GdipTranslateWorldTransform(graphics, left, top, 0));
                if (outline > 0f)
                {
                    Check(GdipCreatePen1(outlineColor, outline * 2f, 0, out pen));     // half of it is under the letters
                    Check(GdipSetPenLineJoin(pen, 2));          // round
                    Check(GdipDrawPath(graphics, pen, path));
                }
                Check(GdipCreateSolidFill(color, out brush));
                Check(GdipFillPath(graphics, brush, path));
            }
            finally
            {
                if (pen != 0) GdipDeletePen(pen);
                if (brush != 0) GdipDeleteBrush(brush);
                if (graphics != 0) GdipDeleteGraphics(graphics);
                GdipDisposeImage(bitmap);
            }
        }
        for (int i = 0; i < bytes.Length; i += 4)
            (bytes[i], bytes[i + 2]) = (bytes[i + 2], bytes[i]);    // GDI+ has blue first
    }

    /// <summary>0 if there is no such font.</summary>
    private static nint Family(string name, Stack<Action> release)
    {
        if (GdipCreateFontFamilyFromName(name, 0, out nint family) != 0)
            return 0;
        release.Push(() => GdipDeleteFontFamily(family));
        return family;
    }

    /// <summary>Some fonts exist only as bold, or have no italic.</summary>
    private static int Style(nint family, int wanted)
    {
        foreach (int style in (int[])[wanted, wanted & Bold, wanted & Italic, 0, Bold, Italic, Bold | Italic])
            if (GdipIsStyleAvailable(family, style, out int available) == 0 && available != 0)
                return style;
        return wanted;
    }

    private static unsafe string[] ListFonts()
    {
        Start();
        Check(GdipNewInstalledFontCollection(out nint collection));
        Check(GdipGetFontCollectionFamilyCount(collection, out int count));
        var families = new nint[count];
        Check(GdipGetFontCollectionFamilyList(collection, count, families, out int found));
        var names = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        char* name = stackalloc char[33];
        for (int i = 0; i < found; i++)
            if (GdipGetFamilyName(families[i], name, 0) == 0 && new string(name) is { Length: > 0 } text && text[0] != '@')
                names.Add(text);
        return [.. names];
    }
}
