using SE2DecalStudio.Content;

namespace SE2DecalStudio;

/// <summary>
/// The pictures that a saved decal will need, said before its ship is there: they are made while the game loads the world. If one of its blocks turns out to be damaged, gone or
/// covered by a new one, that picture is another one and is made then. No game types, so it can be tested offline.
/// </summary>
internal static class SavedCuts
{
    /// <summary>A box of a decal, or a piece of one on a moving part.</summary>
    public readonly record struct Box(int Index, bool Masked, bool Bare, PictureSkew? Skew);

    /// <summary>One picture to make, see <see cref="PicturePieces.Make"/>.</summary>
    public readonly record struct Cut(int Index, CutMap Cuts, bool Smooth, PictureSkew? Skew, PicturePieces.Piece Piece);

    /// <summary>What the picture for one of the boxes holds, as sharp as those of the others that need one.</summary>
    /// <param name="boxes">All that the decal has, also those that are gone with their blocks.</param>
    /// <param name="at">Which of them.</param>
    /// <param name="slice">What a slice of it shows, instead of all of it.</param>
    public static PicturePieces.Piece PieceOf<TBlock>(int width, int height, CoverageMap<TBlock> coverage, IReadOnlyList<Box> boxes, int at, long budget, (float, float, float, float)? slice = null) where TBlock : class
    {
        Box one = boxes[at];
        int[] all = [.. Enumerable.Range(0, boxes.Count).Where(i => i == at || (coverage.HasClear ? !boxes[i].Bare : one.Masked && boxes[i].Masked))];
        var extents = coverage.Extents(Math.Max(coverage.Patches.DefaultIfEmpty(-1).Max(), boxes.Max(b => b.Index)) + 1);
        return PicturePieces.Plan(width, height, all.Select(i => (i == at && slice is { } only ? only : boxes[i].Masked ? extents[boxes[i].Index] : PicturePieces.All, boxes[i].Skew)).ToArray(), budget)[Array.IndexOf(all, at)];
    }

    /// <summary>All for one decal as it was saved, on whole blocks. None if it shows its picture as it is.</summary>
    /// <exception cref="InvalidDataException">Its cells are damaged.</exception>
    public static IEnumerable<Cut> Of(SavedDecal saved, int width, int height)
    {
        int count = saved.Patches?.Length ?? 1;
        SavedPart[] parts = saved.Parts ?? [];
        var coverage = new CoverageMap<object>(saved.Cells, saved.Blocks.Select(_ => new object()), saved.Gone, PatchesOf(saved), KeptClearOf(saved));
        var (shared, bare) = PartNumbers.Of(coverage.Patches, count, parts.Select(p => p.Box));
        var boxes = new List<Box>();
        for (int i = 0; i < count; i++)
            boxes.Add(new(i, (saved.Patches?[i].Masked ?? false) || shared[i], bare[i], PictureSkew.Load(saved.Patches?[i].Skew)));
        for (int i = 0; i < parts.Length; i++)
            if (Array.IndexOf(saved.PartOfBlock!, i) is >= 0 and var entry && saved.Blocks[entry].Length == 3 && !coverage.Gone.Contains(entry))
                boxes.Add(new(count + i, true, false, PictureSkew.Load(saved.Patches?[parts[i].Box].Skew)));
        boxes.RemoveAll(b => coverage.HasCutsIn(b.Index) && !coverage.IsAlive(b.Index));
        long budget = PicturePieces.Budget((long)width * height);
        for (int i = 0; i < boxes.Count; i++)
        {
            Box box = boxes[i];
            if (!box.Bare && (box.Masked || box.Skew != null || coverage.HasClear || coverage.HasCutsIn(box.Index)))
                yield return new(box.Index, coverage.Cuts(box.Index, box.Masked), box.Masked || coverage.HasClear, box.Skew, PieceOf(width, height, coverage, boxes, i, budget));
        }
    }

    /// <summary>For each of its blocks the box or the piece on it. Null: there is only one box.</summary>
    public static int[]? PatchesOf(SavedDecal saved) => saved.PartOfBlock == null ? saved.PatchOfBlock : PartNumbers.Patches(saved.PatchOfBlock, saved.PartOfBlock, saved.Patches?.Length ?? 1);

    /// <summary>A piece keeps clear of the same places as its box.</summary>
    public static string?[]? KeptClearOf(SavedDecal saved) => saved.KeptClear is not { } clear ? null
        : [.. Enumerable.Range(0, saved.Patches?.Length ?? 1).Select(clear.ElementAtOrDefault), .. (saved.Parts ?? []).Select(p => clear.ElementAtOrDefault(p.Box))];
}
