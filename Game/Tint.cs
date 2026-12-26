using System.Reflection;
using System.Runtime.CompilerServices;
using Avalonia.Media.Imaging;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Utils;
using Keen.VRage.Render.Contracts;
using Keen.VRage.UI.AvaloniaInterface.Bitmaps;
using SE2Core;

namespace SE2DecalStudio.Game;

/// <summary>
/// White pictures in any colour in the game's windows, at once and without a new picture. The renderer can do that (the
/// game's GPS arrows use it), but the game's Avalonia ignores opacity masks and always draws pictures in white.
/// Only pictures made here are drawn differently.
/// </summary>
internal static class Tint
{
    private const string BitmapType = "Keen.VRage.UI.AvaloniaInterface.Bitmaps.BitmapImpl", ContextType = "Keen.VRage.UI.AvaloniaInterface.Rendering.DrawingContextImpl";

    private sealed record Look(ResourceHandle Picture, ColorSRGB Color);

    private static readonly ConditionalWeakTable<object, Look> Looks = new();       // read by whichever thread draws
    private static PropertyInfo? _inside;

    public static void Declare(Feature f)
    {
        f.Prefix(BitmapType, "Draw", typeof(Tint), nameof(BeforeDrawn));
        // The only caller. It draws every picture, so the runtime may already have compiled the above into it; a patch,
        // even an empty one, has it compiled again.
        f.Postfix(ContextType, "DrawBitmap", typeof(Tint), nameof(AfterBitmap), pick: m => m.GetParameters()[1].ParameterType == typeof(double));
        _inside = f.NeedProperty(typeof(Bitmap), "PlatformImpl");
    }

    /// <summary>Main thread only. Null if the feature is off.</summary>
    /// <param name="id">A picture made by <see cref="DecalTexture.WriteForWindow"/>.</param>
    public static Bitmap? Of(string id, uint argb)
    {
        if (!Hooks.TintFeature.On)
            return null;
        var picture = DecalTexture.HandleForWindow(id);
        var bitmap = (Bitmap)MarkupImageConvert.Convert(picture)!;
        // The way the game itself gets there, for pictures that turn.
        object holder = _inside!.GetValue(bitmap)!;
        object drawn = holder.GetType().GetProperty("Item", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!.GetValue(holder)!;
        Looks.AddOrUpdate(drawn, new Look(picture, new ColorSRGB((byte)(argb >> 16), (byte)(argb >> 8), (byte)argb, (byte)(argb >> 24))));
        return bitmap;
    }

    private static void AfterBitmap() { }

    /// <summary>For every picture of the game's windows, so it must be quick. Skips the game's drawing only for ours.</summary>
    private static bool BeforeDrawn(object __instance, ref IDrawBatch uiSystem, BoundingBox2 destRect, BoundingBox2I sourceRect, double opacity)
    {
        if (!Looks.TryGetValue(__instance, out Look? look))
            return true;
        ColorSRGB c = look.Color;
        uiSystem.DrawImage(look.Picture, in destRect, new ColorSRGB(c.R, c.G, c.B, (byte)Math.Round(c.A * opacity)), false, null, new BoundingBox2I?(sourceRect));
        return false;
    }
}
