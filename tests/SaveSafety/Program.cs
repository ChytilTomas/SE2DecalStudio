// What the game's own storage code does with the decal file of a world when the plugin is off, and with one in a blueprint.
// See docs/DEVELOPMENT.md.
// Runs VRage.Library, VRage.Core and Game2.Simulation from the installed game on an empty temporary folder. It never touches real saves
// and does not start the game. Run after a game update: dotnet run -c Release (in this folder), or only one part of it with "-- worlds", "-- blueprints", "-- recover", "-- play", "-- placing", "-- undo", "-- survival", "-- survival-later" or "-- textures".
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Loader;

static class Program
{
    // Each in a process and a folder of its own: the plugin's state is as after a start of the game.
    static readonly string[] Parts = ["worlds", "blueprints", "recover", "play", "placing", "opening", "undo", "survival", "survival-later", "first-start", "textures"];

    static int Main(string[] args)
    {
        if (args.Length != 1 || !Parts.Contains(args[0]))
            return All(args);
        string game = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "gamedir.txt")).Trim();
        AssemblyLoadContext.Default.Resolving += (context, name) =>
            Path.Combine(game, name.Name + ".dll") is var path && File.Exists(path) ? context.LoadFromAssemblyPath(path) : null;
        AssemblyLoadContext.Default.ResolvingUnmanagedDll += (_, name) =>
            Path.Combine(game, name.EndsWith(".dll") ? name : name + ".dll") is var path && File.Exists(path) ? NativeLibrary.Load(path) : 0;
        string root = Directory.CreateTempSubdirectory("decalstudio-savesafety-").FullName;
        try { return Run(root, args[0]); }
        finally { Directory.Delete(root, true); }
    }

    // Apart, so that the game's libraries are only looked for once the lines above ran.
    [MethodImpl(MethodImplOptions.NoInlining)]
    static int Run(string root, string part)
    {
        Scenarios.Start(root);
        switch (part)
        {
            case "worlds": Scenarios.All(); break;
            case "recover": BlueprintCode.Recovery(root); break;
            case "play": BlueprintCode.InPlay(root); break;
            case "placing": BlueprintCode.Placing(root, false); break;
            case "opening": BlueprintCode.Opening(root); break;
            case "first-start": FirstStart.All(root); break;
            case "textures": TextureSteps.All(); break;
            case "undo": BlueprintCode.Placing(root, true); break;
            case "survival": BlueprintCode.Survival(root, false); break;
            case "survival-later": BlueprintCode.Survival(root, true); break;
            case "blueprints":
                BlueprintFiles.Start(root);
                BlueprintFiles.All(root);
                break;
        }
        Console.WriteLine($"{part}: {(Scenarios.Bad == 0 ? "ALL AS EXPECTED" : Scenarios.Bad + " NOT AS EXPECTED")}");
        return Scenarios.Bad;
    }

    /// <summary>All parts, or those that were named, side by side.</summary>
    static int All(string[] named)
    {
        if (named.Except(Parts).Any())
        {
            Console.WriteLine($"There is no part \"{string.Join(' ', named.Except(Parts))}\", only {string.Join(", ", Parts)}.");
            return 1;
        }
        int bad = 0;
        foreach (var (output, run) in (named.Length > 0 ? named : Parts).Select(part =>
                 {
                     var info = new ProcessStartInfo("dotnet", [typeof(Program).Assembly.Location, part]) { RedirectStandardOutput = true };
                     Process started = Process.Start(info)!;
                     return (started.StandardOutput.ReadToEndAsync(), started);
                 }).ToList())
        {
            Console.Write(output.Result);
            run.WaitForExit();
            bad += run.ExitCode != 0 ? 1 : 0;
        }
        Console.WriteLine(bad == 0 ? "ALL AS EXPECTED" : bad + " PART(S) NOT AS EXPECTED");
        return bad;
    }
}
