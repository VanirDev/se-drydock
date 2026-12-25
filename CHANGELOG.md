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

- Overlays menu in the top bar. Its Conveyors overlay draws the conveyor networks of the grid and the grids attached to it, like Build Info's `/bi cn`, so breaks stand out
- Overlays menu: Fade or Hide the blocks of the grid you are editing that aren't in the terminal (armour, conveyors, windows and the like), so its functional blocks show. Selecting and painting pass through them
- Ship core panel under the grids panel, on worlds with the Ship Core Framework mod: the core's class, its block and PCU caps and its block limits for the grid you are editing, with what the block in hand adds to them
- Blocks the Ship Core Framework would refuse are left out as you place them, with red ghosts and a message that says why
- Block tiles in the palette and toolbar show the ship core's limits: red where one more of the block would be refused, amber where there is room for one more, with what one block costs toward each limit in the tooltip
- Ignore limits box in the ship core panel for admins: turns the ship core's limits off through the game's Ignore PCU limits admin setting. Blocks that go over a limit are then placed with an amber box around their ghost

### Changed

- Hovering or clicking a colour in use in the paint panel outlines its blocks like a selection in yellow, fading out after a second and gone as soon as the cursor moves onto the picker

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
