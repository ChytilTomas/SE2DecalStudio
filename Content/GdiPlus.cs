using System.Runtime.InteropServices;

namespace SE2DecalStudio.Content;

/// <summary>
/// The few functions of Windows' own GDI+ that draw text as outlines. The game ships no library for this that a
/// plugin can use. Any thread, but one object must not be used by two threads at once.
/// </summary>
internal static partial class GdiPlus
{
    private const string Dll = "gdiplus.dll";
    private static readonly Lazy<nint> Started = new(() =>
    {
        var input = new StartupInput { Version = 1 };
        Check(GdiplusStartup(out nint token, input, 0));
        return token;       // for the life of the process
    });

    public static void Start() => _ = Started.Value;

    public static void Check(int status)
    {
        if (status != 0)
            throw new InvalidOperationException($"GDI+ error {status}{(status == 14 ? " (font not found)" : status == 3 ? " (out of memory)" : "")}");
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct StartupInput { public uint Version; public nint Callback; public int NoThread, NoCodecs; }

    [StructLayout(LayoutKind.Sequential)]
    public struct RectF(float x, float y, float width, float height) { public float X = x, Y = y, Width = width, Height = height; }

    [LibraryImport(Dll)] private static partial int GdiplusStartup(out nint token, in StartupInput input, nint output);

    // Fonts
    [LibraryImport(Dll)] public static partial int GdipNewInstalledFontCollection(out nint collection);
    [LibraryImport(Dll)] public static partial int GdipGetFontCollectionFamilyCount(nint collection, out int count);
    [LibraryImport(Dll)] public static partial int GdipGetFontCollectionFamilyList(nint collection, int size, [Out] nint[] families, out int found);
    [LibraryImport(Dll)] public static unsafe partial int GdipGetFamilyName(nint family, char* name, ushort language);
    [LibraryImport(Dll, StringMarshalling = StringMarshalling.Utf16)] public static partial int GdipCreateFontFamilyFromName(string name, nint collection, out nint family);
    [LibraryImport(Dll)] public static partial int GdipDeleteFontFamily(nint family);
    [LibraryImport(Dll)] public static partial int GdipIsStyleAvailable(nint family, int style, out int available);
    [LibraryImport(Dll)] public static partial int GdipGetEmHeight(nint family, int style, out ushort units);
    [LibraryImport(Dll)] public static partial int GdipGetLineSpacing(nint family, int style, out ushort units);
    [LibraryImport(Dll)] public static partial int GdipCreateFont(nint family, float emSize, int style, int unit, out nint font);
    [LibraryImport(Dll)] public static partial int GdipDeleteFont(nint font);

    // Text layout
    [LibraryImport(Dll)] public static partial int GdipStringFormatGetGenericTypographic(out nint format);     // shared: only clone it
    [LibraryImport(Dll)] public static partial int GdipCloneStringFormat(nint source, out nint format);
    [LibraryImport(Dll)] public static partial int GdipSetStringFormatFlags(nint format, int flags);
    [LibraryImport(Dll, StringMarshalling = StringMarshalling.Utf16)]
    public static partial int GdipMeasureString(nint graphics, string text, int length, nint font, in RectF layout, nint format, out RectF bounds, nint fitted, nint lines);
    [LibraryImport(Dll)] public static partial int GdipDeleteStringFormat(nint format);

    // Outlines
    [LibraryImport(Dll)] public static partial int GdipCreatePath(int fillMode, out nint path);
    [LibraryImport(Dll)] public static partial int GdipDeletePath(nint path);
    [LibraryImport(Dll, StringMarshalling = StringMarshalling.Utf16)]
    public static partial int GdipAddPathString(nint path, string text, int length, nint family, int style, float emSize, in RectF layout, nint format);
    [LibraryImport(Dll)] public static partial int GdipGetPathWorldBounds(nint path, out RectF bounds, nint matrix, nint pen);
    [LibraryImport(Dll)] public static partial int GdipClonePath(nint path, out nint copy);
    [LibraryImport(Dll)] public static partial int GdipFlattenPath(nint path, nint matrix, float flatness);
    [LibraryImport(Dll)] public static partial int GdipStartPathFigure(nint path);
    [LibraryImport(Dll)] public static partial int GdipClosePathFigure(nint path);
    [LibraryImport(Dll)] public static partial int GdipAddPathLine(nint path, float x1, float y1, float x2, float y2);
    [LibraryImport(Dll)] public static partial int GdipAddPathBezier(nint path, float x1, float y1, float x2, float y2, float x3, float y3, float x4, float y4);

    // Drawing
    [LibraryImport(Dll)] public static partial int GdipCreateBitmapFromScan0(int width, int height, int stride, int format, nint scan0, out nint bitmap);
    [LibraryImport(Dll)] public static partial int GdipDisposeImage(nint image);
    [LibraryImport(Dll)] public static partial int GdipGetImageGraphicsContext(nint image, out nint graphics);
    [LibraryImport(Dll)] public static partial int GdipDeleteGraphics(nint graphics);
    [LibraryImport(Dll)] public static partial int GdipSetSmoothingMode(nint graphics, int mode);
    [LibraryImport(Dll)] public static partial int GdipSetPixelOffsetMode(nint graphics, int mode);
    [LibraryImport(Dll)] public static partial int GdipScaleWorldTransform(nint graphics, float x, float y, int order);
    [LibraryImport(Dll)] public static partial int GdipTranslateWorldTransform(nint graphics, float x, float y, int order);
    [LibraryImport(Dll)] public static partial int GdipCreateSolidFill(uint argb, out nint brush);
    [LibraryImport(Dll)] public static partial int GdipDeleteBrush(nint brush);
    [LibraryImport(Dll)] public static partial int GdipCreatePen1(uint argb, float width, int unit, out nint pen);
    [LibraryImport(Dll)] public static partial int GdipDeletePen(nint pen);
    [LibraryImport(Dll)] public static partial int GdipSetPenLineJoin(nint pen, int join);
    [LibraryImport(Dll)] public static partial int GdipFillPath(nint graphics, nint brush, nint path);
    [LibraryImport(Dll)] public static partial int GdipDrawPath(nint graphics, nint pen, nint path);
}
