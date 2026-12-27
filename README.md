# SE2 Decal Studio

*Your ship, your style.*

[![One ship, many designs: watch the teaser](docs/images/cover.png)](https://www.youtube.com/watch?v=tpJfNl35I5s)

**[▶ Watch the teaser on YouTube](https://www.youtube.com/watch?v=tpJfNl35I5s)** (16 seconds)

*Promo artwork and teaser: the designs were added to a game recording.*

A plugin for Space Engineers 2: put text, logos, icons and whole liveries onto your ships, stations and vehicles. It
works with the paint gun, in creative and survival, and is saved with your world.

**Version 0.1.2. Made for and tested with Space Engineers 2 build 4.1.1.97 (Steam, Windows).
Single-player only: multiplayer is not supported.**

## In the game

![Picking an icon, placing it on a door, the door opens with it](docs/images/icon-on-a-door.webp)

*Pick an icon and a color, place it. On a door it moves along.*

| | |
|---|---|
| ![Decal Studio with the icons](docs/images/decal-studio.webp) | ![Changing size and rotation of a logo](docs/images/size-and-rotation.webp) |
| **Decal Studio:** text, icons and your own pictures | **Live preview:** size and rotation with the mouse wheel |
| ![The decal menu of the paint gun](docs/images/decal-menu.webp) | ![A skull, a text and an icon around a door](docs/images/decals-on-a-ship.webp) |
| **Decal menu:** `R` with the paint gun | **On the ship:** a text and two icons |

## Before you run it

A plugin is code that runs inside the game with the same access to your PC as any program you start. It is not signed
or checked by anyone. Only run it if you trust where you got it, and **back up the worlds you care about first**.

## Install

1. Download `DecalStudio_v0.1.2.zip` from this project's Releases on GitHub.
   Extract the whole ZIP into a new folder, for example `C:\Games\DecalStudio`. Not into the folder of the game.
2. Start Steam, then double-click `launch.cmd`. It finds the game and starts it with Decal Studio.
3. In a world, take the **paint gun** and press **R**. If there is **Decals** on the wheel, it works.

**From Steam instead:** put `-plugins:"C:\Games\DecalStudio\SE2DecalStudio.dll"` into the game's Launch Options. For
several plugins use one list: `-plugins:"C:\A\First.dll;C:\B\Second.dll"`. The game reads only the first `-plugins:`.

**Update:** extract the new version into a new folder and use its `launch.cmd`. If you have a `keys.json`, copy it over.

**Uninstall:** delete the folder. Your worlds still load, just without decals. Your library, settings, recovery copies
and logs are in `%APPDATA%\SpaceEngineers2\DecalStudio`; delete that too if you do not want them any more. The launcher
remembers where Steam is in `%LOCALAPPDATA%\prototype-engineers\steam-path.txt`.

**If you use Steam's Launch Options, change them first** when you update, move or delete the folder: the game does not
start with a `-plugins:` path that is not there any more.

## First decal

1. Paint gun, **R** > **Decals**. Decal Studio opens the first time.
2. Type a text, pick an icon, or add a PNG or JPG picture, then press **Place**.
3. Aim at a ship. **Mouse wheel** changes the size, **Shift + wheel** turns it, **left click** places it.
4. **R** opens the decal menu: colors, alignment, wrapping around edges, removing all.
5. Hold **Shift** and aim at a decal: **left click** removes it, **right click** copies it, **middle click** edits it.
   `Ctrl+Z` takes back the last step.

All keys, settings and troubleshooting: **[MANUAL.md](MANUAL.md)**.

## What it can do

- **Text**, **PNG and JPG pictures** up to 8192 x 8192 (PNG with transparency), and **7,188 icons**, in any color
- **Live preview** on the hull, with size, rotation and fine tuning
- **Flat** or **wrapped** around edges and corners; screens and lamps stay free
- **Edit, copy, remove**, 100 steps of undo and redo, choosing between overlapping decals
- **Moving parts:** decals go along with doors, turrets and pistons
- **Damage:** decals wear off with their block and come back when it is repaired
- **Blueprints and copied ships** take their decals along, pictures included
- **Survival:** decals of a blueprint show once their blocks are built
- **Recovery:** copies of each world's decals are kept outside your saves
- **A library** for your pictures, texts and icons, with folders
- **Without the plugin** worlds and blueprints still load, just without decals

## Known limitations

- **Multiplayer is not supported.** Players do not see each other's decals, and decals you
  place in a game of someone else are not saved. Dedicated servers are not supported.
- **Large pictures can take several seconds to become fully sharp** after placing (about 7 seconds measured with
  8192 x 8192). Until then they look a little soft.
- **Placing a decorated blueprint with the game's symmetry is not verified.** Placing decals by hand does not use symmetry.
- **Steam Workshop is not verified.** Blueprints should keep their decals, but it was never tried by really sharing one.
- **Steam Cloud is not verified.** It is not known whether it carries the decals of blueprints.
- **The game may report a problem when it exits**, naming `0Harmony.dll`. This is a warning of the game about the library
  that plugins of this kind use. It comes after your world is closed and is not a crash; it comes with any plugin that uses Harmony.
- A game update can switch parts of the plugin off until it is updated.

More limits are in the manual.

## Licence

MIT, see [LICENSE](LICENSE). The work of others in it: [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md). Changes:
[CHANGELOG.md](CHANGELOG.md). How to build it: `docs/DEVELOPMENT.md` in the source.

Unofficial community plugin, not affiliated with or endorsed by Keen Software House.
