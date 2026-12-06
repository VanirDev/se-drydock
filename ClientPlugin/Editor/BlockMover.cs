using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Cube;
using Sandbox.Game.GameSystems;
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

    internal static readonly AccessTools.FieldRef<MyCubeGrid, List<MyBlockGroup>> BlockGroups =
        AccessTools.FieldRefAccess<MyCubeGrid, List<MyBlockGroup>>("BlockGroups");

    internal static readonly AccessTools.FieldRef<MyBlockGroup, HashSet<MyTerminalBlock>> GroupBlocks =
        AccessTools.FieldRefAccess<MyBlockGroup, HashSet<MyTerminalBlock>>("Blocks");

    internal static readonly Action<MyCubeGrid, MyBlockGroup, bool> AddGroup =
        AccessTools.MethodDelegate<Action<MyCubeGrid, MyBlockGroup, bool>>(AccessTools.Method(typeof(MyCubeGrid), "AddGroup", new[] { typeof(MyBlockGroup), typeof(bool) }));

    /// <summary>
    /// Moves the blocks by the transform. The cells they go to must be free or their own. The grid is checked for
    /// loose pieces afterwards (held back while the editor is open).
    /// </summary>
    public static void Move(MyCubeGrid grid, List<MySlimBlock> blocks, MatrixI transform)
    {
        var moving = new HashSet<MySlimBlock>(blocks);
        var oldBoxes = blocks.Select(CellBox.Of).ToList();

        // Taking a block out also takes it out of its terminal groups, and drops groups left empty
        var memberships = new List<(MyBlockGroup Group, List<MyTerminalBlock> Blocks)>();
        foreach (var group in BlockGroups(grid))
        {
            var members = GroupBlocks(group).Where(block => moving.Contains(block.SlimBlock)).ToList();
            if (members.Count > 0)
                memberships.Add((group, members));
        }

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

            foreach (var block in blocks)
            {
                TransformBlock(block, ref transform);
                AddBlockInternal(grid, block);
                block.IsMovedBySplit = false;
            }

            // Adding the group again also updates the terminal system's own copy of it, which lost the blocks too
            foreach (var (group, members) in memberships)
            {
                GroupBlocks(group).UnionWith(members);
                AddGroup(grid, group, true);
            }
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

        grid.DetectDisconnectsAfterFrame();
    }

    /// <summary>The transform that undoes <paramref name="transform"/>.</summary>
    public static MatrixI Inverse(MatrixI transform)
    {
        MatrixI.Invert(ref transform, out var result);
        return result;
    }
}
