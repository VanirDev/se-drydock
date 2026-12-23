using System;
using System.Collections.Generic;
using System.Linq;
using ClientPlugin.Multiplayer;
using HarmonyLib;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Cube;
using VRageMath;

namespace ClientPlugin.Editor;

/// <summary>
/// Moves and turns blocks within their grid the way the game moves blocks between grids when they split or merge
/// (MyCubeGrid.MoveBlocks): the same block objects are taken out and put back at the new cells, so they keep
/// everything (inventories, settings, names, ids, terminal groups).
/// </summary>
public static class BlockMover
{
    private static readonly Action<MyCubeGrid, MySlimBlock, bool, bool> RemoveBlockInternal =
        AccessTools.MethodDelegate<Action<MyCubeGrid, MySlimBlock, bool, bool>>(AccessTools.Method(typeof(MyCubeGrid), "RemoveBlockInternal"));

    private static readonly Action<MyCubeGrid, MySlimBlock> AddBlockInternal =
        AccessTools.MethodDelegate<Action<MyCubeGrid, MySlimBlock>>(AccessTools.Method(typeof(MyCubeGrid), "AddBlockInternal"));

    // Run by RemoveBlockInternal on a worker thread, where it would read the block's position after it was moved
    private static readonly Action<MyCubeGrid, MySlimBlock> RemoveBlockEdges =
        AccessTools.MethodDelegate<Action<MyCubeGrid, MySlimBlock>>(AccessTools.Method(typeof(MyCubeGrid), "RemoveBlockEdges"));

    private delegate void TransformDelegate(MySlimBlock block, ref MatrixI transform);

    private static readonly TransformDelegate TransformBlock =
        AccessTools.MethodDelegate<TransformDelegate>(AccessTools.Method(typeof(MySlimBlock), "Transform"));

    private static readonly Action<MyCubeGrid, bool> SetBlockTransferInProgress =
        AccessTools.MethodDelegate<Action<MyCubeGrid, bool>>(AccessTools.PropertySetter(typeof(MyCubeGrid), nameof(MyCubeGrid.IsBlockTrasferInProgress)));

    /// <summary>
    /// Moves the blocks by the transform. The cells they go to must be free or their own. The grid is checked for
    /// loose pieces afterwards (held back while the editor is open).
    /// </summary>
    public static void Move(MyCubeGrid grid, List<MySlimBlock> blocks, MatrixI transform) =>
        Move(grid, blocks.Select(block => (block, transform)).ToList());

    /// <summary>The same, each block by its own transform (blocks and their symmetric copies).</summary>
    public static void Move(MyCubeGrid grid, List<(MySlimBlock Block, MatrixI Transform)> moves)
    {
        var blocks = moves.Select(move => move.Block).ToList();
        var moving = new HashSet<MySlimBlock>(blocks);
        var before = blocks.Select(block => block.Min).ToList();
        var oldBoxes = blocks.Select(CellBox.Of).ToList();

        var memberships = TerminalGroups.Memberships(grid, moving);

        SetBlockTransferInProgress(grid, true);
        try
        {
            // All out first: a block may move into cells another moved block leaves
            foreach (var block in blocks)
            {
                block.IsMovedBySplit = true;
                RemoveBlockEdges(grid, block);
                RemoveBlockInternal(grid, block, false, false);
                grid.Physics?.AddDirtyBlock(block);
            }

            foreach (var (block, move) in moves)
            {
                var transform = move;
                TransformBlock(block, ref transform);
                AddBlockInternal(grid, block);
                block.IsMovedBySplit = false;
            }

            TerminalGroups.Restore(grid, memberships);
        }
        finally
        {
            SetBlockTransferInProgress(grid, false);
        }

        foreach (var block in blocks)
            block.UpdateVisual(updatePhysics: true);

        // The faces of the blocks around both the old and the new cells are shown or hidden again
        foreach (var box in oldBoxes.Concat(blocks.Select(CellBox.Of)))
        {
            foreach (var cell in CellBox.Cells(new BoundingBoxI(box.Min - Vector3I.One, box.Max + Vector3I.One)))
                grid.SetCubeDirty(cell);
        }

        // Subassemblies keep their moved members
        Subassemblies.Moved(grid, before, blocks.Select(block => block.Min).ToList());

        // A guest's grids split when the host's do
        if (!SharedWorld.IsGuest)
            grid.DetectDisconnectsAfterFrame();
    }

    /// <summary>
    /// The blocks in the way of blocks put into the cells of <paramref name="boxes"/>: every block in those cells
    /// except the ones in <paramref name="leaving"/> (moved away or removed first).
    /// </summary>
    public static List<MySlimBlock> InTheWay(MyCubeGrid grid, IEnumerable<BoundingBoxI> boxes, ICollection<MySlimBlock> leaving)
    {
        var found = new HashSet<MySlimBlock>();
        var result = new List<MySlimBlock>();
        foreach (var box in boxes)
        {
            foreach (var cell in CellBox.Cells(box))
            {
                var other = grid.GetCubeBlock(cell);
                if (other != null && !leaving.Contains(other) && found.Add(other))
                    result.Add(other);
            }
        }

        return result;
    }
}
