using SE2Core;
using SE2DecalStudio.Content;

namespace SE2DecalStudio.Game;

/// <summary>
/// The content the player chose for the next decals: text, a picture or an icon. Whoever lets the player choose
/// (the window now; a paint gun or a library later) calls Want(); the preview and placing use Shown.
/// Making it happens in the background. Shown changes only when the new texture is loaded, so the preview never
/// blinks. Client scene tick only.
/// </summary>
internal static class CurrentContent
{
    /// <summary>Content whose textures are loaded.</summary>
    public sealed record Ready(PreparedContent Prepared, DecalTexture Texture, DecalTexture Bad)
    {
        public DecalContent Content => Prepared.Content;
    }

    private static readonly Latest<ContentRequest, PreparedContent> Worker = new(r =>
    {
        PreparedContent made = ContentBuilder.Build(r, DecalTexture.Write, Library);
        DecalTexture.WriteForWindow(made.Preview);
        if (made.Masks is { } masks)
        {
            DecalTexture.WriteForWindow(masks.Fill);
            if (masks.Outline != null)
                DecalTexture.WriteForWindow(masks.Outline);
        }
        return made;
    });
    /// <summary>Every picture the player ever chose, next to the plugin's settings and log. The same for all worlds.</summary>
    public static readonly PictureLibrary Library = new(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SpaceEngineers2", "DecalStudio", "Library"));
    private static Ready? _next;
    private static TexturePin? _nextPin, _pin;      // the selected content stays loaded while a world is open

    public static Ready? Shown { get; private set; }
    /// <summary>The newest finished content; its texture may still be loading.</summary>
    public static PreparedContent? Latest => _next?.Prepared ?? Shown?.Prepared;
    /// <summary>What was asked for last.</summary>
    public static ContentRequest Wanted { get; private set; } = new();
    /// <summary>Why the last request failed, for the player.</summary>
    public static string? Error { get; private set; }
    public static bool Busy => Worker.Busy || _next != null;
    /// <summary>Goes up with every change that a window should show.</summary>
    public static int Version { get; private set; }

    /// <param name="delay">Milliseconds to wait for a newer request, while the player is typing.</param>
    public static void Want(ContentRequest request, int delay = 0)
    {
        Wanted = request;
        Error = null;
        Worker.Post(request, delay);
        Version++;
    }

    /// <summary>The text or icon in the player's hands as it can be drawn again, or null for a picture.</summary>
    public static ContentRequest? Drawable =>
        Error == null && Wanted.Color != null ? Wanted
        : !Busy && Latest is { Content.Drawn: true } made ? new ContentRequest { Text = made.Content.Text, Icon = made.Content.Icon, LibraryPath = made.LibraryPath, Library = made.FromLibrary }
        : null;

    /// <summary>Draws it in another colour. Size and rotation stay as they are.</summary>
    /// <param name="scale">How large it is shown now.</param>
    /// <param name="delay">As in <see cref="Want"/>.</param>
    public static ContentRequest? Recolor(uint rgb, float scale, int delay = 0)
    {
        if (Drawable is not { } drawn)
            return null;
        // A size that was asked for with content that is not shown yet still counts.
        ContentRequest request = drawn.InColor(rgb) with { Scale = Busy ? drawn.Scale : scale, Size = Busy ? drawn.Size : null };
        Want(request, delay);
        return request;
    }

    /// <summary>Content to go back to. Stays loaded until it is restored or its pin is disposed.</summary>
    public sealed record Kept(Ready Shown, TexturePin Pin, ContentRequest Wanted, string? Error);

    /// <summary>Null while there is nothing to keep, or while new content is being made.</summary>
    public static Kept? Keep() => Shown is { } shown && !Busy ? new Kept(shown, new TexturePin(shown.Texture, shown.Bad), Wanted, Error) : null;

    /// <summary>At once: nothing has to be made or loaded again.</summary>
    public static void Restore(Kept kept)
    {
        Worker.Cancel();
        _nextPin?.Dispose();
        _pin?.Dispose();
        (_next, _nextPin, _pin) = (null, null, kept.Pin);
        (Shown, Wanted, Error) = (kept.Shown, kept.Wanted, kept.Error);
        Version++;
    }

    /// <summary>On the first tick of a world: loads what is selected, so that a preview shows at once.</summary>
    public static void EnterWorld()
    {
        if (Latest is { } known)
            Load(known);
        else
            Want(new ContentRequest { Icon = new IconSpec() });
    }

    public static void Tick()
    {
        if (Worker.TryTake(out ContentRequest request, out PreparedContent? prepared, out Exception? error))
        {
            Version++;
            if (prepared != null)
                Load(prepared);
            else
            {
                Error = error is ContentException ? error.Message : "Something went wrong, see the log.";
                Log.Write($"Content: {Describe(request)} failed: {(error is ContentException { InnerException: null } ? error.Message : error)}");
            }
        }
        if (_next == null || _nextPin is not { Ready: true })
            return;
        DecalContent content = _next.Content;
        Log.Write($"Content: {content.Kind} \"{content.Name}\" ready | picture {content.Asset.Id}, {content.Asset.Width}x{content.Asset.Height}, "
                  + $"{content.Asset.Png.Length / 1024} KB | {(_nextPin.Loaded > 0 ? $"loaded in {_nextPin.Loaded:0} ms" : "texture not reported as loaded")} | "
                  + $"{DecalTexture.Count} texture(s) registered, {TextureSlots.Used} with the game's, {DecalAsset.Alive} picture(s) in memory");
        _pin?.Dispose();
        (Shown, _pin, _next, _nextPin) = (_next, _nextPin, null, null);
        Version++;
    }

    /// <summary>Lets go of the graphics memory. The selection is kept for the next world.</summary>
    public static void LeaveWorld()
    {
        if (_next != null)
            Shown = _next;
        _pin?.Dispose();
        _nextPin?.Dispose();
        (_pin, _next, _nextPin) = (null, null, null);
    }

    private static void Load(PreparedContent prepared)
    {
        _nextPin?.Dispose();
        (_next, _nextPin) = (null, null);
        Ready ready;
        try { ready = new Ready(prepared, DecalTexture.Get(prepared.Content.Asset.Id), DecalTexture.Get(prepared.Bad)); }
        catch (ContentException ex)
        {
            Error = ex.Message;
            Log.Write($"Content: {prepared.Content.Name} cannot be shown: {ex.Message}");
            return;
        }
        (_nextPin, _next) = (new TexturePin(ready.Texture, ready.Bad), ready);
    }

    private static string Describe(ContentRequest r) =>
        r.Text != null ? "text" : r.Icon is { } icon ? $"icon {icon.Id}" : r.Existing is { } e ? e.Name : $"picture {Path.GetFileName(r.ImagePath)}";
}
