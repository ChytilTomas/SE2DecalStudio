using System.Numerics;
using System.Text.Json;
using SE2DecalStudio.Content;

/// <summary>Phase 7.2: decals that follow their blocks onto another ship, with a part of one, and away and back with the game's own undo.</summary>
internal static class MovedTests
{
    private static string Text(SavedDecal? decal) => decal == null ? "none" : JsonSerializer.Serialize(decal, WorldFile.Json);

    /// <summary>All 24 directions a block can have, as whole numbers: a turn by one of these and one by its quaternion must be the same.</summary>
    private static readonly (Quaternion Turn, Func<Vector3, Vector3> Exact)[] Turns = (
        from x in new[] { Vector3.UnitX, -Vector3.UnitX, Vector3.UnitY, -Vector3.UnitY, Vector3.UnitZ, -Vector3.UnitZ }
        from y in new[] { Vector3.UnitX, -Vector3.UnitX, Vector3.UnitY, -Vector3.UnitY, Vector3.UnitZ, -Vector3.UnitZ }
        where Vector3.Dot(x, y) == 0f
        let z = Vector3.Cross(x, y)
        select (Quaternion.CreateFromRotationMatrix(new Matrix4x4(x.X, x.Y, x.Z, 0, y.X, y.Y, y.Z, 0, z.X, z.Y, z.Z, 0, 0, 0, 0, 1)), (Func<Vector3, Vector3>)(v => v.X * x + v.Y * y + v.Z * z))).ToArray();

    private static Vector3 V(float[] a) => new(a[0], a[1], a[2]);
    private static Quaternion Q(float[] a) => new(a[0], a[1], a[2], a[3]);
    private static bool Near(Vector3 a, Vector3 b) => (a - b).Length() < 1e-3f;
    private static Cell Round(Vector3 v) => new((int)MathF.Round(v.X), (int)MathF.Round(v.Y), (int)MathF.Round(v.Z));
    private static Vector3 At(int[] cell) => new Vector3(cell[0], cell[1], cell[2]) * 0.25f;

    public static void Run(Action<string, bool> check)
    {
        Place(check);
        Parts(check);
        Undo(check);
        Steps(check);
    }

    private static void Place(Action<string, bool> check)
    {
        var offset = new Vector3(-12.25f, 200.5f, 7f);
        bool found = true, corners = true, aims = true, cells = true, rest = true, sound = true;
        foreach (var (turn, exact) in Turns)
            foreach (var own in Turns.Select(t => t.Turn).Append(Quaternion.Identity))
            {
                // As the game does it, with its small errors, far from the middle of a large ship.
                Vector3 was = new(300.25f, -80.5f, 41.75f), now = exact(was) + offset + new Vector3(2e-4f, -2e-4f, 1e-4f);
                Quaternion noise = Quaternion.Normalize(turn + new Quaternion(1e-6f, -1e-6f, 1e-6f, 0f));
                found &= Shift.Of(was, own, now, noise * own) is { } shift && Near(shift.By, offset) && Near(shift.Point(was), exact(was) + offset) && shift.Moves(was, now) && !shift.Moves(was, now + new Vector3(0.25f, 0, 0));
                found &= Shift.Of(was, own, now, Quaternion.Negate(noise * own)) is { } other && Near(other.Point(was), exact(was) + offset);
            }
        check($"what was done to a block tells how the copy was moved, {Turns.Length} directions, {Turns.Length + 1} directions of the block", found && Turns.Length == 24);
        check("anything but quarter turns and whole cells is not taken for one", Shift.Of(default, Quaternion.Identity, new(0.1f, 0, 0), Quaternion.Identity) == null
            && Shift.Of(default, Quaternion.Identity, default, Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.3f)) == null && Shift.Of(default, Quaternion.Identity, new(float.NaN, 0, 0), Quaternion.Identity) == null
            && Shift.Of(default, new Quaternion(0, 0, 0, 0), default, Quaternion.Identity) == null);

