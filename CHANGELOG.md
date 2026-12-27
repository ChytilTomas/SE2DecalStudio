# Changelog

## 0.1.2

For Space Engineers 2 build 4.1.1.97. Worlds, blueprints and libraries of earlier versions work as they are.

- **Fixed:** decals with large pictures could stay invisible even up close, when the game was short of room for textures. Decal Studio
  now loads the decals near you itself if the game does not (up to 256 MB). Decals that are already placed are covered too
- The log says when that happened

## 0.1.1

For Space Engineers 2 build 4.1.1.97. Worlds, blueprints and libraries of 0.1.0 work as they are.

- **JPG pictures** besides PNG, also when you copy them into the library folder
- **Add pictures:** choose many files at once. They are added in the background, and a message says how many and what could not be used
- **Open folder:** opens your library in Windows. Pictures and folders copied there appear without opening Decal Studio again
- **Fixed:** texts and large pictures could disappear from a short distance and only show up close. Decals that are already placed are fixed too
- **Fixed:** a large library, or scrolling through many icons, could use up the game's room for textures ("The game has no room for more pictures")
- **Fixed:** after switching to another program and back, the first click could hit the wrong button of Decal Studio
- When the room for textures does run out, the message now says what to do

## 0.1.0 (first release)

For Space Engineers 2 build 4.1.1.97.

- Text, PNG pictures up to 8192 x 8192 and 7,188 icons as decals, placed with the paint gun and a live preview
- Flat or wrapped around edges and corners, aligned to you or to the hull
- Edit, copy and remove decals, 100 steps of undo and redo
- Decals on doors, turrets and pistons; screens and lamps stay free; damaged blocks lose their part of a decal
- Saved with the world and ready when it opens
- Blueprints and copied ships take their decals along, with the pictures embedded; in survival they show once their blocks are built
- Recovery of earlier decals, and of decals for ships that were placed without the plugin
- A library with folders for pictures, texts and icons

Known limitations: single-player only; large pictures can take several seconds to become fully sharp; blueprint symmetry,
Steam Workshop and Steam Cloud are not verified; the game may report a warning about `0Harmony.dll` at exit.
