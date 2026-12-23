using System.Collections.Generic;
using System.Linq;
using ClientPlugin.Multiplayer;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Cube;
using VRage.Game;
using VRage.Game.ModAPI;
using VRage.Utils;
using VRageMath;

namespace ClientPlugin.Editor;

/// <summary>
/// Changes to a grid's blocks that don't go through the game's block builder, for every tool and the undo history. Made
/// only where the world's grids are (offline, or on the host), which also tells the other players (<see cref="GridSync"/>).
/// </summary>
public static class GridWrites
{
    /// <summary>Adds the block as its builder has it, null if it can't be added.</summary>
    public static MySlimBlock Add(MyCubeGrid grid, MyObjectBuilder_CubeBlock builder)
    {
        GridSync.BeforeAdding(grid);
        if (((IMyCubeGrid)grid).AddBlock(builder, false) is not MySlimBlock block)
            return null;

        SlimBlocks.ForgetDefaultName(block);
        GridSync.Added(grid, block);
        return block;
    }

    /// <summary>Removes the block without the block builder's side effects (it drops inventories into space).</summary>
    public static void Remove(MySlimBlock block)
    {
        var grid = block.CubeGrid;
        UndoHistory.EndHeldWith(grid, block.Min);
        GridSync.BeforeRemoving(grid);
        grid.RemoveBlock(block, updatePhysics: grid.Physics != null);
    }

    /// <summary>Moves blocks within their grid, each by its own transform (<see cref="BlockMover"/>).</summary>
    public static void Move(MyCubeGrid grid, List<(MySlimBlock Block, MatrixI Transform)> moves)
    {
        foreach (var (block, _) in moves)
            UndoHistory.EndHeldWith(grid, block.Min);
        GridSync.Flush();
        GridSync.BeforeAdding(grid);
        var before = moves.Select(move => (Box: CellBox.Of(move.Block), move.Transform)).ToList();
        BlockMover.Move(grid, moves);
        GridSync.Moved(grid, before);
    }

    /// <summary>Gives the block the colour, the skin or both.</summary>
    public static void Paint(MySlimBlock block, Vector3? color, MyStringHash? skin)
    {
        UndoHistory.EndHeldWith(block.CubeGrid, block.Min);
        block.CubeGrid.ChangeColorAndSkin(block, color, skin);
        GridSync.Painted(block, color, skin);
    }
}
