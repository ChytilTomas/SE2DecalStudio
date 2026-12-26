namespace SE2DecalStudio;

/// <summary>
/// Measures how far the surface under a decal rises and falls, so the projection box can be made just
/// deep enough. Starts at the aim point (height 0) and spreads over a sample grid, following only
/// surface that stays connected: a wall behind the part or a pipe in front of it is not included.
/// Heights are metres along the outward decal axis. No game types, so it can be tested offline.
/// </summary>
internal static class SurfaceFit
{
    private const int Steps = 4;            // samples each side of the centre
    private const int Side = Steps * 2 + 1; // 9 x 9
    private const float MaxSlope = 2.5f;    // about 68 degrees; steeper counts as an edge
    private const float SmallStep = 0.03f;  // panel seams and trims

    /// <param name="heightsAt">Every surface height found at decal position (x, y), in any order.</param>
    /// <param name="maxHeight">Heights beyond +-maxHeight are never followed.</param>
    public static (float Low, float High, int Followed) Measure(
        float width, float height, float maxHeight, Func<float, float, IReadOnlyList<float>> heightsAt)
    {
        const int n = Side;
        var samples = new IReadOnlyList<float>?[n, n];
        var followed = new float?[n, n];
        float dx = width / (n - 1), dy = height / (n - 1);

        var open = new Queue<(int X, int Y)>();
        followed[Steps, Steps] = 0f;
        open.Enqueue((Steps, Steps));
        float low = 0f, high = 0f;
        int count = 1;

        while (open.Count > 0)
        {
            var (x, y) = open.Dequeue();
            float from = followed[x, y]!.Value;
            Visit(x - 1, y, dx);
            Visit(x + 1, y, dx);
            Visit(x, y - 1, dy);
            Visit(x, y + 1, dy);

            void Visit(int nx, int ny, float distance)
            {
                if (nx < 0 || ny < 0 || nx >= n || ny >= n || followed[nx, ny] != null)
                    return;
                var found = samples[nx, ny] ??= heightsAt((nx - Steps) * dx, (ny - Steps) * dy);
                float best = float.NaN, bestJump = distance * MaxSlope + SmallStep;
                foreach (float h in found)
                {
                    float jump = MathF.Abs(h - from);
                    if (jump > bestJump || MathF.Abs(h) > maxHeight)
                        continue;
                    best = h;
                    bestJump = jump;
                }
                if (float.IsNaN(best))
                    return;
                followed[nx, ny] = best;
                low = MathF.Min(low, best);
                high = MathF.Max(high, best);
                count++;
                open.Enqueue((nx, ny));
            }
        }
        return (low, high, count);
    }
}
