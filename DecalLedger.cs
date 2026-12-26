namespace SE2DecalStudio;

/// <summary>
/// Who owns which decal, so that every decal is destroyed exactly once. A decal belongs to one grid and
/// to the blocks it covers; it goes when the grid goes, or when the last of those blocks goes.
/// Each owner is watched once however many decals use it, and released with the last one.
/// No game types, so it can be tested offline. One thread only.
/// </summary>
/// <param name="watch">Start reporting this owner's removal through <see cref="OwnerRemoved"/>.</param>
/// <param name="unwatch">Stop. Not called for an owner that was itself removed.</param>
/// <param name="destroy">Destroy the decal. Called once per decal, after it has left the ledger.</param>
internal sealed class DecalLedger<TOwner, TDecal>(Action<TOwner> watch, Action<TOwner> unwatch, Action<TDecal> destroy)
    where TOwner : class
{
    private sealed record Entry(TDecal Decal, TOwner Grid, HashSet<TOwner> Blocks);

    private readonly List<Entry> _entries = new();
    private readonly Dictionary<TOwner, int> _watched = new(ReferenceEqualityComparer.Instance);

    public int Count => _entries.Count;
    public int Watched => _watched.Count;
    public int Created { get; private set; }
    public int Destroyed { get; private set; }

    /// <summary>Newest first.</summary>
    public IEnumerable<TDecal> Decals
    {
        get
        {
            for (int i = _entries.Count - 1; i >= 0; i--)
                yield return _entries[i].Decal;
        }
    }

    /// <param name="blocks">Blocks the decal covers. If empty, only the grid's removal ends the decal.</param>
    public void Add(TDecal decal, TOwner grid, IEnumerable<TOwner> blocks)
    {
        var entry = new Entry(decal, grid, new HashSet<TOwner>(blocks, ReferenceEqualityComparer.Instance));
        _entries.Add(entry);
        Created++;
        Acquire(grid);
        foreach (TOwner block in entry.Blocks)
            Acquire(block);
    }

    /// <summary>Puts a decal where another one was in the order, and destroys that one. Added as a new one if the other is not there.</summary>
    public void Replace(TDecal old, TDecal decal, TOwner grid, IEnumerable<TOwner> blocks)
    {
        Add(decal, grid, blocks);
        int index = _entries.FindIndex(e => EqualityComparer<TDecal>.Default.Equals(e.Decal, old));
        if (index < 0 || index == _entries.Count - 1)
            return;
        Entry added = _entries[^1];
        _entries.RemoveAt(_entries.Count - 1);
        _entries.Insert(index + 1, added);
        DropAt(index);
    }

    /// <summary>Destroys the newest decal that matches. False if there is none.</summary>
    public bool RemoveFirst(Predicate<TDecal> match, out TDecal removed)
    {
        for (int i = _entries.Count - 1; i >= 0; i--)
        {
            removed = _entries[i].Decal;
            if (!match(removed))
                continue;
            DropAt(i);
            return true;
        }
        removed = default!;
        return false;
    }

    /// <summary>A grid or block is gone. Returns the decals destroyed, and those that lost a block but stay.</summary>
    public (List<TDecal> Removed, List<TDecal> Kept) OwnerRemoved(TOwner owner)
    {
        var removed = new List<TDecal>();
        var kept = new List<TDecal>();
        if (!_watched.Remove(owner))
            return (removed, kept);
        for (int i = _entries.Count - 1; i >= 0; i--)
        {
            Entry entry = _entries[i];
            bool lostBlock = entry.Blocks.Remove(owner);
            if (ReferenceEquals(entry.Grid, owner) || (lostBlock && entry.Blocks.Count == 0))
            {
                removed.Add(entry.Decal);
                DropAt(i);
            }
            else if (lostBlock)
                kept.Add(entry.Decal);
        }
        return (removed, kept);
    }

    public int Clear()
    {
        int count = _entries.Count;
        while (_entries.Count > 0)
            DropAt(_entries.Count - 1);
        return count;
    }

    private void DropAt(int index)
    {
        Entry entry = _entries[index];
        _entries.RemoveAt(index);
        Destroyed++;
        Release(entry.Grid);
        foreach (TOwner block in entry.Blocks)
            Release(block);
        destroy(entry.Decal);
    }

    private void Acquire(TOwner owner)
    {
        if (_watched.TryGetValue(owner, out int uses))
        {
            _watched[owner] = uses + 1;
            return;
        }
        _watched.Add(owner, 1);
        watch(owner);
    }

    private void Release(TOwner owner)
    {
        if (!_watched.TryGetValue(owner, out int uses))
            return;     // the owner that was just removed
        if (uses > 1)
        {
            _watched[owner] = uses - 1;
            return;
        }
        _watched.Remove(owner);
        unwatch(owner);
    }
}
