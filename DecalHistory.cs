namespace SE2DecalStudio;

/// <summary>Something that was placed or removed and can go and come back.</summary>
internal interface IUndoable
{
    /// <summary>Takes it away. False if it is not there any more.</summary>
    bool TakeAway();
    /// <summary>Puts it back as it was. False if that is no longer possible.</summary>
    bool PutBack();
}

/// <summary>
/// What the player did to the decals of this world, for undo and redo. A step whose decals are all gone for another reason, such as a
/// destroyed ship, is passed over, so that a key press always does something if anything is left to do.
/// No game types, so it can be tested offline. One thread only.
/// </summary>
internal sealed class DecalHistory(int limit = DecalHistory.Limit)
{
    public const int Limit = 100;

    private sealed record Step(string What, IReadOnlyList<IUndoable> Added, IReadOnlyList<IUndoable> Removed);

    /// <param name="What">What was done or undone.</param>
    /// <param name="Failed">Decals that could not go or come back.</param>
    public readonly record struct Result(string What, int Changed, int Failed);

    private readonly List<Step> _done = [], _undone = [];

    public int UndoCount => _done.Count;
    public int RedoCount => _undone.Count;

    /// <summary>The player did something new: there is nothing to redo after that.</summary>
    public void Did(string what, IReadOnlyList<IUndoable> added, IReadOnlyList<IUndoable> removed)
    {
        if (added.Count + removed.Count == 0)
            return;
        _undone.Clear();
        _done.Add(new Step(what, added, removed));
        if (_done.Count > limit)
            _done.RemoveAt(0);
    }

    /// <summary>Null: nothing left to undo.</summary>
    public Result? Undo() => Move(_done, _undone, s => (s.Added, s.Removed));
    public Result? Redo() => Move(_undone, _done, s => (s.Removed, s.Added));

    public void Clear()
    {
        _done.Clear();
        _undone.Clear();
    }

    private static Result? Move(List<Step> from, List<Step> to, Func<Step, (IReadOnlyList<IUndoable> Go, IReadOnlyList<IUndoable> Come)> sides)
    {
        while (from.Count > 0)
        {
            Step step = from[^1];
            from.RemoveAt(from.Count - 1);
            var (go, come) = sides(step);
            int changed = go.Count(d => d.TakeAway());
            changed += come.Count(d => d.PutBack());
            if (changed == 0)
                continue;       // nothing of it is left, in either direction
            to.Add(step);
            return new Result(step.What, changed, go.Count + come.Count - changed);
        }
        return null;
    }
}
