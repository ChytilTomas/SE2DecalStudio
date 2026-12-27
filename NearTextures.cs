namespace SE2DecalStudio;

/// <summary>
/// Which textures the plugin loads itself: those of decals close to the player that the game leaves out, although it should show them.
/// Decides only, once a second. No game types, so it can be tested offline.
/// </summary>
/// <remarks>
/// The game can leave out a decal's texture up close: it stops loading for a ship that is more than 200 m away, and is not sure to start again for all of its parts;
/// or its room for textures is used up. A large picture has no small copy to show instead, so the decal cannot be seen at all.
/// </remarks>
/// <param name="most">Bytes that are held at the same time.</param>
internal sealed class NearTextures<T>(long most) where T : class
{
    /// <summary>A decal is near up to this many times its longer side (at 4K it is about 100 pixels long then), and up to so many metres: beyond 200 m the game leaves out on purpose.</summary>
    public const float NearSides = 15, NearMetres = 150;
    /// <summary>What is held stays so until it is this many times as far as near: it must not come and go.</summary>
    public const float Keep = 4;
    /// <summary>What is held keeps its room unless another one is clearly nearer: two must not take turns when the player walks between them.</summary>
    private const float First = 0.7f;
    /// <summary>Milliseconds. The game needs a moment for what it does load.</summary>
    public const long Patience = 2000, Stuck = 10000;

    /// <param name="Distance">Metres to the nearest decal with it.</param>
    /// <param name="Reach">1 is as far as near goes, see <see cref="ReachOf"/>.</param>
    internal readonly record struct Seen(T Texture, float Distance, float Reach, long Bytes, bool Loaded);

    /// <param name="Farthest">Metres the player was away since it was last loaded: more than 200 tells one cause from the other.</param>
    internal readonly record struct Missing(Seen Seen, float Farthest);

    private sealed class State
    {
        public long MissingSince = -1, HeldSince = -1;
        public float Farthest;
        public bool Told;
    }

    private readonly Dictionary<T, State> _states = new(ReferenceEqualityComparer.Instance);

    public int Held => _states.Values.Count(s => s.HeldSince >= 0);

    public static float ReachOf(float distance, float side) => MathF.Max(distance / (MathF.Max(side, 0.01f) * NearSides), distance / NearMetres);

    /// <param name="all">Every texture that a decal shows now, each once.</param>
    /// <returns>What to load and hold from now on, what to let go, and what is held but does not get loaded, told once.</returns>
    public (List<Missing> Load, List<T> Release, List<Seen> Failed) Decide(IReadOnlyCollection<Seen> all, long now)
    {
        var (load, release, failed) = (new List<Missing>(), new List<T>(), new List<Seen>());
        var shown = new HashSet<T>(all.Select(s => s.Texture), ReferenceEqualityComparer.Instance);
        foreach (T gone in _states.Keys.Where(t => !shown.Contains(t)).ToList())
        {
            if (_states[gone].HeldSince >= 0)
                release.Add(gone);
            _states.Remove(gone);
        }

        long held = 0;
        foreach (Seen seen in all.OrderBy(s => _states.TryGetValue(s.Texture, out State? known) && known.HeldSince >= 0 ? s.Reach * First : s.Reach))        // the nearest have the first claim on the room
        {
            if (!_states.TryGetValue(seen.Texture, out State? state))
                _states.Add(seen.Texture, state = new State());
            state.Farthest = seen.Loaded ? seen.Distance : MathF.Max(state.Farthest, seen.Distance);
            if (seen.Loaded || seen.Reach > 1)
                state.MissingSince = -1;
            else if (state.MissingSince < 0)
                state.MissingSince = now;

            bool holds = state.HeldSince >= 0;
            bool wanted = holds ? seen.Reach <= Keep : state.MissingSince >= 0 && now - state.MissingSince >= Patience;
            if (wanted && held + seen.Bytes <= most)
            {
                held += seen.Bytes;
                if (!holds)
                {
                    (state.HeldSince, state.Told) = (now, false);
                    load.Add(new(seen, state.Farthest));
                }
                else if (!seen.Loaded && !state.Told && now - state.HeldSince >= Stuck)
                {
                    state.Told = true;
                    failed.Add(seen);
                }
            }
            else if (holds)
            {
                (state.HeldSince, state.MissingSince) = (-1, -1);
                release.Add(seen.Texture);
            }
        }
        return (load, release, failed);
    }

    public void Clear() => _states.Clear();
}
