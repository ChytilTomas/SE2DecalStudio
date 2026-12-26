using Keen.VRage.Core;
using Keen.VRage.Core.Plugins;
using Keen.VRage.Library.Utils;
using SE2Core;

namespace SE2DecalStudio;

/// <summary>
/// SE2 Decal Studio - "Make every hull your own." Player-defined surface graphics on grids.
///
/// The paint gun's R wheel has a decal mode (Game\DecalMode.cs). It opens the window for text and pictures
/// (Game\DecalWindow.cs, made ready by Content\ in the background) and shows a live preview on the grid surface under the
/// crosshair (Game\DecalPreview.cs); a click places it through the game's own G-buffer decal renderer
/// (Game\TestDecal.cs). Game\WorldStore.cs keeps them in the world's save. See docs\DEVELOPMENT.md.
///
/// Layout (keeps game updates cheap - see the skill's "Surviving game updates"):
///   Game\      the ONLY code that touches the game: feature declarations + hooks (Game\Hooks.cs)
///              and reads/writes of game state. A game update means fixing this folder.
///   *.cs       the prototype's own logic, on plain data. No Keen.* namespaces except math.
///   SE2Core\   shared core, vendored from the skill (log, sessions, features, compat). Don't edit.
///
/// Load: SpaceEngineers2.exe "-plugins:C:\path\to\SE2DecalStudio.dll"
/// Log:  %APPDATA%\SpaceEngineers2\DecalStudio\DecalStudio*.log
/// </summary>
public class DecalStudioPlugin : IPlugin, IDisposable
{
    private readonly Timer _timer;
    private bool _installed;
    private int _tickQueued;
    private volatile bool _disposed;

    public DecalStudioPlugin(PluginHost host)
    {
        // Keep the constructor tiny. The game relaunches itself once at startup, so this runs in
        // a bootstrapper process too, long before the engine or Avalonia exist. Never patch,
        // bind ports or touch game/Avalonia types here.
        Log.Init("DecalStudio");
        Log.Write($"Plugin loaded. SE2 Decal Studio {typeof(DecalStudioPlugin).Assembly.GetName().Version?.ToString(3)}");
        _timer = new Timer(_ => Pump(), null, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(1));
    }

    private void Pump()
    {
        try
        {
            // Only the process that brings up the engine gets past this check.
            if (!_disposed && VRageCore.HasValue)
            {
                if (!_installed)
                {
                    _installed = true;
                    // Declares every feature, checks all its game hooks/members exist, then patches
                    // only the features that are complete. Logs one ON/OFF line per feature.
                    try { Feature.InstallAll(new HarmonyLib.Harmony("se2.DecalStudio".ToLowerInvariant())); }
                    catch (Exception ex) { Log.Write($"Install failed: {ex}"); }
                }

                // Game state is only safe to touch on the engine thread: queue a 1 Hz tick there.
                if (Interlocked.CompareExchange(ref _tickQueued, 1, 0) == 0)
                {
                    Singleton<VRageCore>.Instance.UpdateQueue.Enqueue(() =>
                    {
                        Interlocked.Exchange(ref _tickQueued, 0);
                        if (_disposed)
                            return;
                        try { Sessions.Refresh(); }
                        catch (Exception ex) { Log.Write($"Session refresh failed: {ex.Message}"); }
                        global::SE2DecalStudio.Game.Hooks.Tick();
                    });
                }
            }
        }
        catch (Exception ex)
        {
            Log.Write($"Pump error: {ex.Message}");
        }
        Log.Flush();
    }

    public void Dispose()
    {
        _disposed = true;
        _timer.Dispose();
        Log.Close();
    }
}