        foreach (var (turn, exact) in Turns)
            foreach (SavedDecal decal in new[] { BlueprintTests.Decal(3), BlueprintTests.Wrapped(5) })
            {
                Shift shift = Shift.Of(default, Quaternion.Identity, offset, turn)!.Value;
                Dictionary<Cell, Cell> map = decal.Blocks.DistinctBy(b => (b[0], b[1], b[2])).ToDictionary(b => new Cell(b[0], b[1], b[2]), b => Round((exact(At(b)) + offset) * 4f));
                SavedDecal moved = decal.Moved(shift, map)!;
                SavedPatch[] before = decal.Patches ?? [new(decal.Position, decal.Orientation, decal.Size, 0, 0, false)], after = moved.Patches ?? [new(moved.Position, moved.Orientation, moved.Size, 0, 0, false)];
                foreach (var (b, a) in before.Zip(after))
                    foreach (Vector3 corner in new Vector3[] { new(1, 1, 1), new(-1, 1, 1), new(1, -1, 1), new(1, 1, -1) })
                        corners &= Near(exact(V(b.Position) + Vector3.Transform(corner * V(b.Size) / 2, Q(b.Orientation))) + offset, V(a.Position) + Vector3.Transform(corner * V(a.Size) / 2, Q(a.Orientation)));
                corners &= before.Length == after.Length && (decal.Patches == null || moved.Position.SequenceEqual(moved.Patches![0].Position));
                var (from, to) = (decal.AimedAt(), moved.AimedAt());
                aims &= Near(exact(from.Position) + offset, to.Position) && Near(exact(from.Normal), to.Normal) && Near(exact(from.Top), to.Top);
                cells &= moved.Blocks.Zip(decal.Blocks).All(p => Near(At(p.First), exact(At(p.Second)) + offset)) && moved.Gone.SequenceEqual(decal.Gone);
                // Everything else is as it was. Put back what may change, and compare all of it.
                rest &= Text(moved with
                {
                    Position = decal.Position, Orientation = decal.Orientation, Aim = decal.Aim, Blocks = decal.Blocks,
                    Patches = moved.Patches?.Zip(decal.Patches!).Select(p => p.First with { Position = p.Second.Position, Orientation = p.Second.Orientation }).ToArray(),
                }) == Text(decal);
                SavedWorld saved = WorldFile.Read(WorldFile.Make(new SavedWorld([moved], new Dictionary<int, double[]>(), BlueprintTests.Assets.ToDictionary(a => a.Id, a => a.Png))), out _);
                sound &= saved.Decals.Count == 1 && Text(saved.Decals[0]) == Text(moved);
            }
        check("every corner of every box is where the block under it went, also of a wrapped one", corners);
        check("so are the middle, its direction and its top, for changing it later", aims);
        check("it knows its blocks by their new places", cells);
        check("sizes, cells, text, icon, picture, skew, lamps kept clear and pieces on moving parts stay as they are", rest);
        check("it can be saved and loaded", sound);

