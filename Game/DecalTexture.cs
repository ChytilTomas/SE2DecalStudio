using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;
using Avalonia.Media.Imaging;
using Keen.VRage.Core.Render;
using Keen.VRage.Core.Render.Materials;
using Keen.VRage.Library.Filesystem;
using Keen.VRage.Library.Memory;
using Keen.VRage.Library.Utils;
using Keen.VRage.Render.Contracts;
using Keen.VRage.Render.EngineComponents;
using Keen.VRage.Render.Materials.Decals;
using Keen.VRage.Render.OutputContracts;
using Keen.VRage.UI.AvaloniaInterface.Bitmaps;
using SE2Core;
using SE2DecalStudio.Content;

namespace SE2DecalStudio.Game;

/// <summary>
/// A decal material for one picture, known by the picture's id, so equal pictures share one texture. Write() makes
/// its file in the game's Temp folder, on any thread; Get() registers it, on the client scene tick.
/// It stays registered until the game exits, also when no decal uses it: the renderer keeps every texture
/// it has seen and asks for the file again whenever it streams one in or out, which fails once unregistered.
/// Its graphics memory is freed by the renderer when nothing shows it; the files are deleted at the next start.
/// </summary>
internal sealed class DecalTexture
{
    private const string Folder = "SE2DecalStudio";

    private static readonly ConcurrentDictionary<string, Lazy<bool>> Files = new();
    private static readonly ConcurrentDictionary<string, (PictureArea Around, long Size, bool Compressed, bool Streams)> Known = new();     // of each file
    private static readonly Dictionary<string, DecalTexture> Registered = new();
    private static readonly Dictionary<string, Bitmap> Bitmaps = new();
    private static int _swept;

    private readonly string _id;

    /// <summary>What it covers of a box that its picture fills, see <see cref="Dds.Border"/>.</summary>
    public PictureArea Around { get; }
    public ResourceHandle Handle { get; }
    public BaseColorDecalMaterialDefinition Material { get; }

    private DecalTexture(string id)
    {
        (_id, Around) = (id, Known[id].Around);
        Handle = ResourceHandle.GetOrRegister(File(id + ".dds"));        // the file must exist already
        Material = new BaseColorDecalMaterialDefinition();
        Material.Init(new BaseColorDecalMaterialDefinitionObjectBuilder { Texture = (ResourceHandle<TextureAsset>)Handle });
    }

    /// <summary>Makes the texture file unless this run of the game has made it already. Slow: background threads only.</summary>
    public static void Write(Raster picture) => Write(picture, TextureUse.Decal, (long)picture.Width * picture.Height > Dds.MaxExact);

    /// <param name="compress">See <see cref="Dds"/>.</param>
    /// <returns>Whether it is compressed: the same picture can have been written the other way before, and its border is another one then.</returns>
    public static bool Write(Raster picture, TextureUse use, bool compress)
    {
        Write(picture.Id + ".dds", output =>
        {
            long size = Dds.Write(output, picture, compress);
            Interlocked.Add(ref Bytes[(int)use], size);
            Known[picture.Id] = (Dds.Around(picture.Width, picture.Height, compress), size, compress, Dds.Streams(picture.Width, picture.Height, compress));
        });
        return Known[picture.Id].Compressed;
    }

    /// <summary>Bytes of texture files that this run of the game has made. They stay until the next start.</summary>
    /// <remarks>Counted apart, so that a fight or turning a preview does not take the share of the masks.</remarks>
    public static long Written(TextureUse use) => Interlocked.Read(ref Bytes[(int)use]);
    private static readonly long[] Bytes = new long[Enum.GetValues<TextureUse>().Length];

    /// <summary>The same for a picture that the window shows: a PNG, which the game treats like its own icons.</summary>
    public static void WriteForWindow(Raster picture) => Write(picture.Id + ".png", output => output.Write(picture.ToPng()));

    /// <summary>A picture made by <see cref="WriteForWindow"/>. Main thread only. Null if the game cannot take any more.</summary>
    /// <remarks>Not a WriteableBitmap: the game's reports a wrong row size and compresses a file on the main thread.</remarks>
    public static Bitmap? ForWindow(string id)
    {
        if (!Bitmaps.TryGetValue(id, out Bitmap? bitmap) && !TextureSlots.Full)
            Bitmaps.Add(id, bitmap = (Bitmap)MarkupImageConvert.Convert(HandleForWindow(id))!);
        return bitmap;
    }

    /// <summary>The same picture for the game's own controls. Main thread only.</summary>
    public static ResourceHandle<PngAsset> HandleForWindow(string id) => (ResourceHandle<PngAsset>)FileForWindow(id);
    public static ResourceHandle FileForWindow(string id)
    {
        InWindow.Add(id);
        return ResourceHandle.GetOrRegister(File(id + ".png"));
    }
    private static readonly HashSet<string> InWindow = [];

