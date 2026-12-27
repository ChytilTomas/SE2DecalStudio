# SE2 Decal Studio 0.1.2: manual

For Space Engineers 2 build 4.1.1.97 (Steam, Windows). How to install it: `README.md`.

- [Controls](#controls)
- [Placing decals](#placing-decals)
- [Your library](#your-library)
- [Blueprints and copied ships](#blueprints-and-copied-ships)
- [Recovery](#recovery)
- [Settings and other keys](#settings-and-other-keys)
- [Limits](#limits)
- [Troubleshooting](#troubleshooting)

## Controls

Take the paint gun and press `R`, then choose **Decals**. The legend at the bottom of the screen shows the most
important keys. While the decal mode is on, the game does not get these keys.

| Key | What it does |
|---|---|
| Left click | Place the decal. It stays in your hands for the next one |
| Right click | Put the decal away, or take it out again |
| Mouse wheel | Size, the shape stays |
| `Shift` + wheel | Turn by 15 degrees |
| `Ctrl` + wheel | Turn by 1 degree |
| `Alt` + wheel | Width only |
| Middle click | Hold the decal in place on the hull, or let it follow your aim again |
| Arrow keys | Move it by 5 cm, with `Shift` by 1 cm. Also holds it in place |
| `R` | Decal menu |
| `Escape` | Back to painting |
| `Ctrl+Z`, `Ctrl+Y` | Undo, redo |

**With a decal that is already placed.** Hold `Shift` and aim at it, it pulses:

| Key | What it does |
|---|---|
| `Shift` + left click | Remove |
| `Shift` + right click | Copy: the same content, size and rotation, to place somewhere else |
| `Shift` + middle click | Edit |
| `Shift` + up or down arrow | Choose, if several lie on each other |

**While editing** all keys work as with a new decal, and `R` changes its content, alignment and wrapping. **Left click**
applies; **right click** or `Escape` cancels, and the decal is as it was before.

The last 100 steps can be undone until you leave the world. Outside the decal mode `Ctrl+Z` and `Ctrl+Y` are the game's
own; they also take decals away and bring them back together with their blocks or ship.
Putting the paint gun away, `0` to `9`, pasting, and taking or leaving a seat end the decal mode.

## Placing decals

**Decal Studio** is the window for the content: text, icon or picture. **Place** uses it; closing the window
in any other way changes nothing. **Save** keeps a text or icon in the library.

**The decal menu (`R`)** has Decal Studio, **Color** for texts and icons, alignment, wrapping, **Reset**, **Remove All**
(this grid or the whole world, asks first) and **Back to Paint**. A color is kept with **OK**.

**The frame:** none if all is well. Yellow: it can be placed, but a part hangs over an edge and will not show. Red and
crossed out: it cannot be placed here, and the text says why.

**Alignment** decides what 0 degrees means:
- **Align to Me** (default): upright for you. On a floor it points the way you face.
- **Align to Hull**: straight along the armor. Good for liveries that must match.

**Wrapping** decides what happens at an edge:
- **Flat** (default): straight onto the surface. What hangs over an edge does not show.
- **Wrap Edges**: around edges and into corners, at the same size everywhere. Where three sides meet, a part of the
  picture is left out. A large decal (from about 3 m) stays straight over blocks that stand on the hull; their sides stay free.

**Damage:** below 98 % of a block's condition its part of a decal looks washed out, below 50 % it is gone. Repaired, it is
as before.

## Your library

**Add pictures** takes one PNG or JPG or many at once (hold `Ctrl` or `Shift` in the file window). They go to the folder that is open.
**Open folder** shows the library in Windows: PNG or JPG files and whole folders you copy there appear in the game by themselves.

Every picture you add is copied to `%APPDATA%\SpaceEngineers2\DecalStudio\Library`, for all worlds, together with the texts
and icons you saved. Drag something onto a folder to put it there, or onto the back arrow to take it out.
The folders are ordinary Windows folders (one level). Deleted items go to the Windows recycle bin. Decals that are
already placed keep their picture: they need neither the library nor the original file.

## Blueprints and copied ships

Decals go along when you copy, cut and paste a ship (`Ctrl+C`, `Ctrl+X`, `Ctrl+V`), copy a part of it (`Ctrl+P`), save it
as a blueprint (`Ctrl+B`), add a blueprint to another ship, or drag a row. They appear about a second after placing; the
see-through ship in your hand does not show them. Every ship you place gets decals of its own.

**Everything is embedded.** The blueprint folder gets a file `decalstudio.vrb` with the decals, their pictures at full
quality, and the texts, which can still be edited. So a blueprint needs neither your picture files nor your library, also on another PC.

**Other players without the plugin** get an ordinary blueprint. The decals stay in it for anyone who has the plugin.

**Your pictures travel with it.** Everybody who gets the blueprint gets the pictures, texts and names of its decals. Only
share what you may share. If the game cannot load a blueprint, its own error report can contain them too.

**If the ship in the blueprint was changed without the plugin,** only decals that still fit are shown, and a message says
so. The others stay in the blueprint. If you save over it, they are kept in its folder on your PC (the last five times).

**In survival** the game shows a hologram that you build block by block. A decal shows once its blocks are built. Those
that still wait are saved with the world. In survival the game leaves out what hangs on rotors, hinges and pistons
("Sub-grids removed"), so those decals are left out as well.

**At most** 1000 decals and 64 MB for each blueprint. All its pictures together: 48 MB, and as many pixels as two of
8192 x 8192 (or eight of 4096 x 4096). At most 2000 decals in one placement. What is too much or damaged is
left out, never the ship.

**Not verified:** symmetry with a decorated blueprint, Steam Workshop, Steam Cloud.

## Recovery

Decals are saved with the world, in the file `decalstudio.vrb` in its folder. Besides, up to 10 copies for each world are
kept in `%APPDATA%\SpaceEngineers2\DecalStudio\Recovery`, outside your saves.

**Recover** in Decal Studio (gray if there is nothing to recover) offers two things. Nothing is ever put back by itself.

**1. Earlier decals of this world,** from the recovery copies, the game's backups, autosaves and copies of the world.
Choose one, click on the decals you want, confirm. **Recover** keeps the decals you have; **Replace all** removes them,
after making a safety copy. Only decals whose ship and blocks are still there can come back.

**2. Decals for a ship that was placed without the plugin.** If a ship came into the world while the plugin was off and it
looks like a blueprint of yours with decals, a message says so after loading. Open **Recover**: the blueprint is at the
top. For any other ship aim at it first, then open Decal Studio and **Recover**. The ship must have no other decals and
still be built like the blueprint. `Ctrl+Z` takes them off again, **Dismiss** stops the suggestion.

**Playing without the plugin for a while:** if you save under the same name, the decals stay with the save and are back
the next time. After "save as" without the plugin the new save has none: use **Recover**.

## Settings and other keys

Nothing has to be set up. The settings are in `%APPDATA%\SpaceEngineers2\DecalStudio\decal-studio.json`. The file is made
on first use and read again whenever the decal mode starts, so the game can keep running.

| Setting | Default | Meaning |
|---|---|---|
| `Depth` | 0.3 | How deep a decal reaches, in metres (0.01 to 5) |
| `SurfaceOffset` | 0.5 | How much of that depth lies in front of the hull (0 to 1) |
| `FitToSurface` | true | Reach deeper on curved or stepped surfaces |
| `FadeStartAngle` | 60 | From which tilt a surface fades the decal, in degrees (0 to 89) |
| `MaxDistance` | 20 | How far you can place, in metres (1 to 200). Twice the size of the decal is added |
| `Orientation` | Engineer | `Engineer` = Align to Me, `Surface` = Align to Hull. The menu changes it |
| `Projection` | Flat | `Flat` or `Wrap`. The menu changes it |
| `WrapReach` | 0.03 | How far a wrapped decal reaches above and below each surface, in metres (0.005 to 0.2) |
| `RecoveryCopies` | 10 | Recovery copies for each world (1 to 100) |
| `RecoveryMegabytes` | 500 | Space for the copies of all worlds together, in MB (from 10) |

To get the defaults back, delete the file.

**Other keys:** make a text file `keys.json` in the folder of the plugin and restart the game. Name only what you change:

```json
{ "preview-fix": "Keyboard::H", "decal-undo": "Keyboard::U" }
```

| Name | Default | Used for |
|---|---|---|
| `decal-place` | `Mouse::Left` | Place, apply; with `Shift` remove |
| `decal-copy` | `Mouse::Right` | Put away, cancel; with `Shift` copy |
| `preview-fix` | `Mouse::Middle` | Hold in place; with `Shift` edit |
| `decal-back` | `Keyboard::Escape` | Back to painting |
| `preview-rotate` | `Keyboard::Shift` | Turn, and work with placed decals |
| `preview-rotate-fine` | `Keyboard::Control` | Turn finely, and undo and redo |
| `preview-width-only` | `Keyboard::Alt` | Width only |
| `preview-left`, `preview-right`, `preview-up`, `preview-down` | `Keyboard::Left` and so on | Fine tuning |
| `decal-undo`, `decal-redo` | `Keyboard::Z`, `Keyboard::Y` | With `Ctrl` |

After a start `keys.log` in the same folder shows which keys are used, and names that were not understood.

## Limits

- **Multiplayer and dedicated servers are not supported.** Players do not see each other's decals. Decals you place in a
  game of someone else are seen only by you and are gone when you leave.
- **Large pictures** can take several seconds to become fully sharp after placing. They make saves larger, up to 1 GB of pictures
  in one world. Only PNG and JPG, up to 64 MB and as many pixels as 8192 x 8192 has. Long pictures of up to 16384 pixels are made smaller, and
  the window says so; larger ones are refused.
- **JPG pictures** cannot be transparent and always show as a full rectangle. They are kept as PNG, so a photo takes more space in
  a save than its file does.
- **Text:** up to 500 characters and 20 lines. Emoji have one color. Editing or copying a text needs its font on the PC.
- **Overlapping decals:** the newest is on top. The order cannot be changed.
- **A rebuilt block** stays bare until you place the decal again. If a ship breaks apart, decals on the part that comes
  off are removed.
- **Parts that the game animates by itself,** such as fans and gears, stay bare. Close a door before you place or edit a decal on it.
  Decals on turrets and pistons were tested less than those on doors.
- **Screens and lamps** stay free, except for tiny glowing dots that are painted into a block's metal.
- **Placing by hand** does not use the game's symmetry.

## Troubleshooting

| What you see | What to do |
|---|---|
| "Incorrect plugin path" or similar at start, and the game closes | The `-plugins:` path in Steam's Launch Options leads nowhere. Correct or remove it |
| Windows warns about `launch.cmd` | It comes with every unsigned download. Go on only if you trust where you got it |
| "Steam was not found" | Open a command window in the folder: `launch.cmd -SteamDir "D:\Steam"` (the folder with `steam.exe`) |
| "this plugin needs Space Engineers 2 ..." | Update the game in Steam |
| "Steam is not running", "running already" | Start Steam, or close the game first |
| No **Decals** on the paint gun's wheel | The plugin is not loaded. `launch.cmd -Check` shows what would be started. If you use Steam's Launch Options, there may be only one `-plugins:` |
| Only a part does not work after a game update | Search the plugin's log for `OFF`: it says what is missing. Look for a new version |
| A decal cannot be placed | The text under the preview says why |
| A picture looks soft | Wait a few seconds. Old small pictures stay as they are |
| Decals are missing after playing without the plugin | **Recover** in Decal Studio |
| The game reports a problem at exit, with `0Harmony.dll` | Known and harmless: a warning of the game about the library that plugins use, after the world is closed |
| Loading takes a little longer | The loading screen waits until the decals are ready, at most 30 seconds |

**Logs**
- Plugin: `%APPDATA%\SpaceEngineers2\DecalStudio\`, the newest `DecalStudio_*.log`
- Game: `%APPDATA%\SpaceEngineers2\Temp\Logs\`, search for `Plugin NOT loaded`

A plugin log contains names of your worlds, ships and pictures. Look at it before you send it to anyone.
