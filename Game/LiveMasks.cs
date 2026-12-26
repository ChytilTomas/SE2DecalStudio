using SE2DecalStudio.Content;
using System.Diagnostics;
using Keen.VRage.Core.Render;
using Keen.VRage.Core.Render.Materials;
using Keen.VRage.Core.Utils;
using Keen.VRage.Library.Extensions;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Utils;
using Keen.VRage.Render.Contracts;
using Keen.VRage.Render.EngineComponents;
using Keen.VRage.Render.Materials.Decals;
using SE2Core;

namespace SE2DecalStudio.Game;

/// <summary>
/// Pictures with holes for a preview that still moves: a mask made as a file takes too long to follow it. The game draws them itself, within the same frame, the way it draws
/// its screens: into a texture in memory, here the picture without the parts that must stay free. The decal takes only its transparency from that, the colours still come
/// from the picture itself, so it looks the same as with a mask from a file. Client scene tick only.
/// </summary>
internal sealed class LiveMasks : IDisposable
{
    private const int Size = 1024;
    private const double Settled = 0.25;    // seconds
    private const int MostAreas = 500;      // drawn one by one
    private const int Most = 5;         // the renderer draws no more of them in a frame; 5 MB on the graphics card each

    private sealed class Layer(OffscreenRenderTarget target)
    {
        public readonly OffscreenRenderTarget Target = target;
        public DecalTexture? Picture;
        public PBRDecalMaterialDefinition Material = null!;
        public (Placement Placement, int Box, bool Finished)? Drawn;
        public bool Empty;
        public long At;
        public bool Again;
    }

    private static readonly Dictionary<DecalTexture, Vector2I?> Sizes = [];
    private static bool _failed;
    /// <summary>How many there are, for the log.</summary>
    public static int Targets { get; private set; }

    private readonly List<Layer> _layers = [];
    private int _used;

    /// <summary>How often one was drawn, for the log.</summary>
    public int Drawn { get; private set; }

    /// <summary>A new frame: all of them may be used for another box.</summary>
    public void Begin() => _used = 0;

    /// <summary>The picture without what this box must not show. Null: it cannot be made.</summary>
    /// <returns>Empty: nothing of it is left.</returns>
    public (DecalMaterialDefinition Material, bool Empty)? For(Placement placement, int box, DecalTexture picture)
    {
        if (_failed || _used == Most)
            return null;
        try
        {
            if (SizeOf(picture) is not { } size)
                return null;
            if (_used == _layers.Count)
            {
                _layers.Add(new Layer(RenderEngineComponent.Instance.RenderContracts.CreateOffscreenTarget("SE2DecalStudio.Preview", new Vector2I(Size, Size))));
                Targets++;
            }
            Layer layer = _layers[_used++];
            bool other = !ReferenceEquals(layer.Picture, picture);
            if (other)
            {
                layer.Material = new PBRDecalMaterialDefinition();
                var texture = (ResourceHandle<TextureAsset>)picture.Handle;
                layer.Material.Init(new PBRDecalMaterialDefinitionObjectBuilder
                {
                    ColorMetalTexture = texture, NormalRoughnessTexture = texture, ExtensionsTexture = layer.Target.TextureHandle, Flags = PBRDecalMaterialFlags.Albedo,
                });
                layer.Picture = picture;
            }
            var wanted = (placement, box, placement.Masked != null);
            if (other || layer.Drawn != wanted)
            {
                Draw(layer, placement.LiveCuts(box), size);
                (layer.Drawn, layer.At, layer.Again) = (wanted, Stopwatch.GetTimestamp(), true);
            }
            else if (layer.Again && Stopwatch.GetElapsedTime(layer.At).TotalSeconds > Settled)
            {
                // The game leaves some for the next frame when it has many screens to draw. Then two drawings end up in one, and what the first showed would stay.
                Draw(layer, placement.LiveCuts(box), size);
                layer.Again = false;
            }
            return (layer.Material, layer.Empty);
        }
        catch (Exception ex)
        {
            _failed = true;
            Log.Write($"Live masks: switched off, a moving preview covers screens and lamps until it rests: {ex}");
            return null;
        }
    }

    /// <param name="texture">Its size.</param>
    private void Draw(Layer layer, CutMap cuts, Vector2I texture)
    {
        var areas = cuts.Shown(Size, Math.Min(texture.X, texture.Y), MostAreas);
        layer.Empty = areas.Count == 0;
        if (layer.Empty)
            return;         // what was drawn before stays there, so it must not be shown
        // In the texture the picture has a border around it.
        PictureArea around = layer.Picture!.Around;
        var part = new Vector2(1f / around.Size.X, 1f / around.Size.Y);
        var first = new Vector2((-0.5f - around.X1) * part.X, (around.Y2 - 0.5f) * part.Y);
        Vector2I corner = new((int)MathF.Round(first.X * texture.X), (int)MathF.Round(first.Y * texture.Y)), picture = new((int)MathF.Round(part.X * texture.X), (int)MathF.Round(part.Y * texture.Y));
        using ImmediateDrawBatch batch = RenderEngineComponent.Instance.RenderContracts.GetUISystem().CreateImmediateBatchFor(layer.Target, 0, "SE2DecalStudio.Preview");
        foreach (var (x1, y1, x2, y2) in areas)
        {
            // Whole pixels on both sides. Two that touch have the same edge in the picture as well.
            (int left, int right) = AtLeastOne(Of(x1, picture.X), Of(x2, picture.X), picture.X);
            (int top, int bottom) = AtLeastOne(Of(y1, picture.Y), Of(y2, picture.Y), picture.Y);
            BoundingBox2I? from = new BoundingBox2I(corner + new Vector2I(left, top), corner + new Vector2I(right, bottom));
            batch.DrawImage(layer.Picture!.Handle, new BoundingBox2(first * Size + new Vector2(x1, y1) * part, first * Size + new Vector2(x2, y2) * part), ColorSRGB.White, true, null, from);
        }
        Drawn++;

        // A picture with fewer pixels than there are steps.
        static (int, int) AtLeastOne(int from, int to, int side) => to > from ? (from, to) : (Math.Min(from, side - 1), Math.Min(from, side - 1) + 1);
        static int Of(int at, int side) => (int)(((long)at * side + Size / 2) / Size);
    }

    /// <summary>What the renderer needs to know of a picture to draw it; null if it does not.</summary>
    private static Vector2I? SizeOf(DecalTexture picture)
    {
        if (Sizes.TryGetValue(picture, out Vector2I? known))
            return known;
        Vector2I? size = null;
        long started = Stopwatch.GetTimestamp();
        try
        {
            if (picture.Handle.GetMetadata<ResourceHandle, GraphicsMetadata>().GraphicsType == GraphicsMetadata.GraphicsTypeEnum.Bitmap)
                size = picture.Handle.GetMetadata<ResourceHandle, ImageMetadata>().Dimensions;
            if (Sizes.Count == 0 || size == null)
                Log.Write($"Live masks: picture {picture} is {(size is { } s ? $"{s.X} x {s.Y}, asked in {Stopwatch.GetElapsedTime(started).TotalMilliseconds:0.0} ms" : "nothing that can be drawn")}");
        }
        catch (Exception ex)
        {
            Log.Write($"Live masks: not for picture {picture}: {ex.Message}");
        }
        Sizes.Add(picture, size);
        return size;
    }

    /// <summary>Only when no decal shows them any more.</summary>
    public void Dispose()
    {
        foreach (Layer layer in _layers)
        {
            layer.Target.Dispose();
            Targets--;
        }
        _layers.Clear();
    }
}