    private static void Write(string name, Action<Stream> write)
    {
        Lazy<bool> file = Files.GetOrAdd(name, _ => new Lazy<bool>(() =>
        {
            FileHandleWritable target = File(name);
            target.CreateDirectories();
            using (Stream output = target.Open(FileMode.Create, FileAccess.Write, FileShare.Read))
                write(output);
            if (Interlocked.Exchange(ref _swept, 1) == 0)
                DeleteOldFiles(target);
            return true;
        }));
        try { _ = file.Value; }
        catch
        {
            Files.TryRemove(new(name, file));      // the next one tries again
            throw;
        }
    }

    /// <summary>The texture of a picture that was written. Client scene tick only.</summary>
    /// <exception cref="ContentException">The game cannot take any more.</exception>
    public static DecalTexture Get(string id)
    {
        if (Registered.TryGetValue(id, out DecalTexture? texture))
            return texture;
        if (TextureSlots.Full)
            throw new ContentException("Too many textures are loaded. Restart the game to add more pictures.");
        Registered.Add(id, texture = new DecalTexture(id));
        return texture;
    }

    /// <summary>How many this run of the game has registered.</summary>
    public static int Count => Registered.Count;
    /// <summary>And with those for the window: all that take one of the game's places.</summary>
    public static int Taken => Registered.Count + InWindow.Count;

    /// <summary>For the log.</summary>
    public static (int Count, long Bytes) All => (Registered.Count, Registered.Keys.Sum(id => Known[id].Size));

    private static FieldInfo? _all, _handle, _loaded, _tier;

    /// <summary>For the log: those that the renderer has on the graphics card, and about how many bytes of each. Null: not known. Its tables are only read.</summary>
    public static Dictionary<DecalTexture, long>? OnCard()
    {
        object? textures = Bind.Field(Bind.Type("Keen.VRage.Render12.Core.CoreSystems", out _), "ManagedTextures", out _)?.GetValue(null);
        _all ??= Bind.Field(textures?.GetType(), "_textures", out _);
        if (_all?.GetValue(textures) is not Array all)
            return null;
        Dictionary<ResourceHandle, DecalTexture> ours = Registered.Values.ToDictionary(t => t.Handle);
        var loaded = new Dictionary<DecalTexture, long>();
        foreach (object? texture in all)
        {
            if (texture?.GetType().Name != "FileTexture")
                continue;
            _handle ??= Bind.Field(texture.GetType(), "_resourceHandle", out _);
            _loaded ??= Bind.Field(texture.GetType(), "_fullyLoadedTexture", out _);
            _tier ??= Bind.Field(texture.GetType(), "_fullyLoadedTier", out _);
            if (_handle == null || _loaded == null || _tier == null)
                return null;
            if (ours.TryGetValue((ResourceHandle)_handle.GetValue(texture)!, out DecalTexture? own) && _loaded.GetValue(texture) != null)
                loaded[own] = Known[own._id].Size >> (2 * Math.Clamp((int)_tier.GetValue(texture)!, 0, 15));     // each tier leaves out the largest copy that is left
        }
        return loaded;
    }

    /// <summary>See <see cref="Dds.Streams"/>.</summary>
    public bool Streams => Known[_id].Streams;
    /// <summary>Of its file.</summary>
    public long FileBytes => Known[_id].Size;

    private static readonly Dictionary<DecalTexture, (int Place, object Texture)> InRenderer = new();     // it keeps them, each in its place, until the game exits

    /// <summary>Whether the renderer has more of a texture than its small copy. Null: not known. Its tables are only read. Client scene tick only.</summary>
    /// <param name="sure">Those that are looked for when the renderer was not known to have them. The others count as not loaded then.</param>
    public static Func<DecalTexture, bool>? AreLoaded(IEnumerable<DecalTexture> sure)
    {
        object? textures = Bind.Field(Bind.Type("Keen.VRage.Render12.Core.CoreSystems", out _), "ManagedTextures", out _)?.GetValue(null);
        _all ??= Bind.Field(textures?.GetType(), "_textures", out _);
        if (_all?.GetValue(textures) is not Array all)
            return null;
        if (sure.Any(t => Find(t) == null))
        {
            Dictionary<ResourceHandle, DecalTexture> ours = Registered.Values.ToDictionary(t => t.Handle);
            for (int i = 0; i < all.Length; i++)
            {
                if (all.GetValue(i) is not { } texture || texture.GetType().Name != "FileTexture")
                    continue;
                _handle ??= Bind.Field(texture.GetType(), "_resourceHandle", out _);
                _loaded ??= Bind.Field(texture.GetType(), "_fullyLoadedTexture", out _);
                if (_handle == null || _loaded == null)
                    return null;
                if (ours.TryGetValue((ResourceHandle)_handle.GetValue(texture)!, out DecalTexture? own))
                    InRenderer[own] = (i, texture);
            }
        }
        return t => Find(t) is { } texture && _loaded!.GetValue(texture) != null;

        object? Find(DecalTexture t) => InRenderer.TryGetValue(t, out var at) && at.Place < all.Length && ReferenceEquals(all.GetValue(at.Place), at.Texture) ? at.Texture : null;
    }

