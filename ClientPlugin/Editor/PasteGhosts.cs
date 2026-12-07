using System.Collections.Generic;
using System.Linq;
using Sandbox.Game.Entities;
using VRageMath;

namespace ClientPlugin.Editor;

/// <summary>
/// While the paste preview sits on a grid that has symmetric copies (mirror mode, rotational symmetry), see-through
/// ghosts show where the paste's copies will go: in the symmetric colour, or red where a copy won't fit and will be
/// left out (<see cref="SymmetricCopies.Add"/>).
/// </summary>
public static class PasteGhosts
{
    // Above this many cells, each copy is shown as a box around it
    private const int MaxShellCells = 6000;

    private static readonly Color FitColor = new Color(60, 255, 215);
    private static readonly Color BlockedColor = new Color(255, 60, 50);

    private static string shown;
    private static MyCubeGrid target;
    private static readonly List<HashSet<Vector3I>> Fits = new List<HashSet<Vector3I>>();
    private static readonly HashSet<Vector3I> Blocked = new HashSet<Vector3I>();

    /// <summary>The blocks that will be copied, and those that won't fit, for the preview as it is now.</summary>
    public static int Copies { get; private set; }

    public static int Skipped { get; private set; }

    public static void Reset()
    {
        shown = null;
        target = null;
        Fits.Clear();
        Blocked.Clear();
        Copies = Skipped = 0;
    }

    /// <summary>Once per frame while pasting: works the ghosts out again when the preview moved, and draws them.</summary>
    public static void Draw(MyCubeGrid grid, IReadOnlyList<MyCubeGrid> previews)
    {
        // Copies are added only when the whole paste lands on the one grid
        if (grid == null || grid.MarkedForClose || previews.Count != 1 || !TryCellMapping(previews[0], grid, out var mapping))
        {
            Reset();
            return;
        }

        var key = $"{grid.EntityId} {mapping.Translation} {mapping.Forward} {mapping.Up} {Symmetry.StateOf(grid)} {grid.BlocksCount} {previews[0].BlocksCount}";
        if (key != shown)
        {
            shown = key;
            Work(grid, previews[0], mapping);
        }

        if (target == null)
            return;

        var total = Fits.Sum(cells => cells.Count) + Blocked.Count;
        if (total > MaxShellCells)
        {
            foreach (var cells in Fits)
                Overlay.DrawGhostBox(target, cells, FitColor);
            Overlay.DrawGhostBox(target, Blocked, BlockedColor);
            return;
        }

        foreach (var cells in Fits)
            Overlay.DrawCellShell(target, cells, FitColor * 0.8f, FitColor * 0.16f);
        Overlay.DrawCellShell(target, Blocked, BlockedColor * 0.8f, BlockedColor * 0.2f);
    }

    /// <summary>The copies of the preview's blocks in the grid's cells, in the order they will be added after the paste.</summary>
    private static void Work(MyCubeGrid grid, MyCubeGrid preview, MatrixI mapping)
    {
        Fits.Clear();
        Blocked.Clear();
        Copies = Skipped = 0;
        target = null;

        var copies = Symmetry.Of(grid);
        if (copies.Count == 0)
            return;

        var boxes = preview.GetBlocks().Select(block => CellTransform.Apply(mapping, CellBox.Of(block))).ToList();
        var taken = new HashSet<(Vector3I, Vector3I)>(boxes.Select(box => (box.Min, box.Max)));
        var used = new HashSet<Vector3I>(boxes.SelectMany(CellBox.Cells));
        foreach (var copy in copies)
        {
            var fit = new HashSet<Vector3I>();
            foreach (var box in boxes)
            {
                var copied = copy.Apply(box);
                if (!taken.Add((copied.Min, copied.Max)))
                    continue;

                var cells = CellBox.Cells(copied).ToList();
                if (cells.Any(cell => used.Contains(cell) || grid.CubeExists(cell)))
                {
                    Blocked.UnionWith(cells);
                    Skipped++;
                    continue;
                }

                used.UnionWith(cells);
                fit.UnionWith(cells);
                Copies++;
            }

            if (fit.Count > 0)
                Fits.Add(fit);
        }

        target = grid;
    }

    /// <summary>
    /// The preview's cells in the grid's cells, when they line up: the same grid size, turned by whole quarter turns,
    /// and shifted by whole cells. The game only pastes onto a grid then.
    /// </summary>
    private static bool TryCellMapping(MyCubeGrid from, MyCubeGrid to, out MatrixI mapping)
    {
        mapping = default;
        if (from.GridSizeEnum != to.GridSizeEnum)
            return false;

        var relative = from.WorldMatrix * to.PositionComp.WorldMatrixNormalizedInv;
        var forward = Base6Directions.GetClosestDirection((Vector3)relative.Forward);
        var up = Base6Directions.GetClosestDirection((Vector3)relative.Up);
        if (Vector3.Dot((Vector3)relative.Forward, Base6Directions.GetVector(forward)) < 0.999f
            || Vector3.Dot((Vector3)relative.Up, Base6Directions.GetVector(up)) < 0.999f)
            return false;

        var offset = relative.Translation / to.GridSize;
        var cells = new Vector3I((int)System.Math.Round(offset.X), (int)System.Math.Round(offset.Y), (int)System.Math.Round(offset.Z));
        if ((offset - (Vector3D)cells).AbsMax() > 0.05)
            return false;

        mapping = new MatrixI(ref cells, forward, up);
        return true;
    }
}
