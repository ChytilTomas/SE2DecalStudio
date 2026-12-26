using System.Text.Json;

namespace SE2DecalStudio.Content;

/// <summary>
/// Ships that the player does not want decals of a blueprint for, so that they are not suggested again, also if the world was left without saving it. One small
/// file for all worlds. Without it, or if it is damaged, the suggestions just come once more. Any thread.
/// </summary>
internal sealed class Dismissed(string path, Action<string> log)
{
    private const int Most = 1000;

    /// <param name="World">Our own number of the world, see <see cref="WorldOrigin"/>.</param>
    /// <param name="Number">The game's number of the ship. Back in an older save, the game gives those that came later to other ships.</param>
    /// <param name="Fingerprint">What it was built of then: so another ship with its number is not taken for it.</param>
    private sealed record Ship(Guid World, int Number, string Fingerprint);

    private readonly Lock _lock = new();
    private List<Ship>? _ships;

    /// <summary>Also if it was dismissed in the world that this one is a copy of.</summary>
    public bool Contains(WorldOrigin world, int number, string fingerprint)
    {
        lock (_lock)
            return Load().Any(s => s.Number == number && s.Fingerprint == fingerprint && (s.World == world.World || world.Earlier.Contains(s.World)));
    }

    public void Add(WorldOrigin world, int number, string fingerprint)
    {
        lock (_lock)
        {
            List<Ship> ships = Load();
            var ship = new Ship(world.World, number, fingerprint);
            ships.Remove(ship);
            ships.Add(ship);            // now among the newest
            if (ships.Count > Most)
                ships.RemoveRange(0, ships.Count - Most);
            string temp = $"{path}.{Guid.NewGuid():N}.tmp";
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(ships));
                File.Move(temp, path, true);
            }
            catch (Exception ex)
            {
                log($"Blueprint: it could not be written down that ship {number} was dismissed: {ex.Message}");
                try { File.Delete(temp); }
                catch (Exception) { }
            }
        }
    }

    private List<Ship> Load()
    {
        if (_ships != null)
            return _ships;
        try
        {
            if (File.Exists(path))
                _ships = JsonSerializer.Deserialize<List<Ship>>(File.ReadAllBytes(path))?.Where(s => s is { Fingerprint: not null }).ToList();
        }
        catch (Exception ex) { log($"Blueprint: the list of dismissed ships cannot be read, it starts anew: {ex.Message}"); }
        return _ships ??= [];
    }
}