        SavedDecal wide = BlueprintTests.Decal(3), old = wide.Moved(new(Quaternion.Identity, default), new Dictionary<Cell, Cell> { [new(3, 0, 0)] = new(3, 0, 0) })!;
        check("one block did not come along: that part is cut away", old.Gone.Length == 1 && old.Blocks[old.Gone[0]].Length == 0 && old.Blocks.Count(b => b.Length == 3) == 1);
        check("none did: no decal", wide.Moved(new(Quaternion.Identity, default), new Dictionary<Cell, Cell>()) == null);
        check("  and none if it never knew its blocks", (wide with { Blocks = [[], []] }).Moved(new(Quaternion.Identity, default), new Dictionary<Cell, Cell> { [new(3, 0, 0)] = new(3, 0, 0) }) == null);
        check("a file with an odd middle is no problem", (wide with { Aim = [1f, 2f] }).Moved(new(Quaternion.Identity, default), new Dictionary<Cell, Cell> { [new(3, 0, 0)] = new(3, 0, 0) }) is { Aim: null });
    }

    private static HashSet<Cell> Cells(params (int, int, int)[] at) => at.Select(c => new Cell(c.Item1, c.Item2, c.Item3)).ToHashSet();

    private static void Parts(Action<string, bool> check)
    {
        SavedDecal decal = BlueprintTests.Decal(3);
        HashSet<Cell> both = Cells((3, 0, 0), (4, 0, 0)), left = Cells((3, 0, 0), (9, 9, 9));
        check("a copy with all blocks: the very same decal", ReferenceEquals(decal.On(both, false), decal) && ReferenceEquals(decal.On(both, true), decal));
        SavedDecal half = decal.On(left, true)!;
        check("a copy with one of two: the other part is cut away", half.Gone.Length == 1 && decal.Blocks[half.Gone[0]][0] == 4 && Text(half with { Gone = [] }) == Text(decal));
        check("  and stays away if that block is there in a copy of the copy", half.On(both, true)!.Gone.SequenceEqual(half.Gone) && half.On(Cells((4, 0, 0)), true) == null);
        check("a copy with none: no decal", decal.On(Cells((9, 9, 9)), false) == null && decal.On(Cells(), true) == null);
        SavedDecal unsure = decal with { Blocks = [decal.Blocks[0], []] };
        check("a block that is not known: stays with a whole ship, not with a part of one", unsure.On(both, false)!.Gone.Length == 0 && unsure.On(both, true)!.Gone.SequenceEqual([1]));
        SavedDecal unknown = decal with { Blocks = [[], []] };
        check("  a decal of which no block is known, the same", ReferenceEquals(unknown.On(both, false), unknown) && unknown.On(both, true) == null);
        SavedDecal wrapped = BlueprintTests.Wrapped(5);      // on 5, 6 and 7, all of row 1, the last one a door
        check("a wrapped one with a door: without the door", wrapped.On(Cells((5, 1, 0), (6, 1, 0)), true) is { } bare && bare.Gone.All(i => wrapped.Blocks[i][0] == 7) && bare.Gone.Length > 0);
    }

    private static readonly Dictionary<string, byte[]> Pictures = BlueprintTests.Assets.ToDictionary(a => a.Id, a => a.Png);

    private static void Undo(Action<string, bool> check)
    {
        SavedDecal a = BlueprintTests.Decal(0), b = BlueprintTests.Decal(1, 1), c = BlueprintTests.Decal(5, 2);     // on 0 1, 1 2, 5 6
        check("blocks without decals go: nothing to remember", TakenDecals.Of([a, b, c], Cells((3, 0, 0), (0, 1, 0)), Pictures) == null);
        TakenDecals taken = TakenDecals.Of([a, b, c], Cells((0, 0, 0), (1, 0, 0)), Pictures)!;
        check("two blocks go: the decal on both, and a part of the one that is on another one too", taken.Whole.SequenceEqual([a]) && taken.Parts is [var part] && ReferenceEquals(part.Mark, b.Mark) && part.Blocks is [var index] && b.Blocks[index][0] == 1);
        check("  with the picture and the places of the blocks", taken.Pictures.Keys.SequenceEqual([a.Asset]) && taken.Cells.SetEquals(Cells((0, 0, 0), (1, 0, 0))));
        SavedDecal cut = b with { Gone = [taken.Parts[0].Blocks[0]] };
        check("a decal that has lost a block before goes with the other one", TakenDecals.Of([cut], Cells((2, 0, 0)), Pictures) is { Whole: [var whole], Parts: [] } && whole.Gone.SequenceEqual(cut.Gone));
        check("  but not with the lost one: another block may be there now", TakenDecals.Of([cut], Cells((1, 0, 0)), Pictures) == null);
        check("it remembers how they lay on each other", taken.Order.SequenceEqual([a.Mark, b.Mark, c.Mark]));
        SavedDecal onB = BlueprintTests.Decal(2, 3), onC = BlueprintTests.Decal(5, 3), since = BlueprintTests.Decal(0, 3);
        object[] order = [c.Mark, a.Mark, b.Mark, onB.Mark, onC.Mark];
        string Over(SavedDecal back, params SavedDecal[] drawn) => string.Join(" ", TakenDecals.Above(back, order, drawn).Select(d => Array.FindIndex([a, b, c, onB, onC, since], x => ReferenceEquals(x.Mark, d.Mark))));
        check("back between others: what lay on it is put on top again, and what lay on that", Over(a, c, b, onB, onC) == "1 3");
        check("  nothing that lay below it, or beside it", Over(onB, c, a, b, onC) == "" && Over(c, a, b, onB, onC) == "4");
        check("  also one whose part on the same block is only on its way back", Over(a, b with { Gone = taken.Parts[0].Blocks }) == "1");
        check("  and one that was placed since", Over(a, onC, since) == "5");
        check("the part comes back", taken.Parts[0].Mend(cut).Gone.Length == 0);
        check("  not on another decal, nor if the player has changed this one meanwhile", taken.Parts[0].Mend(c with { Gone = [0, 1] }).Gone.Length == 2 && taken.Parts[0].Mend(cut with { Blocks = [.. cut.Blocks] }).Gone.Length == 1);
    }

    private static void Steps(Action<string, bool> check)
    {
        SavedDecal a = BlueprintTests.Decal(0, grid: 1), b = BlueprintTests.Decal(1, grid: 1), c = BlueprintTests.Decal(5, grid: 2), far = BlueprintTests.Decal(6, grid: 3);
        static string Show(List<SavedDecal> decals, int unsure) => string.Join(" ", decals.Select((d, i) => $"{(i == unsure ? "| " : "")}{d.Blocks[0][0]}@{d.Grid}{(d.Gone.Length > 0 ? "-" + string.Join("", d.Gone) : "")}"));
        static string After(IReadOnlyList<SavedDecal> before, int unsure, params DecalStep[] steps) => Show(DecalStep.After(before, ref unsure, steps), unsure);
        SavedDecal[] all = [a, b, c, far];
        ShipDecals copy = ShipDecals.Of([a, b], Pictures);
        TakenDecals taken = TakenDecals.Of([a, b], Cells((0, 0, 0), (1, 0, 0)), Pictures)!;
        var gone = new DecalStep { Gone = (1, taken) };
        var back = new DecalStep { Come = taken.Whole, Back = taken.Parts };
        string cut = b.Without(taken.Parts[0].Blocks).Gone[0] + "";
        check("nothing happened", After(all, 3) == "0@1 1@1 5@2 | 6@3");
        check("decals come: at the end, where the server is asked for their ship", After(all, 3, new DecalStep { Come = copy.For(2) }) == "0@1 1@1 5@2 | 6@3 0@2 1@2");
        check("blocks go", After(all, 3, gone) == $"1@1-{cut} 5@2 | 6@3");
        check("  and come back: the same decals, each once", After(all, 3, gone, back) == "1@1 5@2 | 6@3 0@1");
        check("  and go again", After(all, 3, gone, back, gone) == $"1@1-{cut} 5@2 | 6@3");
        ShipDecals same = ShipDecals.Of([a], Pictures) with { Was = 1 };
        var again = new DecalStep { Number = (1, 9), Come = same.For(9) };
        check("a ship comes back with another number: its decals once, one placed since then too", After(all, 3, again) == "5@2 | 1@9 6@3 0@9");
        check("  the very same decals, copies are others", ReferenceEquals(same.For(9)[0].Mark, a.Mark) && !ReferenceEquals(copy.For(9)[0].Mark, a.Mark));
        var steps = new[] { gone, back, new DecalStep { Come = copy.For(2) }, again, new DecalStep { Gone = (2, TakenDecals.Of([c], Cells((5, 0, 0), (6, 0, 0)), Pictures)!) } };
        int once = 3;
        List<SavedDecal> end = DecalStep.After(all, ref once, steps);
        int twice = once;
        List<SavedDecal> late = DecalStep.After(end, ref twice, steps);
        check($"asked too late, when all of it was done already: the same ({Show(end, once)})", Show(late, twice) == Show(end, once) && end.Select(d => d.Mark).Distinct().Count() == end.Count);
    }
}