    private static FileHandleWritable File(string name) => FileSystem.Temp.GetFileHandleWritable($"{Folder}/{name}");

    /// <summary>Those of earlier runs. The folder holds nothing but this plugin's textures.</summary>
    /// <param name="existing">A file that was just written: the game only tells the path of files that exist.</param>
    private static void DeleteOldFiles(FileHandleWritable existing)
    {
        try
        {
            string? folder = Path.GetDirectoryName(existing.GetAbsolutePath());
            if (folder == null || !Path.GetFileName(folder).Equals(Folder, StringComparison.OrdinalIgnoreCase))
                return;
            int count = 0;
            foreach (string path in Directory.EnumerateFiles(folder).Where(p =>
                         Path.GetExtension(p) is ".dds" or ".png" && !Files.ContainsKey(Path.GetFileName(p))).ToList())
                try { System.IO.File.Delete(path); count++; }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            Log.Write($"Texture: deleted {count} temporary file(s) of earlier runs.");
        }
        catch (Exception ex) { Log.Write($"Texture: could not clean up {Folder}: {ex.Message}"); }
    }

    public override string ToString() => $"{_id} as {Handle}";
}

/// <summary>What a texture is made for.</summary>
internal enum TextureUse
{
    /// <summary>A decal's picture or the masks of a wrapped one.</summary>
    Decal,
    /// <summary>Only for as long as a block is damaged.</summary>
    Worn,
    /// <summary>For slopes under a preview that moves.</summary>
    Askew,
}

/// <summary>
/// Loads textures now and keeps them loaded until disposed. Otherwise the renderer drops a texture no decal
/// uses, and a new decal stays invisible until its texture is loaded again.
/// </summary>
internal sealed class TexturePin : IDisposable
{
    private readonly long _started = Stopwatch.GetTimestamp();
    private ResourcePin _pin;
    private double _loaded;

    // For the log.
    private static readonly HashSet<TexturePin> Live = [];
    private readonly DecalTexture[] _textures;
    public static int Count => Live.Count;
    public static IEnumerable<DecalTexture> Textures() => Live.SelectMany(p => p._textures);

    public TexturePin(params DecalTexture[] textures) : this(ResourcePinType.IgnoreQuality, textures) { }

    /// <summary>Only as sharp as the player's quality of textures allows.</summary>
    public static TexturePin WithQuality(DecalTexture texture) => new(ResourcePinType.ObeyQuality, [texture]);

    private TexturePin(ResourcePinType type, DecalTexture[] textures)
    {
        _textures = textures;
        Buffer<ResourceHandle<TextureAsset>> handles = default;     // the renderer disposes it
        foreach (DecalTexture texture in textures)
            handles.Add((ResourceHandle<TextureAsset>)texture.Handle);
        RenderEngineComponent.Instance.RenderOutputManager.OnResourcePinReport += OnReport;
        _pin = RenderEngineComponent.Instance.RenderContracts.CreateTextureResourcePin(
            handles, type, TextureResourcePinDimension.Texture2D, "SE2DecalStudio");
        Live.Add(this);
    }

    public double Age => Stopwatch.GetElapsedTime(_started).TotalSeconds;
    /// <summary>Milliseconds until the renderer had them loaded; 0 = not yet.</summary>
    public double Loaded => Volatile.Read(ref _loaded);
    /// <summary>Loaded, or it took so long that waiting makes no sense.</summary>
    public bool Ready => Loaded > 0 || Age > 3;

    private void OnReport(ResourcePin pin, RenderOutputContracts.ResourcePinReportType report)
    {
        if (report == RenderOutputContracts.ResourcePinReportType.Applied && pin.Id.Equals(_pin.Id))
            Volatile.Write(ref _loaded, Math.Max(Age * 1000, 0.1));
    }

    public void Dispose()
    {
        if (!_pin.IsValid)
            return;
        RenderEngineComponent.Instance.RenderOutputManager.OnResourcePinReport -= OnReport;
        _pin.Dispose();
        _pin = default;
        Live.Remove(this);
    }
}
