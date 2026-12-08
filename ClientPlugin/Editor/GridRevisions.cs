using System;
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
    private static readonly ConditionalWeakTable<MyCubeGrid, StrongBox<int>>.CreateValueCallback WatchGrid = Watch;

    public static int Of(MyCubeGrid grid) => Counters.GetValue(grid, WatchGrid).Value;

    private static StrongBox<int> Watch(MyCubeGrid grid)
    {
        var counter = new StrongBox<int>();
        grid.OnBlockAdded += _ => counter.Value++;
        grid.OnBlockRemoved += _ => counter.Value++;
        return counter;
    }
}

/// <summary>
/// Something worked out from a grid's blocks, kept per grid for as long as the grid lives and made again once the
/// grid has had a block added or removed (<see cref="GridRevisions"/>).
/// </summary>
public sealed class GridCache<T> where T : class
{
    private readonly ConditionalWeakTable<MyCubeGrid, Entry> kept = new ConditionalWeakTable<MyCubeGrid, Entry>();
    private readonly Func<MyCubeGrid, T> make;

    private sealed class Entry
    {
        public int Revision;
        public T Value;
    }

    /// <param name="make">Works the value out from the grid as it is now.</param>
    public GridCache(Func<MyCubeGrid, T> make)
    {
        this.make = make;
    }

    public T Of(MyCubeGrid grid)
    {
        var revision = GridRevisions.Of(grid);
        if (kept.TryGetValue(grid, out var entry) && entry.Revision == revision)
            return entry.Value;

        if (entry == null)
        {
            entry = new Entry();
            kept.Add(grid, entry);
        }

        entry.Revision = revision;
        entry.Value = make(grid);
        return entry.Value;
    }
}
