using System.Numerics;

namespace SE2DecalStudio;

/// <summary>
/// Blocks are full of gaps, grooves, bevels and narrow edges. When the crosshair crosses one, the picture must not fall into it or tip over for a moment:
/// it stays on the larger surface beside it. No game types, so it can be tested offline.
/// </summary>
internal static class AimSlit
{
    private const int Rings = 3;                    // several narrow edges side by side, as on a door frame: then it looks further out
    private const int Around = 8, Enough = 3;       // looks around the crosshair; so many side by side on one plane make it a surface to aim at. At its edge there are four; a strip has two on each end.
    private const float Flush = 0.01f, Level = 0.2f, SameTilt = 0.9976f;

    /// <summary>How far around the crosshair to look, for a picture of this size: what is narrower than that is a detail for it. The sides of the smallest block are wider.</summary>
    public static float Radius(float width, float height) => Math.Clamp(MathF.Max(width, height) * 0.3f, 0.01f, 0.12f);

    /// <summary>The larger surface beside a narrow one that was hit, at the place where the aim meets its plane.</summary>
    /// <param name="direction">Of the aim, a unit vector.</param>
    /// <param name="cast">Everything on a ray that starts beside the aim's own.</param>
    /// <param name="last">A point and the direction of the surface aimed at before: it is kept as long as it is one of those beside.</param>
    /// <returns>Null: what was hit is large enough, or nothing around it is.</returns>
    public static SurfaceHit<TBlock>? Over<TBlock>(Vector3 from, Vector3 direction, SurfaceHit<TBlock> hit, SurfaceRays<TBlock> cast, float range, float radius, (Vector3 Position, Vector3 Normal)? last = null)
        where TBlock : class
    {
        Vector3 x = Vector3.Normalize(Vector3.Cross(direction, MathF.Abs(direction.Y) > 0.9f ? Vector3.UnitX : Vector3.UnitY)), y = Vector3.Cross(direction, x);
        var seen = new SurfaceHit<TBlock>?[Around];
        Look(1);
        // A bevel can fill half of the ring for a moment. The surface aimed at before goes on beside it: then it must be clearly more than that.
        bool beforeGoesOn = last is var (at, before) && Vector3.Dot(hit.Normal, before) is < SameTilt and > 0.44f && MathF.Abs(Vector3.Dot(hit.Position - at, before)) < Level
                            && seen.Count(s => s is { } o && On(o, at, before, Level)) >= Enough;
        if (SideBySide(hit.Position, hit.Normal) >= (beforeGoesOn ? Enough + 2 : Enough))
            return null;
        // The direction that most around it has, whether a little higher or lower: the picture lies on all of that. Then the plane with most of it.
        (SurfaceHit<TBlock> Hit, float Weight)? most = Most();
        for (int ring = 2; ring <= Rings && most == null; ring++)
        {
            Look(ring);
            most = Most();
        }
        if (most is not var (beside, _) || On(hit, beside.Position, beside.Normal, Level))
            return null;
        float distance = Vector3.Dot(beside.Position - from, beside.Normal) / Vector3.Dot(direction, beside.Normal);
        return distance > 0f && distance <= range ? beside with { Position = from + direction * distance, Distance = distance } : null;

        void Look(int ring)
        {
            for (int i = 0; i < Around; i++)
            {
                (float sin, float cos) = MathF.SinCos((i + 0.5f) * MathF.Tau / Around);
                SurfaceHit<TBlock>? best = null;
                foreach (SurfaceHit<TBlock> h in cast(from + (x * cos + y * sin) * radius * ring, direction, range))
                    if (best == null || h.Distance < best.Value.Distance)
                        best = h;
                seen[i] = best;
            }
        }

        (SurfaceHit<TBlock> Hit, float Weight)? Most()
        {
            (SurfaceHit<TBlock> Hit, float Weight)? most = null;
            foreach (SurfaceHit<TBlock> one in seen.OfType<SurfaceHit<TBlock>>())
            {
                int alike = seen.Count(s => s is { } o && On(o, one.Position, one.Normal, Level)), same = seen.Count(s => s is { } o && On(o, one.Position, one.Normal));
                float facing = -Vector3.Dot(one.Normal, direction);
                // What stands out further than a detail, such as a pole, is aimed at itself.
                bool asBefore = last is var (_, kept) && Vector3.Dot(one.Normal, kept) > SameTilt;
                if (SideBySide(one.Position, one.Normal, Level) < (asBefore ? Enough - 1 : Enough) || facing < 0.2f || Vector3.Dot(hit.Position - one.Position, one.Normal) > Level)
                    continue;
                float weight = alike * 10f + (last is var (position, normal) && On(one, position, normal) ? 9f : same) + facing * 0.5f;
                if (asBefore)
                    weight += 100f;     // before all others: several slants beside each other look like one large surface
                if (most == null || weight > most.Value.Weight + 1e-3f)
                    most = (one, weight);
            }
            return most;
        }

        // The longest row of neighbours in the ring.
        int SideBySide(Vector3 position, Vector3 normal, float flush = Flush)
        {
            int longest = 0;
            for (int i = 0, row = 0; i < Around * 2 && longest < Around; i++)
                longest = Math.Max(longest, row = seen[i % Around] is { } s && On(s, position, normal, flush) ? row + 1 : 0);
            return longest;
        }

        static bool On(SurfaceHit<TBlock> s, Vector3 position, Vector3 normal, float flush = Flush) =>
            Vector3.Dot(s.Normal, normal) > SameTilt && MathF.Abs(Vector3.Dot(s.Position - position, normal)) < flush;
    }
}
