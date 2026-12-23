# Drydock

A CAD-style ship editor suite for Space Engineers. Orbit around your ship with the mouse and build from
panels like in Blender or Fusion360, instead of jetpacking or spectating around it in first person.

![The Drydock editor with a subassembly of a ship selected](https://github.com/VanirDev/se-drydock/raw/media/readme/editor.png)

Drydock is a [Pulsar](https://github.com/SpaceGT/Pulsar) plugin for _**creative worlds, offline or
hosted from your game**_. Design the ship there, save it as a blueprint with Ctrl+B, then build it in survival with a
projector. Look at a grid, and press **_CTRL+SHIFT+Y_** to open the studio.

## Orbit controls

Middle-drag orbits, Shift + middle-drag pans and the wheel zooms. W, A, S, D, Space and C slide the
pivot around, and the numpad snaps to front, right, top and isometric views. Prefer Fusion 360's
mouse layout, or a side button instead of the middle one? Switch in Settings.

![Orbiting, panning and zooming around a grid](https://github.com/VanirDev/se-drydock/raw/media/readme/movement.gif)

## Build with the mouse

Pick a block from the palette or toolbar, click to place it and right click to take one off.
Ctrl-drag lays a line, Ctrl+Shift-drag fills a rectangle, and Alt + click grabs whatever block is
under the cursor. Enter jumps to the palette's search box: type part of a name, and Enter again puts
the first block found in hand.

![Placing armour blocks and slopes](https://github.com/VanirDev/se-drydock/raw/media/readme/placing.gif)

## Select, move, group, undo, redo

Click or box select, then drag the gizmo. Arrows and plane squares move in whole cells, and rings
turn in quarter turns. Ctrl+G makes the selection a subassembly that selects, moves, copies and
deletes as one block. Subassemblies nest, and they live in the grid, so they survive saves, copy and
paste, and blueprints.

![Moving, turning and grouping blocks into a subassembly](https://github.com/VanirDev/se-drydock/raw/media/readme/selection-subassemblies.gif)

## Arrays

Ctrl-drag the gizmo to pull out a see-through copy of the selection instead of moving it. Set how
many copies you want, and each one steps on from the last by the same move and turn, so a shift and
a quarter turn make a twisted row. Enter adds them all in one undo step, mirrored too if mirror mode
is on.

![Dragging out an array of copies and twisting it](https://github.com/VanirDev/se-drydock/raw/media/readme/arrays.gif)

## Symmetry for every tool

Mirror planes on each axis, plus 2- or 4-way rotational symmetry. Placing, removing, moving, pasting
and painting all make the copies. See-through ghosts show where they'll land before you click, red
where one won't fit.

![Building with mirror planes and four-way rotational symmetry](https://github.com/VanirDev/se-drydock/raw/media/readme/symmetry.gif)

## Paint by colour

The paint panel lists every colour and skin on the ship, most used first. Pick one, drag the
picker, and every block in that colour changes as you go. There's also a brush with a radius, an
eyedropper on Alt, and Paint all (or Ctrl + Shift + click, like the game) for the whole grid.

![Recolouring a ship from the paint panel](https://github.com/VanirDev/se-drydock/raw/media/readme/painting.gif)

## Build together

Host the world from your game, and friends who join can open the editor too and work on the same ship.
You see each other's cursors, selections and waiting moves, each player in their own colour. Click a
name in the top bar to follow that player's camera. Selections and moves stay your own, and undo takes
back only your own changes.

Everyone in the world needs Drydock, in the same version, or nobody can open the editor. It doesn't
work on dedicated servers.

## Also

- Undo and redo for every edit, movement, selection for 200 changes
- Copy and paste that snaps onto grids like the game's own paste
- A grids panel listing every grid and its subassemblies, with a filter by name, that hides with Shift+G
- Plain grey or white backdrops and adjustable lighting for clean screenshots
- The editor's own field of view, from a narrow, flat look to a wide one, without changing the game's
- Grids don't split while you work. When you leave, Drydock asks before it lets loose pieces go

## Get started

You need Space Engineers 1.211 or newer and [Pulsar](https://github.com/SpaceGT/Pulsar). Drydock
is submitted to PluginHub ([StarCpt/PluginHub#467](https://github.com/StarCpt/PluginHub/pull/467)).
Until it is listed there, Pulsar can load it straight from this repository, no SDK needed. See
[Testing pre-release versions](CONTRIBUTING.md#testing-pre-release-versions).

In a creative world, press **Ctrl+Shift+Y** to open the editor and hover any icon in the top bar for
its keys. [Docs/Controls.md](Docs/Controls.md) lists every control.

## Status

Early development.
Still to come:
- Conveyor overlays
- Cutaway views for working inside a ship
- Shadowbox building
- Ship statistics
- View cube gizmos
- Orthographic camera mode (hopefully)

## Contributing

[CONTRIBUTING.md](CONTRIBUTING.md) covers reporting bugs, testing work in progress and building from
source.

## License

[MIT](LICENSE)
