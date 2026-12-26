using System.Numerics;

namespace SE2DecalStudio;

/// <summary>Whether a block reaches into the box that a decal is projected through, and where. No game types, so it can be tested offline.</summary>
/// <param name="Position">The middle of its front.</param>
/// <param name="Size">Z goes into the surface.</param>
internal readonly record struct BoxReach(Vector3 Position, Vector3 Right, Vector3 Up, Vector3 Size)
{
    private const float Touch = 0.001f;         // metres: two that only touch do not share anything

    public static BoxReach Of(float[] position, float[] orientation, float[] size)
    {
        var turn = Quaternion.Normalize(new Quaternion(orientation[0], orientation[1], orientation[2], orientation[3]));
        return new(new(position[0], position[1], position[2]), Vector3.Transform(Vector3.UnitX, turn), Vector3.Transform(Vector3.UnitY, turn), new(size[0], size[1], size[2]));
    }

    public Vector3 Inward => Vector3.Cross(Up, Right);

    /// <summary>What it takes in, along the axes of the grid.</summary>
    public (Vector3 Min, Vector3 Max) Bounds
    {
        get
        {
            Vector3 middle = Position + Inward * (Size.Z / 2f), half = Vector3.Abs(Right) * (Size.X / 2f) + Vector3.Abs(Up) * (Size.Y / 2f) + Vector3.Abs(Inward) * (Size.Z / 2f);
            return (middle - half, middle + half);
        }
    }

    /// <summary>Where a block between two corners is in the picture's width and height, -0.5..0.5; null if it is beside, before or behind the box.</summary>
    public (float X1, float Y1, float X2, float Y2)? Reach(Vector3 min, Vector3 max)
    {
        Vector3 middle = (min + max) / 2f - Position, half = (max - min) / 2f;
        var (x, rx) = Along(Right);
        var (y, ry) = Along(Up);
        var (z, rz) = Along(Inward);
        if (MathF.Abs(x) > Size.X / 2f + rx - Touch || MathF.Abs(y) > Size.Y / 2f + ry - Touch || z + rz < Touch || z - rz > Size.Z - Touch)
            return null;
        return (Part(x - rx, Size.X), Part(y - ry, Size.Y), Part(x + rx, Size.X), Part(y + ry, Size.Y));

        (float, float) Along(Vector3 axis) => (Vector3.Dot(middle, axis), Vector3.Dot(half, Vector3.Abs(axis)));
        static float Part(float at, float size) => Math.Clamp(at / size, -0.5f, 0.5f);
    }
}
