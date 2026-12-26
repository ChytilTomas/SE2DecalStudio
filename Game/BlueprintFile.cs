using System.Diagnostics;
using Keen.Game2.Client.GameSystems.Blueprints;
using Keen.Game2.Simulation.RuntimeSystems.Serialization;
using Keen.VRage.Library.Filesystem;
using Keen.VRage.Library.Filesystem.StorageManagers;
using SE2Core;
using SE2DecalStudio.Content;
using GameTask = Keen.VRage.Library.Threading.Task;
using NameTask = Keen.VRage.Library.Threading.Task<string>;
using Folder = Keen.VRage.Library.Filesystem.StorageManagers.Container<Keen.Game2.Client.GameSystems.Blueprints.BlueprintMetadata>;

namespace SE2DecalStudio.Game;

/// <summary>
/// The decal file in the folder of a blueprint, written and read through the game's own storage: it is taken over, taken back, copied and deleted together with the
/// blueprint's other files. Whatever goes wrong here goes wrong for the decals alone. Everything slow is done in the background, and the game waits for it.
/// </summary>
internal static class BlueprintFile
{
    private const string Unfinished = ".decalstudio-new";

    /// <summary>For the log: its title, which is all that the game shows, and its folder. A new one has no title yet.</summary>
    public static string NameOf(Folder blueprint) => blueprint.Meta.BaseMetadata?.Title is { Length: > 0 } title ? $"\"{title}\" (folder \"{blueprint.Id}\")" : $"\"{blueprint.Id}\"";

    /// <summary>Between the game writing the ship and taking over all files of the blueprint. Never throws.</summary>
    /// <param name="describe">The ships, with what is known about their decals.</param>
    /// <param name="tell">Shows the player a message.</param>
    public static async GameTask Save(Folder blueprint, Func<IReadOnlyList<BlueprintShip>> describe, object lifetime, Action<string> tell)
    {
        try
        {
            await GameTask.SetLifetime(lifetime);
            long started = Stopwatch.GetTimestamp();
            IReadOnlyList<BlueprintShip> ships = describe();
            using var files = new FileContainerAdapter<BlueprintMetadata>(blueprint);
            BlueprintDecals.Change change;
            using (Stream? old = await files.TryOpenReadStream(BlueprintDecals.FileName))
                change = await Task.Run(() => BlueprintDecals.Replace(old, ships));
            string kept = change.Keep is { } aside ? $" as {await Keep(blueprint, files, aside, lifetime)}" : "";
            if (change.Write is { } file)
                await Write(blueprint, BlueprintDecals.FileName, output => output.Write(file), lifetime);
            else if (change.Delete)
                await files.DeleteFileIfPresent(BlueprintDecals.FileName);
            if (change.Log != null)
                Log.Write($"Blueprint: saving {NameOf(blueprint)}: {change.Log}{kept}, {Stopwatch.GetElapsedTime(started).TotalMilliseconds:0} ms");
            if (change.Message != null)
                tell(change.Message);
        }
        catch (Exception ex)
        {
            Log.Write($"Blueprint: SAVING THE DECALS FAILED, the blueprint itself is not touched: {ex}");
            if (ex is not OperationCanceledException)
                tell("The decals could not be saved with the blueprint. The ship is saved.");
        }
    }

    /// <summary>Copies the decal file that is there to a name of its own. Throws if it cannot: then it must not be replaced.</summary>
    private static async NameTask Keep(Folder blueprint, FileContainerAdapter<BlueprintMetadata> files, string aside, object lifetime)
    {
        await GameTask.SetLifetime(lifetime);
        IFileSystem folder = await blueprint.GetLocalFileSystemAsync();
        var (name, gone) = BlueprintDecals.NextKept(aside, folder.EnumerateFiles("", includeHiddenEntries: true).Select(f => Path.GetFileName(f)));
        using (Stream old = await files.TryOpenReadStream(BlueprintDecals.FileName) ?? throw new IOException("the old decal file has gone"))
            await Write(blueprint, name, output => old.CopyTo(output), lifetime);
        foreach (string older in gone)
            await files.DeleteFileIfPresent(older);
        return name;
    }

    /// <summary>
    /// In the end the game takes over whatever is there, half a file too. So a file only gets its name once it is whole: if it cannot be written, because the disk
    /// is full, what had that name before is still there as it was. Throws in this case.
    /// </summary>
    internal static async GameTask Write(Folder blueprint, string name, Action<Stream> write, object lifetime)
    {
        await GameTask.SetLifetime(lifetime);
        IFileSystem folder = await blueprint.GetLocalFileSystemAsync();
        using var files = new FileContainerAdapter<BlueprintMetadata>(blueprint);
        try
        {
            using (Stream output = await files.OpenWriteStream(Unfinished))
                await Task.Run(() => write(output));
            folder.MoveFile(Unfinished + ".vrb", name + ".vrb", overwrite: true);
        }
        catch (Exception)
        {
            await files.DeleteFileIfPresent(Unfinished);
            throw;
        }
    }

    /// <summary>Changes nothing in the blueprint. Never throws.</summary>
    /// <param name="use">Gets the decals of each ship; null where it is not known what they should be.</param>
    public static async GameTask Load(Folder blueprint, Func<IReadOnlyList<BlueprintShip>> describe, Action<IReadOnlyList<ShipDecals?>> use, object lifetime, Action<string> tell)
    {
        try
        {
            await GameTask.SetLifetime(lifetime);
            long started = Stopwatch.GetTimestamp();
            using var files = new FileContainerAdapter<BlueprintMetadata>(blueprint);
            IReadOnlyList<BlueprintShip> ships = describe();
            using Stream? file = await files.TryOpenReadStream(BlueprintDecals.FileName);
            if (file == null)
            {
                use([.. ships.Select(_ => ShipDecals.None)]);
                return;
            }
            BlueprintDecals.Opened opened = await Task.Run(() => BlueprintDecals.Open(file, ships));
            Log.Write($"Blueprint: opening {NameOf(blueprint)}: {opened.Log}, {Stopwatch.GetElapsedTime(started).TotalMilliseconds:0} ms");
            use(opened.Ships);
            if (opened.Message != null)
                tell(opened.Message);
        }
        catch (Exception ex)
        {
            Log.Write($"Blueprint: READING THE DECALS FAILED, the ship comes without them: {ex}");
            if (ex is not OperationCanceledException)
                tell("The decals of this blueprint could not be read. The ship itself is complete.");
        }
    }
}
