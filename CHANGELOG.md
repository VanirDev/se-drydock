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
- Ignore limits box in the ship core panel for admins: turns the ship core's limits off through the game's Ignore PCU limits admin setting. Blocks that go over a limit are then placed, and their ghost is amber
- The ship core's rules for cores are checked as you place one: turned the same way as the main core, the same class as the grid's core, and no more backup cores than the class takes. They apply even while the limits are ignored, as the mod removes such a core either way
- The ship core panel shows the mass cap, and each limit's tooltip what happens to blocks over it and how many may face each way. The class's tooltip has its speed limit, the fewest blocks it needs, its backup cores and what it changes about thrusters, gyros, power and the like
- Moves and turns are checked against the ship core: one that would break a rule of the core waits as a red preview with the reason, and one after which the mod would act on blocks over a limit already waits with a warning, applied with Apply or Enter
- Arrays leave out the copies the ship core would refuse, and pastes onto a grid with a ship core land whole or not at all, with a warning when the mod would act on blocks over a limit already
- Undo refuses a step that would bring back blocks the ship core refuses, and says why
- Hovering a limit in the ship core panel outlines the blocks that count toward it in yellow, each marked with what it counts toward the limit, such as +4

### Changed

- The ship core panel counts the blocks itself, so blocks the mod hasn't counted yet, such as ones placed by an admin, show in its limits
- Blocks the ship core removes for going over its limits are no longer an undo step, so undo doesn't try to bring them back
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
