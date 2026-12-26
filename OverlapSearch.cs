using System.Numerics;

namespace SE2DecalStudio;

/// <summary>
/// Finds which part of a picture lies on something that it must not show on, by looking at single points. Blocks have straight edges, so where one runs through a square it is enough
/// to find where it comes in and goes out. No game types, so it can be tested offline.
/// </summary>
internal sealed class OverlapSearch
{
    private const int Squares = 64;             // along each side at first: 16 cm on 10 m, less than a block

    private readonly ClearArea _area;
    private readonly Func<float, float, bool> _covered;
    private readonly Dictionary<int, bool> _seen = [];
    private readonly IEnumerator<bool> _work;

    /// <summary>What was found; null: nothing.</summary>
    public ClearArea? Area => _area.Any ? _area : null;
    public int Looks => _seen.Count;

    /// <param name="side">Cells of the result, see <see cref="ClearArea"/>.</param>
    /// <param name="where">Only there, in fractions of the picture.</param>
    /// <param name="shows">Whether the picture has anything in a part at all.</param>
    /// <param name="covered">Whether that is so at one point.</param>
    public OverlapSearch(int side, IReadOnlyList<(float X1, float Y1, float X2, float Y2)> where, Func<float, float, float, float, bool> shows, Func<float, float, bool> covered)
    {
        (_area, _covered) = (new ClearArea(side), covered);
        _work = Search(where, shows).GetEnumerator();
    }

    /// <summary>Goes on until it is done, then true, or until it is told to pause.</summary>
    public bool Work(Func<bool> pause)
    {
        while (_work.MoveNext())
            if (pause())
                return false;
        return true;
    }

    private IEnumerable<bool> Search(IReadOnlyList<(float X1, float Y1, float X2, float Y2)> where, Func<float, float, float, float, bool> shows)
    {
        int size = _area.Side / Squares;
        for (int y = 0; y < Squares; y++)
            for (int x = 0; x < Squares; x++)
            {
                var (x1, y1, x2, y2) = (x / (float)Squares - 0.5f, y / (float)Squares - 0.5f, (x + 1f) / Squares - 0.5f, (y + 1f) / Squares - 0.5f);
                if (!where.Any(w => w.X1 <= x2 && w.X2 >= x1 && w.Y1 <= y2 && w.Y2 >= y1) || !shows(x1, y1, x2, y2))
                    continue;
                Look(x * size, y * size, size);
                yield return true;
            }
    }

    private void Look(int x, int y, int size)
    {
        (int X, int Y)[] corners = [(x, y), (x + size, y), (x + size, y + size), (x, y + size)];
        bool[] on = Array.ConvertAll(corners, c => At(c.X, c.Y));
        int count = on.Count(o => o);
        if (count == 0)
            return;
        if (count == 4)
        {
            Take(corners.Select(c => new Vector2(c.X, c.Y)));
            return;
        }
        // Around it: the corners that are covered, and where its edges come in.
        var shape = new List<Vector2>();
        var edges = new List<Vector2>();
        for (int i = 0; i < 4; i++)
        {
            int next = (i + 1) % 4;
            if (on[i])
                shape.Add(new(corners[i].X, corners[i].Y));
            if (on[i] == on[next])
                continue;
            Vector2 edge = Between(corners[i], corners[next], on[i]);
            shape.Add(edge);
            edges.Add(edge);
        }
        if (size <= 2 || (edges.Count == 2 && IsStraight(edges[0], edges[1], shape)))
        {
            Take(shape);
            return;
        }
        int half = size / 2;
        Look(x, y, half);
        Look(x + half, y, half);
        Look(x, y + half, half);
        Look(x + half, y + half, half);
    }

    /// <summary>A little to both sides of the middle between two points of an edge.</summary>
    private bool IsStraight(Vector2 a, Vector2 b, List<Vector2> shape)
    {
        Vector2 along = b - a;
        if (along.Length() < 3f)
            return true;
        Vector2 middle = (a + b) / 2f, across = Vector2.Normalize(new(-along.Y, along.X)) * 1.5f, inside = shape.Aggregate((p, q) => p + q) / shape.Count;
        if (Vector2.Dot(inside - middle, across) < 0f)
            across = -across;
        return At((int)MathF.Round(middle.X + across.X), (int)MathF.Round(middle.Y + across.Y)) && !At((int)MathF.Round(middle.X - across.X), (int)MathF.Round(middle.Y - across.Y));
    }

    private Vector2 Between((int X, int Y) a, (int X, int Y) b, bool first)
    {
        while (Math.Abs(b.X - a.X) + Math.Abs(b.Y - a.Y) > 1)
        {
            (int X, int Y) middle = ((a.X + b.X) / 2, (a.Y + b.Y) / 2);
            if (At(middle.X, middle.Y) == first)
                a = middle;
            else
                b = middle;
        }
        return new((a.X + b.X) / 2f, (a.Y + b.Y) / 2f);
    }

    private bool At(int x, int y)
    {
        (x, y) = (Math.Clamp(x, 0, _area.Side), Math.Clamp(y, 0, _area.Side));
        int key = y * (_area.Side + 1) + x;
        if (!_seen.TryGetValue(key, out bool covered))
            _seen.Add(key, covered = _covered(Math.Clamp(x / (float)_area.Side - 0.5f, -0.4999f, 0.4999f), Math.Clamp(y / (float)_area.Side - 0.5f, -0.4999f, 0.4999f)));
        return covered;
    }

    private void Take(IEnumerable<Vector2> shape) => _area.Add(shape.Select(p => p / _area.Side - new Vector2(0.5f)).ToArray());
}
