using System.Diagnostics;
using SE2DecalStudio;
using SE2DecalStudio.Content;

/// <summary>Pictures that are made while a world is loaded: exactly those that its decals ask for when their ships are there.</summary>
internal static class LoadingTests
{
    public static void Run(Action<string, bool> report)
    {
        DecalAsset asset = BlueprintTests.Assets[1];
        SavedDecal wrapped = BlueprintTests.Wrapped(2), flat = BlueprintTests.Decal(1);
        SavedCuts.Cut[] cuts = Cuts(wrapped);
        report("ahead: over an edge and on a door: each box and the piece on the door", cuts.Select(c => c.Index).SequenceEqual([0, 1, 2]));
        report("... the same as when the ship is there", Keys(cuts, asset).SequenceEqual(Expected(wrapped, asset)));
        report("... all of them different", Keys(cuts, asset).Distinct().Count() == 3);
        report("ahead: a flat decal on whole blocks shows its picture as it is", Cuts(flat).Length == 0);

        // Damage of earlier sessions.
        SavedDecal hurt = flat with { Gone = [1] };
        report("ahead: a flat one that has lost a block", Keys(Cuts(hurt), asset) is { Length: 1 } one && one.SequenceEqual(Expected(hurt, asset)));
        for (int gone = 0; gone < wrapped.Blocks.Length; gone++)
        {
            SavedDecal less = wrapped with { Gone = [gone] };
            report($"ahead: over an edge without block {gone}: not for the side that is gone", Cuts(less).Length == 2 && Keys(Cuts(less), asset).SequenceEqual(Expected(less, asset)));
        }
        report("ahead: nothing for one that has lost all", Cuts(wrapped with { Gone = [.. Enumerable.Range(0, wrapped.Blocks.Length)] }).Length == 0);

        // One that keeps clear of a lamp, without anything else.
        object block = new();
        var map = new CoverageMap<object>((_, _) => block);
        map.KeepClear(0, [new(-.1f, -.1f), new(.1f, -.1f), new(0, .1f)], 1f);
        SavedDecal lamp = flat with { Blocks = [[1, 0, 0]], Cells = map.SaveCells(), KeptClear = map.SaveClear(1) };
        report("ahead: a flat one over a lamp", Cuts(lamp) is { Length: 1 } l && l[0].Smooth && Keys(l, asset).SequenceEqual(Expected(lamp, asset)));

        // From older versions, and damaged files: these say so instead of making something wrong.
        SavedDecal bad = flat with { Cells = "nothing" };
        report("ahead: damaged cells are told", Throws(() => Cuts(bad)));

        SavedCuts.Cut[] Cuts(SavedDecal decal) => [.. SavedCuts.Of(decal, asset.Width, asset.Height)];
        static bool Throws(Action what) { try { what(); return false; } catch (InvalidDataException) { return true; } }
    }

    private static string[] Keys(IEnumerable<SavedCuts.Cut> cuts, DecalAsset asset) => [.. cuts.Select(c => PicturePieces.Key(asset, c.Cuts, c.Smooth, c.Skew, c.Piece))];

    /// <summary>What a decal asked for before there was <see cref="SavedCuts"/>, written down on its own.</summary>
    private static IEnumerable<string> Expected(SavedDecal saved, DecalAsset asset)
    {
        int boxes = saved.Patches?.Length ?? 1, parts = saved.Parts?.Length ?? 0;
        int[]? patches = saved.PartOfBlock == null ? saved.PatchOfBlock : PartNumbers.Patches(saved.PatchOfBlock, saved.PartOfBlock, boxes);
        string?[]? clear = saved.KeptClear == null ? null : [.. Enumerable.Range(0, boxes + parts).Select(i => saved.KeptClear.ElementAtOrDefault(i < boxes ? i : saved.Parts![i - boxes].Box))];
        var coverage = new CoverageMap<string>(saved.Cells, saved.Blocks.Select((b, i) => saved.Gone.Contains(i) ? null : string.Join(' ', b)), saved.Gone, patches, clear);
        var (shared, bare) = PartNumbers.Of(coverage.Patches, boxes, (saved.Parts ?? []).Select(p => p.Box));
        var all = Enumerable.Range(0, boxes + parts).Select(i => (Index: i, Of: i < boxes ? i : saved.Parts![i - boxes].Box))
            .Select(p => (p.Index, Masked: p.Index >= boxes || saved.Patches?[p.Of].Masked == true || shared[p.Of], Bare: p.Index < boxes && bare[p.Of], Skew: PictureSkew.Load(saved.Patches?[p.Of].Skew)))
            .Where(p => coverage.IsAlive(p.Index) || !coverage.HasCutsIn(p.Index)).ToList();
        var extents = coverage.Extents(boxes + parts);
        foreach (var patch in all)
        {
            if (patch.Bare || !(patch.Masked || patch.Skew != null || coverage.HasClear || coverage.HasCutsIn(patch.Index)))
                continue;
            var with = all.Where(p => p.Index == patch.Index || (coverage.HasClear ? !p.Bare : patch.Masked && p.Masked)).ToList();
            var piece = PicturePieces.Plan(asset.Width, asset.Height, with.Select(p => (p.Masked ? extents[p.Index] : PicturePieces.All, p.Skew)).ToArray(), PicturePieces.Budget((long)asset.Width * asset.Height))[with.IndexOf(patch)];
            yield return PicturePieces.Key(asset, coverage.Cuts(patch.Index, patch.Masked), patch.Masked || coverage.HasClear, patch.Skew, piece);
        }
    }

    /// <summary>How long it takes for a real save, which is only read: "bench-ahead" and the path of its decal file.</summary>
    public static void Measure(string path)
    {
        SavedWorld world = DecalFile.Examine(File.ReadAllBytes(path)).World!;
        long started = Stopwatch.GetTimestamp();
        var assets = new System.Collections.Concurrent.ConcurrentDictionary<string, DecalAsset>();
        Parallel.ForEach(world.Pictures, new ParallelOptions { MaxDegreeOfParallelism = 2 }, p =>
        {
            var (asset, picture) = DecalAsset.Restore(p.Key, p.Value);
            PictureStore.Keep(asset, picture);
            Dds.Write(new MemoryStream(), picture, (long)picture.Width * picture.Height > Dds.MaxExact);
            assets[p.Key] = asset;
        });
        Console.WriteLine($"{world.Pictures.Count} pictures unpacked: {Stopwatch.GetElapsedTime(started).TotalSeconds:0.0} s");
        int made = 0;
        foreach (SavedDecal decal in world.Decals.GroupBy(d => d.Asset).SelectMany(g => g))
        {
            DecalAsset asset = assets[decal.Asset];
            SavedCuts.Cut[] cuts = [.. SavedCuts.Of(decal, asset.Width, asset.Height)];
            Crew.For(cuts.Length, i => Dds.Write(new MemoryStream(), PicturePieces.Make(PicturePieces.Source(asset, cuts[i].Piece.Scale), cuts[i].Cuts, cuts[i].Smooth, cuts[i].Skew, cuts[i].Piece), cuts[i].Piece.Compress), 4);
            made += cuts.Length;
        }
        Console.WriteLine($"{made} pictures for {world.Decals.Count} decals: {Stopwatch.GetElapsedTime(started).TotalSeconds:0.0} s in all");
    }
}
