namespace SE2DecalStudio;

/// <summary>A surface that a line through the box of a decal meets.</summary>
/// <param name="At">Metres from the front of the box.</param>
/// <param name="Own">Of what the decal was placed on, not of a block that came later.</param>
/// <param name="Front">It faces the front of the box: the line goes in there. Otherwise it comes out.</param>
/// <param name="Faint">So steep that nothing of the decal shows on it.</param>
internal readonly record struct Crossing(float At, bool Own, bool Front, bool Faint = false);

/// <summary>A shallow box in the place of a part of a deep one.</summary>
/// <param name="From">Metres from the front of the deep one, as To.</param>
/// <param name="Keep">Where it must not show.</param>
internal sealed record Slice(float From, float To, ClearArea Keep)
{
    /// <summary>The renderer fades a decal towards the front and the back of its box: here within this, in metres.</summary>
    public const float Fade = 0.007f;

    public bool SameAs(Slice other) => MathF.Abs(From - other.From) < 0.001f && MathF.Abs(To - other.To) < 0.001f && Keep.SameAs(other.Keep);
}

/// <summary>
/// Finds where a decal shows on blocks that came later, and what to do about it. The renderer paints everything in the box of a decal, at any depth, and surfaces that face away from it just
/// as those that face it. Where only a new block is met, the picture is cut away. Where the same part of the picture lies on the decal's own surface and, at another depth, on a new
/// block as well, that would take it from both: so that part leaves the box and gets a shallow one around the own surface. Think of a picture under an overhang that comes to stand on a floor.
/// No game types, so it can be tested offline.
/// </summary>
internal sealed class DepthSearch
{
    public enum Finding
    {
        /// <summary>No new block, or it is hidden, or nothing shows on it.</summary>
        Nothing,
        /// <summary>Only a new block, or it is too near to tell them apart.</summary>
        Other,
        /// <summary>The own surface, and apart from it a new block.</summary>
        Both,
    }

    /// <summary>One line through the box.</summary>
    /// <param name="Own">How deep the own surface is, in metres.</param>
    /// <param name="Before">Where the last new block before it ends; negative if there is none in the box.</param>
    /// <param name="After">Where the first one behind it can be seen; infinite if there is none.</param>
    public readonly record struct Verdict(Finding Found, float Own = 0f, float Before = -1f, float After = float.PositiveInfinity);

    /// <summary>Metres that a line should begin before the box: whether a surface lies inside a new block shows only where that begins.</summary>
    public const float Lead = 5f;

    private const float Near = 0.025f;      // metres: nearer than that a slice cannot tell two apart
    private const float Margin = 0.015f;    // a slice reaches at least that far to both sides of its surface: what is seen can lie a little beside what a ray finds, and it fades
    private const float Spare = 0.005f, Behind = 0.015f;    // that much further before and behind it, if it can
    private const float Step = 0.0025f;     // how fine its place is looked for
    private const float Flush = 0.002f;     // of two that lie in one plane, the own one counts
    private const float Rounding = 0.00001f;
    private const float Air = 0.01f;        // with less between them nobody can see it

    private readonly Dictionary<(float, float), Verdict> _judged = [];
    private readonly Func<float, float, Verdict> _judge;
    private readonly IEnumerator<bool> _work;
    private Func<bool> _pause = null!;

    /// <summary>Where the deep box must not show; null: everywhere it may.</summary>
    public ClearArea? Area { get; private set; }
    /// <summary>Of that, where nothing of the decal shows any more, also not in a slice.</summary>
    public ClearArea? Gone { get; private set; }
    public IReadOnlyList<Slice> Slices { get; private set; } = [];
    /// <summary>Points where both are met and that no slice was left for: where the new block is in front, it shows on neither.</summary>
    public int Left { get; private set; }
    public int Looks => _judged.Count;

