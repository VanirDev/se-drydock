using System;
using System.Collections.Generic;
using System.Linq;
using Sandbox.Game.Entities;
using VRageMath;

namespace ClientPlugin.Editor;

/// <summary>
/// See-through ghosts of where the symmetric copies of blocks about to be added will go
/// (<see cref="SymmetricCopies.Plan"/>): in the symmetric colour, red where one won't fit and will be left out.
/// </summary>
public sealed class CopyGhosts
{
    private readonly int maxShellCells;
    private string shown;
    private MyCubeGrid target;
    private readonly List<HashSet<Vector3I>> fits = new List<HashSet<Vector3I>>();
    private readonly HashSet<Vector3I> blocked = new HashSet<Vector3I>();

    /// <param name="maxShellCells">Above this many cells, each copy is shown as a box around it.</param>
    public CopyGhosts(int maxShellCells) => this.maxShellCells = maxShellCells;

    public void Reset()
    {
        shown = null;
        target = null;
        fits.Clear();
        blocked.Clear();
    }

    /// <summary>
    /// Once per frame: the ghosts of the copies of the blocks about to be added to the grid. <paramref name="key"/>
    /// stands for the blocks, which are asked for again only when it changed, or the grid's blocks or symmetry did.
    /// </summary>
    public void Draw(ScreenLines lines, MyCubeGrid grid, string key, Func<IReadOnlyList<SymmetricCopies.Placement>> blocks)
    {
        key = $"{grid.EntityId} {key} {Symmetry.StateOf(grid)} {grid.BlocksCount}";
        if (key != shown)
        {
            shown = key;
            Work(grid, blocks());
        }

        if (target == null)
            return;

        var count = fits.Sum(cells => cells.Count) + blocked.Count;
        if (count > maxShellCells)
        {
            foreach (var cells in fits)
                Overlay.DrawGhostBox(lines, target, cells, Overlay.GhostColor);
            Overlay.DrawGhostBox(lines, target, blocked, Overlay.RemovalColor);
            return;
        }

        // As for selections, big ghosts have no faint hidden edges, which would cover the blocks in a mesh of lines
        var halo = count <= Overlay.MaxTargetOutlines;
        foreach (var cells in fits)
            Overlay.DrawGhost(lines, target, cells, Overlay.GhostColor, halo);
        Overlay.DrawGhost(lines, target, blocked, Overlay.RemovalColor, halo);
    }

    private void Work(MyCubeGrid grid, IReadOnlyList<SymmetricCopies.Placement> blocks)
    {
        fits.Clear();
        blocked.Clear();
        var byCopy = new Dictionary<SymmetryCopy, HashSet<Vector3I>>();
        foreach (var planned in SymmetricCopies.Plan(grid, blocks))
        {
            if (!planned.Fits)
            {
                blocked.UnionWith(CellBox.Cells(planned.Cells));
                continue;
            }

            if (!byCopy.TryGetValue(planned.Copy, out var cells))
                byCopy[planned.Copy] = cells = new HashSet<Vector3I>();
            cells.UnionWith(CellBox.Cells(planned.Cells));
        }

        fits.AddRange(byCopy.Values);
        target = grid;
    }
}
