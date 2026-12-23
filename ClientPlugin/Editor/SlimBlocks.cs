using System.Text;
using HarmonyLib;
using Sandbox.Game.Entities.Cube;

namespace ClientPlugin.Editor;

public static class SlimBlocks
{
    private static readonly AccessTools.FieldRef<MyTerminalBlock, StringBuilder> DefaultCustomName =
        AccessTools.FieldRefAccess<MyTerminalBlock, StringBuilder>("m_defaultCustomName");

    /// <summary>The block is still in its grid, and the grid is still open.</summary>
    public static bool IsLive(MySlimBlock block)
    {
        var grid = block.CubeGrid;
        return grid != null && !grid.MarkedForClose && grid.GetCubeBlock(block.Min) == block;
    }

    /// <summary>
    /// A block added from its builder gets a new number while it is set up, and its default name ("Thruster 20") is
    /// made from that before the builder's number is restored. Cleared, the name is made again from the restored number.
    /// </summary>
    public static void ForgetDefaultName(MySlimBlock block)
    {
        if (block.FatBlock is MyTerminalBlock terminal)
            DefaultCustomName(terminal)?.Clear();
    }
}
