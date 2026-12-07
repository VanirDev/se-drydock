using System.Collections.Generic;
using System.Linq;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Cube;
using VRage.Game.ModAPI;

namespace ClientPlugin.Editor;

/// <summary>
/// In the editor, the symmetric copies of what the block builder does are made here, not by the builder (whose own
/// symmetry the editor keeps off, <see cref="Symmetry.MirrorMode"/>): a block it places gets every mirrored and
/// turned copy (<see cref="Symmetry.Of"/>), a block it removes takes its copies along, in the same undo step. A copy
/// whose cells are taken is left out, as the builder leaves out its mirrored blocks.
/// </summary>
public static class BuilderSymmetry
{
    // Blocks the block builder added or removed, to do the same to their copies on the next update
    private static readonly List<MySlimBlock> Added = new List<MySlimBlock>();
    private static readonly List<(MyCubeGrid Grid, MySlimBlock Block)> Removed = new List<(MyCubeGrid, MySlimBlock)>();
    private static bool applying;

    /// <summary>Called for every block added to a grid: one the builder placed gets its copies.</summary>
    internal static void OnBlockAdded(MyCubeGrid grid, MySlimBlock block)
    {
        if (IsBuilderChange(grid))
            Added.Add(block);
    }

    /// <summary>Called for every block about to be removed: one the builder removes takes its copies along.</summary>
    internal static void OnBlockRemoving(MyCubeGrid grid, MySlimBlock block)
    {
        if (IsBuilderChange(grid) && !grid.IsBlockTrasferInProgress)
            Removed.Add((grid, block));
    }

    /// <summary>
    /// A change made by the block builder: in the editor, with a block in hand, and not by the editor itself or an
    /// undo. Cut (Ctrl + X) also works with a block in hand, but puts it away first.
    /// </summary>
    private static bool IsBuilderChange(MyCubeGrid grid)
    {
        return !applying && ShipyardController.IsOpen && MyCubeBuilder.Static?.IsActivated == true && UndoHistory.Recording
               && grid.InScene && !grid.IsPreview && Symmetry.Of(grid).Count > 0;
    }

    /// <summary>Forgets what the builder did, when the editor closes.</summary>
    public static void Reset()
    {
        Added.Clear();
        Removed.Clear();
    }

    /// <summary>Once per frame while the editor is open: does to the copies what the builder did.</summary>
    public static void Update()
    {
        if (Added.Count == 0 && Removed.Count == 0)
            return;

        applying = true;
        try
        {
            foreach (var (grid, block) in Removed)
            {
                if (grid.MarkedForClose)
                    continue;

                foreach (var copy in Symmetry.Of(grid))
                {
                    // The block is gone already: its copy is found by its cells and kind
                    var other = copy.CopyOf(grid, CellBox.Of(block), block.BlockDefinition);
                    if (other != null && other != block)
                        grid.RemoveBlock(other, updatePhysics: true);
                }
            }

            foreach (var group in Added.GroupBy(block => block.CubeGrid))
            {
                var grid = group.Key;
                if (grid == null || grid.MarkedForClose)
                    continue;

                var placed = group.Where(block => grid.GetCubeBlock(block.Min) == block).ToList();
                foreach (var copy in Symmetry.Of(grid))
                {
                    foreach (var block in placed)
                    {
                        var builder = copy.Builder(block.GetObjectBuilder(copy: true), block.BlockDefinition);
                        builder.EntityId = 0;
                        if (!CellBox.Cells(SymmetricCopies.Cells(builder)).Any(grid.CubeExists))
                            ((IMyCubeGrid)grid).AddBlock(builder, false);
                    }
                }
            }
        }
        finally
        {
            applying = false;
            Reset();
        }
    }
}
