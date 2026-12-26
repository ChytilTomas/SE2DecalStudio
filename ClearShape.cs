using System.Numerics;

namespace SE2DecalStudio;

/// <summary>The part of a shape on the hull that lies in the box of a decal, such as a screen or a lamp to keep clear of. No game types, so it can be tested offline.</summary>
internal static class ClearShape
{
    /// <summary>The part of a triangle or quad between two depths; empty if there is none.</summary>
    /// <param name="points">X and Y across the decal's box, Z how deep below its front.</param>
    public static List<Vector3> Within(IEnumerable<Vector3> points, float deepest)
    {
        var shape = points.ToList();
        shape = Keep(shape, static p => p.Z);
        return Keep(shape, p => deepest - p.Z);

        static List<Vector3> Keep(List<Vector3> from, Func<Vector3, float> inside)
        {
            var kept = new List<Vector3>();
            for (int i = 0; i < from.Count; i++)
            {
                (Vector3 a, Vector3 b) = (from[i], from[(i + 1) % from.Count]);
                (float u, float v) = (inside(a), inside(b));
                if (u >= 0f)
                    kept.Add(a);
                if ((u >= 0f) != (v >= 0f))
                    kept.Add(Vector3.Lerp(a, b, u / (u - v)));
            }
            return kept;
        }
    }
}

/// <summary>Which materials of the game are screens and lamps. A decal over them would hide what they show.</summary>
internal static class GlowingMaterial
{
    private static readonly string[] Kinds = ["LCDMaterialDefinition", "PBREmissiveMaterialDefinition", "EmissiveMaterialDefinition", "ColorIndicatorMaterialDefinition", "ProgressIndicatorMaterialDefinition"];
    // Also those that are off at the moment: a lamp is switched by giving it another material.
    private static readonly string[] Names = ["Emissive", "LCD", "Display", "Screen", "Indicator", "LightBulb", "Terminal", "AtlasButton"];
    private const float Bright = 5f;        // painted metal has 1, screens and lamps 10 to 80

    /// <param name="kind">The name of its class.</param>
    /// <param name="name">Its own name, if known.</param>
    /// <param name="brightness">How strongly it glows where its texture says so; null: that is not known.</param>
    public static bool Is(string kind, string? name, float? brightness)
    {
        if (Kinds.Contains(kind))
            return true;
        if (kind == "PBRTransparentMaterialDefinition")
            return false;
        if (name != null && Names.Any(n => name.Contains(n, StringComparison.OrdinalIgnoreCase)))
            return true;
        // Trim sheets are used all over a block and have only a few glowing spots: without them hardly any block could be decorated.
        return kind == "PBRMaterialDefinition" && brightness >= Bright;
    }
}