    /// <param name="side">Cells of the results, see <see cref="ClearArea"/>.</param>
    /// <param name="where">See <see cref="OverlapSearch"/>, as shows.</param>
    /// <param name="depth">Of the box, in metres.</param>
    /// <param name="slices">As many at the most.</param>
    /// <param name="overlap">In cells, see <see cref="Overlap"/>.</param>
    /// <param name="judge">See <see cref="Judge"/>.</param>
    public DepthSearch(int side, IReadOnlyList<(float X1, float Y1, float X2, float Y2)> where, Func<float, float, float, float, bool> shows, float depth, int slices, int overlap, Func<float, float, Verdict> judge)
    {
        _judge = judge;
        _work = Search(side, where, shows, depth, slices, overlap).GetEnumerator();
    }

    /// <summary>How many cells a slice reaches into the deep box. A pixel of a cut picture is empty if any of it must stay free, so with less than two pixels there would be a gap between them. Four, for a picture that is made less sharp.</summary>
    /// <param name="pixels">Along the longer side of the picture.</param>
    public static int Overlap(int side, int pixels) => (int)Math.Clamp(MathF.Ceiling(4f * side / pixels), 2f, side / 16f);

    /// <summary>What one line through the box means.</summary>
    /// <param name="line">All that it meets, from <see cref="Lead"/> before the box on; will be sorted.</param>
    /// <param name="depth">Of the box.</param>
    /// <param name="slices">Whether the box can be sliced.</param>
    public static Verdict Judge(List<Crossing> line, float depth, bool slices)
    {
        line.Sort(static (a, b) => a.At.CompareTo(b.At));
        int at = line.FindIndex(c => c.Own && c.Front && c.At >= 0f);
        if (at < 0 || line[at].At > depth)
            return new(line.Exists(c => !c.Own && c.At >= 0f && c.At <= depth && (c.Front || !c.Faint)) ? Finding.Other : Finding.Nothing);
        float own = line[at].At;
        // What comes out right there touches it.
        int last = line.FindLastIndex(c => !c.Own && c.At < (c.Front ? own - Flush : own + Flush));
        // It lies inside a new block, maybe one that begins right where another one ends.
        if (last >= 0 && (line[last].Front || line.Exists(c => !c.Own && c.Front && c.At < own - Flush && c.At >= line[last].At - Flush)))
            return new(Finding.Other, own);
        float before = last >= 0 && line[last] is { At: >= 0f, Faint: false } ? line[last].At : -1f, after = float.PositiveInfinity;
        if (before >= 0f && (!slices || own - before < Near))
            return new(Finding.Other, own);
        for (int i = at + 1; slices && i < line.Count && line[i].At <= depth && after > depth; i++)
            if (line[i] is { Own: false, Front: true, Faint: false } && !line[i - 1].Front && line[i].At - line[i - 1].At > Air && line[i].At - own >= Near)
                after = line[i].At;
        return new(before >= 0f || after <= depth ? Finding.Both : Finding.Nothing, own, before, after);
    }

    /// <summary>Goes on until it is done, then true, or until it is told to pause.</summary>
    public bool Work(Func<bool> pause)
    {
        _pause = pause;
        return !_work.MoveNext();
    }

