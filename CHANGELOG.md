# Changelog

What changed in each version of Drydock, newest first. The format follows
[Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and versions follow
[Semantic Versioning](https://semver.org/spec/v2.0.0.html).

The editor shows this file when you click the version card at the bottom right. It reads a subset of
Markdown: `## [version] - yyyy-mm-dd` release headings, `###` section headings, lists (nested by
indenting two spaces), paragraphs, **bold**, `code` and [links](https://github.com/VanirDev/se-drydock).
An `## [Unreleased]` section is left out of the editor until it gets a version.

## [Unreleased]

### Added

- Build together in a world hosted from the game. Everyone in it needs this version of Drydock, and dedicated servers are not supported
  - The others' cursors, selections, waiting moves, arrays and pastes show in their colours
  - Click a player in the top bar to follow their camera
  - Selections stay your own, and undo and redo only take back your own changes. Blocks someone else changed since are left as they are

### Changed

- Hovering or clicking a colour in use in the paint panel outlines its blocks like a selection in yellow, fading out after a second and gone as soon as the cursor moves onto the picker

### Fixed

- Undoing the removal of a whole grid brings its terminal groups back too

## [1.1.0] - 2026-12-11

### Added

- Field of view slider in the View menu
- UI scale and palette width in Settings
- Sun brightness slider in the Scene menu
- The grids panel can be hidden (`Shift + G`) and filtered by name
- `Enter` jumps to the palette search, and `Enter` again takes the first block found
- **Paint all** for the focused grid, or `Ctrl + Shift + click` like the game
- `,` and `.` switch toolbar pages
- This changelog, opened from the version card
- Orbit and pan with Mouse 4 or Mouse 5 (the side buttons) instead of the middle button, in Settings

### Fixed

- Camera drags no longer drift when the game's UI scale is below 100%
- The paint brush centres on the block under the cursor
- The paste preview shows again after a cut removed the blocks
- Palette tiles of single variants take their block while the group is in hand

## [1.0.0] - 2026-12-09

First release on PluginHub. See the [README](https://github.com/VanirDev/se-drydock#readme) for the controls.

- Orbit camera, block palette and toolbar
- Select, move and turn with the gizmo, and array copies
- Subassemblies, mirror planes and rotational symmetry
- Paint panel, undo and redo
