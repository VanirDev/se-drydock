using System.Runtime.CompilerServices;
using Sandbox.Game.Entities;

namespace ClientPlugin.Editor;

/// <summary>
/// A number per grid that changes whenever a block is added to it or removed from it, including blocks moving to
/// another grid when it splits or merges, for keeping what is worked out from the grid's blocks.
/// </summary>
public static class GridRevisions
{
    private static readonly ConditionalWeakTable<MyCubeGrid, StrongBox<int>> Counters = new ConditionalWeakTable<MyCubeGrid, StrongBox<int>>();

    public static int Of(MyCubeGrid grid) => Counters.GetValue(grid, Watch).Value;

    private static StrongBox<int> Watch(MyCubeGrid grid)
    {
        var counter = new StrongBox<int>();
        grid.OnBlockAdded += _ => counter.Value++;
        grid.OnBlockRemoved += _ => counter.Value++;
        return counter;
    }
}
