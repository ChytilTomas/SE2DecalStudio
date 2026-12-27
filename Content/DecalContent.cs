namespace SE2DecalStudio.Content;

/// <summary>Symbol: only in worlds saved while Phase 4 was being tested.</summary>
internal enum ContentKind { Symbol, Text, Image, Icon }

/// <summary>
/// What a decal shows. Every kind ends up as a picture, so preview, placing and saving treat them all alike and a
/// saved text looks the same on a PC without its font.
/// </summary>
/// <param name="Text">Only for text: what it was made from.</param>
/// <param name="Icon">Only for icons: the same.</param>
/// <param name="Width">Size in metres before the player scales it.</param>
/// <param name="Scale">For text and icons: the scale its picture was drawn for.</param>
internal sealed record DecalContent(ContentKind Kind, DecalAsset Asset, TextSpec? Text, string Name, float Width, float Height, float Scale = 1f, IconSpec? Icon = null)
{
    /// <summary>Drawn from outlines, so it can be drawn again in any size.</summary>
    public bool Drawn => Text != null || Icon != null;
}

/// <summary>What the player asked for. Exactly one source is set.</summary>
internal sealed record ContentRequest
{
    public TextSpec? Text { get; init; }
    public IconSpec? Icon { get; init; }
    /// <summary>For text and icons: how much larger than its own size the decal is shown.</summary>
    public float Scale { get; init; } = 1f;
    /// <summary>The size in metres to start with, or null for its own size, or for the size it has now if it is only drawn again.</summary>
    public (float Width, float Height)? Size { get; init; }
    /// <summary>For text and icons: find the <see cref="Scale"/> that belongs to <see cref="Size"/>.</summary>
    public bool Fit { get; init; }
    /// <summary>A PNG or JPG anywhere, or a <see cref="SavedDesign"/> in the library.</summary>
    public string? ImagePath { get; init; }
    /// <summary>For text and icons that are drawn again: where in the library they came from.</summary>
    public string? LibraryPath { get; init; }
    /// <summary>For the same: it came from the library, even if its file is gone by now.</summary>
    public bool Library { get; init; }
    /// <summary>The library folder for a picture that is not in the library yet, or null.</summary>
    public string? Folder { get; init; }
    /// <summary>Content that was made before, for example a picture whose file may be gone by now. Together with <see cref="Text"/> or
    /// <see cref="Icon"/>: that is what it shows, and it can be changed.</summary>
    public DecalContent? Existing { get; init; }

    /// <summary>The main colour (ARGB) of text or an icon; null for anything that has its own colours.</summary>
    public uint? Color => Text?.Color ?? Icon?.Color;

    /// <summary>The same text or icon in another colour, so it has to be drawn. The outline and how transparent it is stay.</summary>
    public ContentRequest InColor(uint rgb)
    {
        uint argb = ((Color ?? 0) & 0xFF000000) | (rgb & 0xFFFFFF);
        return this with { Existing = null, Text = Text is { } text ? text with { Color = argb } : null, Icon = Icon is { } icon ? icon with { Color = argb } : null };
    }

    /// <summary>What a placed decal shows, in its size. Text and icons can be changed again; a picture is the one kept with the decal.</summary>
    public static ContentRequest For(SavedDecal decal, DecalAsset asset)
    {
        (float Width, float Height) size = decal.Picture is [var w, var h] ? (w, h) : (decal.Size[0], decal.Size[1]);
        if (decal.Text != null || decal.Icon != null)
            return new ContentRequest { Text = decal.Text, Icon = decal.Text == null ? decal.Icon : null, Size = size, Fit = true };
        var (width, height) = ContentBuilder.NaturalSize(asset.Width, asset.Height);
        return new ContentRequest { Existing = new DecalContent(decal.Kind, asset, null, decal.Name, width, height), Size = size };
    }

    /// <summary>What a placed decal shows, to change that decal: until something about its text or icon is changed it keeps its picture, also on a PC without the font.</summary>
    public static ContentRequest ForEdit(SavedDecal decal, DecalAsset asset)
    {
        ContentRequest request = For(decal, asset);
        return request.Existing != null ? request : request with { Existing = new DecalContent(decal.Kind, asset, request.Text, decal.Name, 1f, 1f, 1f, request.Icon) };
    }

    /// <summary>Not something that is being edited.</summary>
    public bool FromLibrary => Library || (Existing != null && Text == null && Icon == null) || ImagePath != null || LibraryPath != null;
}

