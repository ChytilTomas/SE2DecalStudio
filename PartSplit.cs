namespace SE2DecalStudio;

/// <summary>
/// Shares a decal out between the hull and the moving parts of blocks, such as door leaves. While the preview measures, a moving part counts as
/// a block of its own. A placed decal gets a further patch for each part under each of its boxes, with the numbers after those of the boxes; the part of
/// the picture on it still belongs to its block. No game types, so it can be tested offline.
/// </summary>
internal sealed class PartSplit<TBlock> where TBlock : class
{
    /// <summary>With the blocks only. Not the measured one, which stays as it is.</summary>
    public CoverageMap<TBlock> Coverage { get; }
    /// <summary>For each further patch: the moving part, its block, and the box that it is a piece of.</summary>
    public IReadOnlyList<(TBlock Part, TBlock Block, int Box)> Parts { get; }

    private PartSplit(CoverageMap<TBlock> coverage, IReadOnlyList<(TBlock, TBlock, int)> parts) => (Coverage, Parts) = (coverage, parts);

    /// <param name="measured">Its patches are the decal's boxes.</param>
    /// <param name="blockOf">The block that a moving part belongs to; null for what is a block itself.</param>
    /// <returns>Null if the decal is on no moving part.</returns>
    public static PartSplit<TBlock>? Of(CoverageMap<TBlock> measured, int boxes, Func<TBlock, TBlock?> blockOf)
    {
        var parts = new List<(TBlock, TBlock, int)>();
        var names = new (TBlock?, int)[measured.AllBlocks.Count];
        for (int i = 0; i < names.Length; i++)
        {
            (TBlock? own, int box) = (measured.AllBlocks[i], measured.Patches[i]);
            names[i] = (own, box);
            if (own == null || blockOf(own) is not { } block)
                continue;
            names[i] = (block, boxes + parts.Count);
            parts.Add((own, block, box));
        }
        return parts.Count == 0 ? null : new(measured.Renamed(names, boxes, parts.Select(p => p.Item3).ToArray()), parts);
    }
}

/// <summary>The numbers of patches in a save, where those on moving parts are listed apart: versions that do not know them show the rest.</summary>
internal static class PartNumbers
{
    /// <summary>For each entry of a coverage: the box it is in, also for those on moving parts.</summary>
    public static int[] BoxOfBlock(IEnumerable<int> patches, int boxes, IReadOnlyList<int> boxOfPart) =>
        patches.Select(p => p < boxes ? p : boxOfPart[p - boxes]).ToArray();

    /// <summary>For each entry of a coverage: the moving part it is on, or -1.</summary>
    public static int[] PartOfBlock(IEnumerable<int> patches, int boxes) => patches.Select(p => p < boxes ? -1 : p - boxes).ToArray();

    /// <summary>The other way round.</summary>
    /// <param name="boxOfBlock">Null: there is one box.</param>
    public static int[] Patches(int[]? boxOfBlock, int[] partOfBlock, int boxes) =>
        partOfBlock.Select((part, i) => part < 0 ? boxOfBlock?[i] ?? 0 : boxes + part).ToArray();

    /// <summary>For each box: whether a piece of it is on a moving part, so that it must not show there itself, and whether nothing at all is left for it.</summary>
    public static (bool[] Shared, bool[] Bare) Of(IReadOnlyCollection<int> patches, int boxes, IEnumerable<int> boxOfPart)
    {
        var (shared, bare) = (new bool[boxes], new bool[boxes]);
        foreach (int box in boxOfPart)
            shared[box] = true;
        for (int i = 0; i < boxes; i++)
            bare[i] = shared[i] && !patches.Contains(i);
        return (shared, bare);
    }
}
