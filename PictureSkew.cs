using System.Numerics;

namespace SE2DecalStudio;

/// <summary>
/// A decal's box is always a rectangle, but on a slope that lies askew to the picture it takes a parallelogram for the picture to go on without a
/// break. So the box is as large as that parallelogram, and its texture is the picture drawn askew. This says which point of the picture is where
/// in the box. Both in fractions, -0.5..0.5, y up.
/// </summary>
internal readonly record struct PictureSkew(float XX, float XY, float YX, float YY)
{
    public Vector2 ToPicture(Vector2 box) => new(XX * box.X + XY * box.Y, YX * box.X + YY * box.Y);

    public Vector2 ToBox(Vector2 picture) => new Vector2(YY * picture.X - XY * picture.Y, XX * picture.Y - YX * picture.X) / Area;

    private float Area => XX * YY - XY * YX;

    /// <summary>To a 512th of the picture, so that slopes turned the same way have the same one.</summary>
    public PictureSkew Rounded()
    {
        return new(Round(XX), Round(XY), Round(YX), Round(YY));
        static float Round(float value) => MathF.Round(value * 512f) / 512f + 0f;      // + 0 turns -0 into 0
    }

    public float[] Save() => [XX, XY, YX, YY];

    public static PictureSkew? Load(float[]? saved) => saved is [var a, var b, var c, var d] ? new(a, b, c, d) : null;

    public static bool IsUsable(float[]? saved) => saved == null || (saved.Length == 4 && saved.All(float.IsFinite) && MathF.Abs(Load(saved)!.Value.Area) > 1e-4f);
}
