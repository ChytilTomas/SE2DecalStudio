using System.Text.Json;
using System.Text.Json.Serialization;
using SE2Core;

namespace SE2DecalStudio;

/// <summary>
/// Tuning for placing decals. Read from decal-studio.json in the log folder
/// (%APPDATA%\SpaceEngineers2\DecalStudio\) on every placement, so edits apply without a restart.
/// The file is created with the defaults the first time a decal is placed.
/// </summary>
internal sealed class TestDecalSettings
{
    /// <summary>Projection box depth in metres on flat surfaces. Small values avoid painting nearby surfaces.</summary>
    public float Depth { get; set; } = 0.3f;

    /// <summary>How far the box centre is pulled out of the surface, as a fraction of Depth (native armor decals: 0.5).</summary>
    public float SurfaceOffset { get; set; } = 0.5f;

    /// <summary>Deepen the box to follow curved or stepped surfaces (SurfaceFit). Flat surfaces keep Depth.</summary>
    public bool FitToSurface { get; set; } = true;

    /// <summary>Surface tilt in degrees at which the decal starts to fade; it is gone at 90. The game's default is 27.</summary>
    public float FadeStartAngle { get; set; } = 60f;

    /// <summary>Longest aim ray in metres.</summary>
    public float MaxDistance { get; set; } = 20f;

    /// <summary>What 0 degrees means: "Engineer" or "Surface". The orientation key changes it here too.</summary>
    public DecalOrientation Orientation { get; set; } = DecalOrientation.Engineer;

    /// <summary>"Flat" or "Wrap". The paint gun's wheel changes it here too.</summary>
    public DecalProjection Projection { get; set; } = DecalProjection.Flat;

    /// <summary>
    /// How far in metres a wrapped decal reaches above and below each surface it lies on. Small, because at an edge both
    /// sides show a strip about this wide; large enough for what the visible model deviates from the measured one.
    /// </summary>
    public float WrapReach { get; set; } = 0.03f;

    /// <summary>How many recovery copies of its decals each world keeps. The newest one always stays.</summary>
    public int RecoveryCopies { get; set; } = 10;

    /// <summary>How much space the recovery copies of all worlds may take, in MB.</summary>
    public int RecoveryMegabytes { get; set; } = 500;

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true, ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true,
        Converters = { new JsonStringEnumConverter() },
    };

    private static string? FilePath =>
        Log.Path is { } log && System.IO.Path.GetDirectoryName(log) is { } dir ? System.IO.Path.Combine(dir, "decal-studio.json") : null;

    /// <summary>Remembers a choice for the next preview and the next start of the game.</summary>
    public void Remember(Action<TestDecalSettings> choice)
    {
        choice(this);
        if (FilePath is not { } path)
            return;
        try
        {
            // Changes only this one choice: the file may have been edited, and holds values before clamping.
            var file = File.Exists(path) ? JsonSerializer.Deserialize<TestDecalSettings>(File.ReadAllText(path), Json) : null;
            file ??= new TestDecalSettings();
            choice(file);
            File.WriteAllText(path, JsonSerializer.Serialize(file, Json));
        }
        catch (Exception ex)
        {
            Log.Write($"Settings: could not save the choice to {path}: {ex.Message}");
        }
    }

    public static TestDecalSettings Load()
    {
        if (FilePath is not { } path)
            return new TestDecalSettings();
        try
        {
            if (!File.Exists(path))
            {
                File.WriteAllText(path, JsonSerializer.Serialize(new TestDecalSettings(), Json));
                Log.Write($"Settings: wrote defaults to {path}");
            }
            var s = JsonSerializer.Deserialize<TestDecalSettings>(File.ReadAllText(path), Json) ?? new TestDecalSettings();
            s.Depth = Math.Clamp(s.Depth, 0.01f, 5f);
            s.SurfaceOffset = Math.Clamp(s.SurfaceOffset, 0f, 1f);
            s.FadeStartAngle = Math.Clamp(s.FadeStartAngle, 0f, 89f);
            s.MaxDistance = Math.Clamp(s.MaxDistance, 1f, 200f);
            s.WrapReach = Math.Clamp(s.WrapReach, 0.005f, 0.2f);
            s.RecoveryCopies = Math.Clamp(s.RecoveryCopies, 1, 100);
            s.RecoveryMegabytes = Math.Clamp(s.RecoveryMegabytes, 10, 100_000);
            return s;
        }
        catch (Exception ex)
        {
            Log.Write($"Settings: could not read {path} ({ex.Message}) - using defaults");
            return new TestDecalSettings();
        }
    }

    public override string ToString() => $"depth {Depth:0.###} m, offset {SurfaceOffset:0.##}, fit {(FitToSurface ? "on" : "off")}, fade from {FadeStartAngle:0} deg, range {MaxDistance:0} m, {Orientation} aligned, {Projection}, wrap reach {WrapReach:0.###} m";
}
