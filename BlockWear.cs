namespace SE2DecalStudio;

/// <summary>
/// How much of a decal is left on a block that is damaged or not finished. In a few steps, because each one needs a picture of its own,
/// and welding goes through all of them.
/// </summary>
internal static class BlockWear
{
    public const float Whole = 0.98f, Bare = 0.5f, Washed = 0.35f;

    /// <param name="condition">What the game shows for a block: 1 when it is finished and undamaged.</param>
    public static float Strength(float condition) => condition < Bare ? 0f : condition < Whole ? Washed : 1f;
}