    private IEnumerable<bool> Search(int side, IReadOnlyList<(float X1, float Y1, float X2, float Y2)> where, Func<float, float, float, float, bool> shows, float depth, int slices, int overlap)
    {
        OverlapSearch search = For(v => v.Found != Finding.Nothing);
        while (!search.Work(_pause))
            yield return true;
        if (search.Area == null)
            yield break;
        var places = new List<(float From, float To)>();
        List<Verdict> open = Open();
        while (places.Count < slices && open.Count > 0 && Best(open, depth) is { } place)
        {
            places.Add(place);
            open = Open();
        }
        Left = open.Count;
        // Without a slice: rather not at all than on a new block that is in front.
        bool Lost(Verdict v) => v.Found == Finding.Other || v.Found == Finding.Both && v.Before >= 0f && In(v) < 0;
        if (open.Count > 0)
        {
            search = For(v => Lost(v) || In(v) >= 0);
            while (!search.Work(_pause))
                yield return true;
        }
        ClearArea? area = search.Area, gone = area;
        var made = new List<Slice>();
        if (places.Count > 0)
        {
            search = For(Lost);
            while (!search.Work(_pause))
                yield return true;
            gone = search.Area;
        }
        for (int i = 0; i < places.Count; i++)
        {
            search = For(v => In(v) == i);
            while (!search.Work(_pause))
                yield return true;
            if (search.Area is not { } part)
                continue;
            // It may lie over another one, but never where a new block would be in it.
            var (from, to) = places[i];
            search = For(v => v.Found == Finding.Other || v.Found == Finding.Both && !Fits(v, from, to));
            while (!search.Work(_pause))
                yield return true;
            ClearArea keep = part.Widened(overlap).Inverted();
            made.Add(new(from, to, search.Area is { } wrong ? keep.With(wrong) : keep));
        }
        (Area, Gone, Slices) = (area, gone, made);

        OverlapSearch For(Predicate<Verdict> covered) => new(side, where, shows, (x, y) => covered(At(x, y)));
        List<Verdict> Open() => [.. _judged.Values.Where(v => v.Found == Finding.Both && In(v) < 0)];
        int In(Verdict v) => v.Found != Finding.Both ? -1 : places.FindIndex(p => Fits(v, p.From, p.To));
    }

    /// <summary>Whether a box between these two shows the own surface there and no new block.</summary>
    private static bool Fits(Verdict v, float from, float to) => from >= v.Before - Rounding && from <= v.Own - Margin + Rounding && to >= v.Own + Margin - Rounding && to <= v.After + Rounding;

    /// <summary>The place for a slice that is right for most of them, as far as it gets from what it has to leave out.</summary>
    private static (float From, float To)? Best(List<Verdict> open, float depth)
    {
        // Each allows a range of beginnings and a range of ends: a rectangle in a map of all pairs. Its corners are noted, and the sums are how many allow a pair.
        // One step before the box and one behind it: a slice may reach beyond it.
        int steps = (int)MathF.Ceiling((depth + 2f * Margin) / Step) + 1, wide = steps + 1;
        var count = new int[wide * wide];
        foreach (Verdict v in open)
        {
            (int x1, int x2) = (First(v.Before >= 0f ? v.Before : -Margin), Last(v.Own - Margin));
            (int y1, int y2) = (First(v.Own + Margin), Last(MathF.Min(v.After, depth + Margin)));
            if (x1 > x2 || y1 > y2)
                continue;
            count[y1 * wide + x1]++;
            count[y1 * wide + x2 + 1]--;
            count[(y2 + 1) * wide + x1]--;
            count[(y2 + 1) * wide + x2 + 1]++;
        }
        for (int y = 0; y < wide; y++)
            for (int x = 1; x < wide; x++)
                count[y * wide + x] += count[y * wide + x - 1];
        for (int y = 1; y < wide; y++)
            for (int x = 0; x < wide; x++)
                count[y * wide + x] += count[(y - 1) * wide + x];
        int most = count.Max();
        if (most <= 0)
            return null;
        // Of all that are as good, one near to the surface: not every point was looked at.
        int[] from = [.. Enumerable.Range(0, wide * wide).Where(i => count[i] == most).Select(i => i % wide).Distinct().Order()];
        int begin = from.Last(x => x <= Math.Max(from[^1] - (int)(Spare / Step), from[0]));
        int[] to = [.. Enumerable.Range(0, wide).Where(y => count[y * wide + begin] == most)];
        return (Metres(begin), Metres(to.Last(y => y <= to[0] + (int)(Behind / Step))));

        // Rounded to the safe side; a little for the sums of fractions.
        int First(float at) => Math.Clamp((int)MathF.Ceiling((at + Margin) / Step - 0.001f), 0, steps - 1);
        int Last(float at) => Math.Clamp((int)MathF.Floor((at + Margin) / Step + 0.001f), 0, steps - 1);
        static float Metres(int step) => step * Step - Margin;
    }

    private Verdict At(float x, float y)
    {
        if (!_judged.TryGetValue((x, y), out var found))
            _judged.Add((x, y), found = _judge(x, y));
        return found;
    }
}
