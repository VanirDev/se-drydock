using Sandbox.Game.Entities.Cube;

namespace ClientPlugin.Editor;

public static class SlimBlocks
{
    /// <summary>The block is still in its grid, and the grid is still open.</summary>
    public static bool IsLive(MySlimBlock block)
    {
        var grid = block.CubeGrid;
        return grid != null && !grid.MarkedForClose && grid.GetCubeBlock(block.Min) == block;
    }
}