/// <summary>Content with everything the preview and the window need.</summary>
/// <param name="Bad">The picture for a preview that cannot be placed.</param>
/// <param name="Preview">The picture as the window shows it.</param>
/// <param name="Note">Something the player should know, or null.</param>
/// <param name="LibraryPath">Where the library keeps it, if it came from a file.</param>
/// <param name="Size">The size to start with, see <see cref="ContentRequest.Size"/>.</param>
/// <param name="FromLibrary">Not something that is being edited.</param>
internal sealed record PreparedContent(DecalContent Content, string Bad, Raster Preview, string? Note, string? LibraryPath = null, (float Width, float Height)? Size = null, bool FromLibrary = false, Masks? Masks = null);

/// <summary>Text or an icon in white, one picture per colour, so that a window can show it in any colour at once. The outline is below.</summary>
internal sealed record Masks(Raster Fill, Raster? Outline);

internal static class ContentBuilder
{
    public const int PreviewWidth = 1600, PreviewHeight = 1000;
    private const int BadSide = 512;

    /// <summary>Slow. Throws <see cref="ContentException"/> with a reason for the player.</summary>
    /// <param name="write">Makes the texture file of a picture, unless there is one.</param>
    /// <param name="library">Keeps every picture that came from a file, or null.</param>
    public static PreparedContent Build(ContentRequest request, Action<Raster> write, PictureLibrary? library = null)
    {
        string? note = null, kept = request.LibraryPath;
        bool fromLibrary = request.FromLibrary;
        if (request.ImagePath is { } file && file.EndsWith(SavedDesign.Extension, StringComparison.OrdinalIgnoreCase))
        {
            SavedDesign design = SavedDesign.Load(file);
            kept = file;
            request = new ContentRequest { Text = design.Text, Icon = design.Icon, Scale = design.Scale, Size = (design.Width, design.Height) };
        }
        if (request is { Fit: true, Size: var (wide, high) })
        {
            var (_, width, height) = request.Text is { } text ? TextRaster.Render(text.Clean(), 1f) : IconRaster.Render(request.Icon!.Clean(), 1f);
            float scale = MathF.Max(wide / width, high / height);
            request = request with { Scale = scale, Existing = request.Existing is { } own ? own with { Width = width, Height = height, Scale = scale } : null };
        }
        Raster picture;
        DecalContent content;
        Masks? masks = null;
        if (request.Existing is { } existing)
            (content, picture) = (existing, PictureStore.Get(existing.Asset));
        else if (request.Text is { } spec)
        {
            spec = spec.Clean();
            (picture, float width, float height) = TextRaster.Render(spec, request.Scale);
            masks = TextRaster.Masks(spec, request.Scale);
            content = new DecalContent(ContentKind.Text, DecalAsset.Of(picture), spec, TextName(spec.Text), width, height, request.Scale);
        }
        else if (request.Icon is { } wanted)
        {
            wanted = wanted.Clean();
            (picture, float width, float height) = IconRaster.Render(wanted, request.Scale);
            masks = IconRaster.Masks(wanted, request.Scale);
            content = new DecalContent(ContentKind.Icon, DecalAsset.Of(picture), null, IconPack.Find(wanted.Id)!.Name, width, height, request.Scale, wanted);
        }
        else
        {
            string path = (request.ImagePath ?? "").Trim().Trim('"');
            if (path.Length == 0)
                throw new ContentException("Choose a PNG or JPG file.");
            (picture, byte[] png, note) = ImageImport.Read(path);
            var (width, height) = NaturalSize(picture.Width, picture.Height);
            content = new DecalContent(ContentKind.Image, DecalAsset.Of(picture, png), null, Path.GetFileName(path), width, height);
            try { kept = library?.Add(path, content.Asset.Png, request.Folder); }
            catch (ContentException ex) { note = ex.Message; }      // it can be placed all the same
        }
        PictureStore.Keep(content.Asset, picture);
        Raster bad = picture.Red(BadSide);
        write(picture);
        write(bad);
        return new PreparedContent(content, bad.Id, picture.Shrunk(PreviewWidth, PreviewHeight), note, kept, request.Size, fromLibrary, masks);
    }

    /// <summary>The longer side is 1 m, the shape is the picture's.</summary>
    public static (float Width, float Height) NaturalSize(int width, int height) =>
        width >= height ? (1f, (float)height / width) : ((float)width / height, 1f);

    internal static string TextName(string text)
    {
        string line = text.ReplaceLineEndings(" ").Trim();
        return line.Length <= 24 ? line : line[..(char.IsHighSurrogate(line[22]) ? 22 : 23)] + "…";
    }
}
