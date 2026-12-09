# Drydock

Drydock is a [Pulsar](https://github.com/SpaceGT/Pulsar) plugin that adds a CAD-style ship editor
to Space Engineers. Instead of flying around in first person, you orbit, pan and zoom around the
ship with the mouse and build from on-screen panels, similar to Fusion 360 or SOLIDWORKS, though
non-parametric.

It is a design tool for **offline single player creative** worlds: design the ship there, save it
as a blueprint (Ctrl+B), then build it in survival with a projector.

**Requires Space Engineers 1.211 or newer**, which added the screen-space drawing API that Drydock
draws its UI with.

## Status

Early development, not yet on PluginHub. To try it now, see
[Testing pre-release versions](#testing-pre-release-versions).

Working so far:

- Editor mode: orbit camera, snap views, top bar, grids panel, the block under the cursor highlighted
- Placing and removing blocks with the mouse, lines and rectangles, the block palette and toolbar
- Selection: click and box select, delete, copy and paste, properties panel
- Moving and turning blocks with a gizmo, growing the selection box face by face
- Paint tool and paint panel, undo and redo, subassemblies, mirror planes and rotational symmetry

Still planned: measuring, ship statistics and a view cube.

## Controls

| Input | Action |
|---|---|
| Ctrl+Shift+Y | Open or close the Drydock editor (configurable) |
| Middle mouse drag | Orbit around the pivot (pan with the Fusion 360 camera controls) |
| Shift + middle mouse drag | Pan (orbit with the Fusion 360 camera controls) |
| Mouse wheel | Zoom |
| W / A / S / D | Move the pivot forward, left, back and right, in the plane square to the orbit's up axis. Meanwhile a grid on the cell edges of the grid you are editing shows in that plane around the pivot, fading out towards its edge, so you can see how far you went. Shift moves faster |
| Space / C | Move the pivot (and that plane) up and down |
| Settings menu (cog in the top bar) | The top bar at the top of the screen or down the left (against the side panel, centred vertically; the panel tab stays at the top), the camera controls (Blender, the default, or Fusion 360) and how fast W, A, S, D, Space and C move. Also in the plugin's settings |
| F, or Frame the grid in the View menu | Frame the grid you are editing |
| Top bar | A row of icons at the top of the screen (or a column at the left, see Settings): Build, Select, Move, Rotate, Paint, Undo, Redo, the Symmetry, View and Scene menus (they open next to it), the colour swatch, Settings and Close. Hover one for its keys. Build takes the last block used again. A tool's options open under the bar (at the top of the view with the bar at the left) |
| G, or the panel tab (at the left panel's top right corner, or the screen's top left while the panel is hidden) | Show or hide the panel at the left (the block palette, or the paint panel while painting). Kept between sessions |
| Grids panel (top right) | Every grid, the one you are editing (the focus) and its subgrids first. Click a grid to select it as a whole (Shift adds, Ctrl toggles), Focus (or a double click) edits it and centres the camera on it |
| Click a block of another grid | Selects that whole grid (Move, Delete, Copy, Paint and Focus work on it). Click one of its blocks again to select just that block, while you keep editing your grid |
| Numpad 1 / 3 / 7 / 5 | Front / right / top / isometric view (Ctrl flips to the opposite side) |
| View menu (top bar) | Frame the grid, the standard views, which side of the grid is up for the orbit camera, and whether selected blocks are tinted |
| Outlines | Selected blocks, hovered blocks and symmetric copies are outlined as a shell: only the edges where their surface ends or turns a corner, so blocks next to each other read as one region and a block left out among them shows as a gap. Selected blocks' outer faces are tinted too (View menu), except in the Paint tool, where colours show true. Outlines are thin lines drawn on the screen, the same width at any distance. Edges the camera can't see are faint on the blocks under the cursor and on selections of up to 400 blocks, and left out of bigger selections; boxes, mirror planes and the rotation axis go faint where blocks are in front of them |
| Aiming | The block under the cursor is the one whose model the cursor is on, glass included, and a part that sticks out of its block's cells (a turret's barrel) picks its block. The cursor sees through the open parts of blocks that don't fill their cells (railings, half blocks, slopes) to the block behind. A block whose model has no shape to aim at (some modded blocks) is aimed at by its cells. Hovering, clicking, the Paint tool and copying use it; a block in hand is placed the game's way |
| Scene menu (top bar) | Sky or a plain grey / white backdrop, a custom light direction (optionally following the camera) and the ambient light strength |
| Click a block in the palette | Start placing that block in the current grid size; click it again to switch size |
| Drag a block from the palette onto the toolbar | Put it into that toolbar slot |
| Alt + click, with a block in hand | Take the block under the cursor in hand instead (eyedropper). While Alt is held the cursor is an eyedropper and the block it takes is highlighted |
| Alt + drag, with a block in hand | Pick up the block under the cursor like a palette tile, to drop it onto a toolbar slot |
| Click a toolbar slot, or 1-9 | Use the block in that slot (0 puts it away) |
| Ctrl + 1-9 | Switch toolbar page |
| Ctrl + mouse wheel | Next / previous variant of the block in hand |
| Left click | Place the block |
| Right click | Remove the block under the cursor |
| Ctrl + left drag | Place a line of blocks along the grid axis closest to the cursor |
| Ctrl + Shift + left drag | Fill a rectangle in the grid plane that faces the camera |
| Ctrl + right drag | Remove a line or rectangle of blocks |
| PgUp / PgDn / Home / End / Ins / Del | Rotate the block (vanilla rotation keys) |
| Left click, nothing in hand | Select a block (Shift adds, Ctrl toggles, empty space clears) |
| Left drag, nothing in hand | Box select: left to right selects blocks inside, right to left also blocks it touches (Shift adds, Ctrl removes) |
| Q / E / R / B, or Select / Move / Rotate / Paint in the top bar | Switch tool |
| Drag a face handle of the selection box (Select) | Grow or shrink the box one cell at a time: blocks it grows over are selected, blocks it leaves are deselected |
| Drag an arrow or a plane square (Move) | Move the selection in whole cells along the grid's axes |
| Drag a ring (Rotate) | Turn the selection in quarter turns around its centre |
| Ctrl + drag an arrow, a plane square or a ring | Array mode: move or turn a see-through copy of the selection, leaving the selection where it is. Nothing is added until you confirm, so you can keep dragging it and switch between Move and Rotate (E / R). A box above the toolbar sets the array's count (typed, - / +, the wheel over it, or the - and + keys): each further copy is moved and turned from the one before the way the first is from the selection. Confirm (or Enter) adds them all in one undo step and selects them; Cancel (or Esc) drops them. Letting go of the first drag where it started drops the copy |
| Releasing a move or turn | Applied right away when the blocks end up free. Otherwise the move waits as a see-through preview: keep dragging, Esc cancels. Taking a block or pasting cancels it too |
| Ctrl + Z / Ctrl + Y (or Ctrl + Shift + Z), Undo / Redo in the top bar | Undo and redo: placing, removing, painting, moving, turning, pasting and deleting blocks, also grids that appeared or went away. The selection is part of the history: a click, box, Ctrl + A or grid picked in the grids panel is a step of its own (a drag of a selection box face is one step), so Ctrl + Z goes back to the selection before it. Undoing a change to the blocks also puts the selection back as it was before it, and redoing as it was after it (what a paste, move or copy selected). Reopening the editor brings back the selection the history ended with. Up to 200 changes to blocks are kept, selection steps don't count against that. The history is kept until the world unloads; a step that no longer fits the grid (something was built or removed in the meantime) clears it |
| Ctrl + G, or Make subassembly (properties panel) | Group the selected blocks of one grid into a subassembly: clicking or boxing any of its blocks selects all of them, so it moves, turns, copies and is removed as one. Selected subassemblies go into the new one whole, so subassemblies can hold other subassemblies. Its name can be changed in the properties panel. The grids panel lists each grid's subassemblies as a tree; click one to select it, double click to open it |
| Double click a subassembly, or Open (properties panel) | Open it to work inside it, shown by a faint box around it and its path at the top left of the view. Its own blocks are picked one by one and the subassemblies in it act as single blocks; Ctrl + A selects all of it, a box selects only inside it, and blocks placed or pasted on its grid join it. A click on a block outside it closes levels until that block is inside. Esc (with nothing selected) closes one level and a name in the path goes back up to it; both select the subassembly you came out of |
| Subassemblies and the block in hand | A subassembly is removed whole, like one big block: right-click or Ctrl + right-drag on any of its blocks removes all of it (and the symmetric copies of its blocks), in one undo step. Hovering it with a block in hand shows in red all that a right click removes. The Paint tool paints it whole too |
| Ctrl + Shift + G, or Break up | Break the selected subassemblies up one level: their blocks and the subassemblies in them stay, in the subassembly they were in |
| Symmetry menu (top bar, with a dot while symmetry is on) | Rotational symmetry: turned copies around an axis of the grid you are editing, 2 copies (half turns) or 4 (quarter turns), the axis through the middle of the selection or the grid. Placing and removing blocks does the turned copies too, and they go along like mirrored copies. Kept with the grid. Also: mirror mode on or off (also the game's symmetry key, M) and the planes of the grid you are editing: each plane on or off, moved by half a block, or put through the middle of the selection. Planes are drawn while mirror mode is on |
| In mirror mode | The editor makes every mirrored and turned copy itself, the same way for every tool; the game's own mirroring stays off while the editor is open and gets the editor's setting back when it closes. With a block in hand, see-through ghosts show where its copies go (also for a Ctrl + drag line or plane), red where one won't fit and will be left out, and a Ctrl + right drag shows the copies of the area it removes. The selection's symmetric copies are outlined in teal and go along: moving and turning moves them mirrored, Delete removes them, Paint and the Paint tool paint them, copies (Ctrl + C) and pastes (Ctrl + V) get symmetric copies, subassemblies included. While the paste preview sits on a grid, see-through ghosts show where its copies will go, red where one won't fit and will be left out. Of a block and its copies, the first selected leads and the others follow mirrored, selected or not |
| Ctrl + A | Select every block of the target grid and its subgrids; on the opened subassembly's grid, only its blocks |
| Delete | Remove the selected blocks (asks first for 100 or more, or a whole grid) |
| B, or Paint in the top bar | Paint tool: the blocks where the cursor points show the colour and skin from the colour picker before you click. Click paints them, drag keeps painting (one undo step per stroke). Radius (Shift + wheel, [ and ], or the slider in the brush options under the top bar) paints the blocks around the cursor too; "Surface only" keeps to the surface the cursor points at. Alt + click takes a block's colour and skin (eyedropper): while Alt is held the cursor is an eyedropper with its tip on the block, the preview is off, so the block shows its real colour, and the brush options give its hex code and skin; the paint panel marks its row. Esc goes back to Select |
| Paint panel (left, while the Paint tool is chosen) | The game colour picker's contents: the 14 colour slots, hue, saturation and value, hex code, skins, Apply colour and Apply skin. Below them, every colour and skin in use on the grid you are editing and its subgrids, most used first; hovering one outlines its blocks. Click one to edit it with the picker: every block with that colour changes as you drag, one undo step per drag, and a skin clicked meanwhile changes their skin. Select, Paint slot (paint them with the selected slot) and Take (paint and build with it) act on it; Done goes back to editing the slot. Paint all paints every block with the selected slot's colour and skin |
| Paint (properties panel) | Paint the selection with the colour and skin from the colour picker |
| P, or the colour swatch in the top bar | Open the game's colour picker |
| Ctrl + C | Copy the selection, for Ctrl + V. To drag copies into place, Ctrl + drag the Move or Rotate gizmo (array mode) |
| Ctrl + X | Copy the selection, then remove it and show the paste preview at the mouse |
| Ctrl + V | Paste what was copied last with the mouse. What a paste places is selected |
| While pasting | Left click pastes (snapping to and merging into a grid like the game's paste), rotation keys rotate, Ctrl + wheel moves the preview closer or further, Esc stops |
| Leaving the editor | Grids don't split while the editor is open. If removing or moving blocks left a grid in pieces, leaving asks first: Leave splits it (pieces with nothing that can stand alone are removed), Stay selects the loose pieces |
| Esc | Cancel a box or handle drag, cancel a waiting move, leave the search box, stop placing, clear the selection, close the opened subassembly one level at a time, then open the game's pause menu (over the editor, which stays open; close the editor with its hotkey or Close in the top bar) |

Subassemblies are kept in the grid itself, so they are saved with the world and come along when the grid is
copied, pasted or saved as a blueprint.

## Building

Prerequisites:

- [.NET 10 SDK](https://dotnet.microsoft.com/en-us/download/dotnet/10.0), plus the
  [.NET Framework 4.8.1 Developer Pack](https://dotnet.microsoft.com/en-us/download/dotnet-framework/net481)
  on Windows
- A Space Engineers 1.211+ install (only its `Bin64` folder is needed to compile)

The game is located automatically through Steam. To point the build at a different `Bin64`
folder, create `Directory.Build.props.user` in the repository root (it is not committed):

```xml
<Project>
  <PropertyGroup>
    <Bin64>C:\path\to\SpaceEngineers\Bin64</Bin64>
    <!-- Optional: deploy each build into Pulsar's Local plugin folder -->
    <Pulsar>$(APPDATA)\Pulsar</Pulsar>
  </PropertyGroup>
</Project>
```

Then run `dotnet build`. On Windows this builds both `net48` (Pulsar `Legacy`) and `net10.0`
(Pulsar `Interim`); elsewhere it builds `net10.0` only.

Restart the game after each build: Pulsar loads plugins only when the game starts.

## Testing pre-release versions

Changes land on the `main` branch before they are released, and work in progress lives on other
branches. To try either, run Drydock from a local copy of this repository. Pulsar can compile it
from source itself, so a tester needs neither the .NET SDK nor an IDE.

### 1. Get the source

With Git:

```sh
git clone https://github.com/VanirDev/se-drydock.git
cd se-drydock
git switch <branch>   # optional: a branch other than main
```

Later, `git pull` updates it to the newest commit of that branch.

Without Git: open the [repository](https://github.com/VanirDev/se-drydock), choose the branch
from the branch menu, then **Code > Download ZIP** and extract it somewhere it can stay (for
example `Documents\se-drydock`). To update, download it again and replace the folder's contents.

Either way, the folder you end up with is the one holding `Drydock.xml`.

### 2. Load it in Pulsar

1. Start Pulsar with the `-sources` option, which turns on the **Sources** dialog. For a
   shortcut, add it to the shortcut's target after the program's path.
2. In **Sources**, add the folder from step 1 as a development folder.
3. In the plugin list, enable the development folder. If it doesn't show as Drydock, double click
   it and choose `Drydock.xml` from the folder.
4. If you also have Drydock from PluginHub or a `Local` build enabled, disable those: only one copy
   may be loaded at a time.
5. Start the game. Pulsar compiles the plugin as the game starts, the same way it compiles
   released plugins for players, so this is also the way to check a build before it is released.

After updating the folder, restart the game to load the new version. If the plugin fails to
compile, the reason is in the Pulsar log (`%AppData%\Pulsar\Legacy\info.log`).

Pulsar's **Profiles** can keep this setup as its own plugin list, so switching between the
pre-release and the released version is one click.

### Building it yourself instead

Developers can also build with `dotnet build` as described in [Building](#building), with
`<Pulsar>` set so each build is copied into Pulsar's `Local` plugin folder. Enable it under the
local plugins in Pulsar's plugin list, again with no other copy of Drydock enabled.

## Reporting bugs

Open an issue on [GitHub](https://github.com/VanirDev/se-drydock/issues) with the Pulsar log
(`%AppData%\Pulsar\Legacy\info.log`) and the game log attached. When testing a pre-release
version, say which branch and commit you ran (`git log -1 --oneline`, or the date of the ZIP
download).

## License

[MIT](LICENSE)
