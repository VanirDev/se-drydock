using System;
using System.Collections.Generic;
using Sandbox.Game.Entities;
using VRageMath;

namespace ClientPlugin.Editor;

/// <summary>
/// See-through ghosts of where the symmetric copies of blocks about to be added will go
/// (<see cref="SymmetricCopies.Plan"/>): in the symmetric colour, red where one won't fit or is refused, and will be
/// left out, amber where one goes over a ship core limit and is added anyway.
/// </summary>
public sealed class CopyGhosts
{
    private readonly int maxShellCells;
    private string shown;
    private MyCubeGrid target;
    private readonly List<HashSet<Vector3I>> fits = new List<HashSet<Vector3I>>();
    private readonly HashSet<Vector3I> blocked = new HashSet<Vector3I>();
    private readonly HashSet<Vector3I> over = new HashSet<Vector3I>();

    /// <param name="maxShellCells">Above this many cells, each copy is shown as a box around it.</param>
    public CopyGhosts(int maxShellCells) => this.maxShellCells = maxShellCells;

    public void Reset()
    {
        shown = null;
        target = null;
        fits.Clear();
        blocked.Clear();
        over.Clear();
    }

    /// <summary>
    /// Once per frame: the ghosts of the copies of the blocks about to be added to the grid. <paramref name="key"/>
    /// stands for the blocks, which are asked for again only when it changed, or the grid's blocks or symmetry did.
    /// </summary>
    /// <param name="refused">Copies that fit but won't be added; part of what <paramref name="key"/> stands for.</param>
    /// <param name="overLimit">Copies added though they go over a limit; part of what <paramref name="key"/> stands for.</param>
    public void Draw(ScreenLines lines, MyCubeGrid grid, string key, Func<IReadOnlyList<SymmetricCopies.Placement>> blocks,
        Func<SymmetricCopies.Planned, bool> refused = null, Func<SymmetricCopies.Planned, bool> overLimit = null)
    {
        key = $"{grid.EntityId} {key} {Symmetry.StateOf(grid)} {grid.BlocksCount}";
        if (key != shown)
        {
            shown = key;
            Work(grid, blocks(), refused, overLimit);
        }

        if (target != null)
            Overlay.DrawGhosts(lines, target, fits, blocked, over, maxShellCells);
    }

    private void Work(MyCubeGrid grid, IReadOnlyList<SymmetricCopies.Placement> blocks, Func<SymmetricCopies.Planned, bool> refused,
        Func<SymmetricCopies.Planned, bool> overLimit)
    {
        fits.Clear();
        blocked.Clear();
        over.Clear();
        var byCopy = new Dictionary<SymmetryCopy, HashSet<Vector3I>>();
        foreach (var planned in SymmetricCopies.Plan(grid, blocks))
        {
            if (!planned.Fits || refused?.Invoke(planned) == true)
            {
                blocked.UnionWith(CellBox.Cells(planned.Cells));
                continue;
            }

            if (overLimit?.Invoke(planned) == true)
            {
                over.UnionWith(CellBox.Cells(planned.Cells));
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
