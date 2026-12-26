# Building and testing SE2 Decal Studio

You need Space Engineers 2 (Steam, Windows) and the .NET SDK 9 or newer. No file of the game is in this repository: the
project uses the libraries of your installed game and finds them through Steam.

```powershell
dotnet build -c Release SE2DecalStudio.csproj
```

The first build writes the path of the game to `Game2Dir.local.props`, which stays on your PC.

| Command | What it does |
|---|---|
| `run-game.ps1` | Builds, copies to `bin\Deploy` and starts the game with it. `-NoLaunch` leaves the game alone |
| `package.ps1` | Builds the ZIP for players in `dist`, twice from the same commit to compare the results |
| `tests\check-package.ps1` | Checks the finished ZIP in a new folder |
| `dotnet run -c Release` in `tests` | Tests of everything that needs no game types |
| `dotnet run -c Release` in `tests\SaveSafety` | Tests with the game's own storage classes in an empty temporary folder. Never touches your saves and does not start the game |

## Where things are

| Folder | Content |
|---|---|
| `Game\` | The only code that touches the game: hooks, decals in the world, preview, saves, blueprints. A game update means fixing this folder |
| `Content\` | Text, pictures, icons, the library, the files in saves and blueprints, recovery copies |
| `Ui\` | The Decal Studio window |
| `*.cs` in the root | Geometry, wrapping, undo and settings on plain data |
| `SE2Core\` | Shared core from the [SE2 prototype skill](https://github.com/KeenSoftwareHouse/Se2PrototypeHubandSkill). Not changed here |
| `Assets\` | Icons, packed by `tools\make-icons.py` from the npm package `@mdi/svg` |

The hooks are declared in `Game\Hooks.cs` as features. At start each feature checks that everything it needs exists in the
running game; if not, only that feature is switched off and the log says why.

Decals are saved in `decalstudio.vrb`, beside the game's own files in the folder of a world or blueprint. The game ignores
that file without the plugin.
