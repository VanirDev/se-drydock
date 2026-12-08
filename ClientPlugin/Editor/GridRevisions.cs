using System;
using System.Runtime.CompilerServices;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Cube;

namespace ClientPlugin.Editor;

/// <summary>
/// A number per grid that changes whenever a block is added to it or removed from it, including blocks moving to
/// another grid when it splits or merges, for keeping what is worked out from the grid's blocks.
/// </summary>
public static class GridRevisions
{
    private sealed class Counters
    {
        public int Blocks;
        public int Models;
        public readonly Action<MyCubeBlock> ModelChanged;

        public Counters()
        {
            ModelChanged = _ => Models++;
        }

        public void Added(MySlimBlock block)
        {
            Blocks++;
            Models++;
            if (block.FatBlock != null)
                block.FatBlock.OnBlockModelChange += ModelChanged;
        }

        public void Removed(MySlimBlock block)
        {
            Blocks++;
            Models++;
            if (block.FatBlock != null)
                block.FatBlock.OnBlockModelChange -= ModelChanged;
        }
    }

    private static readonly ConditionalWeakTable<MyCubeGrid, Counters> Kept = new ConditionalWeakTable<MyCubeGrid, Counters>();
    private static readonly ConditionalWeakTable<MyCubeGrid, Counters>.CreateValueCallback WatchGrid = Watch;

    public static int Of(MyCubeGrid grid) => Kept.GetValue(grid, WatchGrid).Blocks;

    /// <summary>
    /// A number per grid that changes with <see cref="Of"/>, and also when a block's model changes, as it does when the
    /// block is built or ground to another stage (a turret gets its barrels once it is complete).
    /// </summary>
    public static int ModelsOf(MyCubeGrid grid) => Kept.GetValue(grid, WatchGrid).Models;

    private static Counters Watch(MyCubeGrid grid)
    {
        var counters = new Counters();
        foreach (var block in grid.GetFatBlocks())
            block.OnBlockModelChange += counters.ModelChanged;
        grid.OnBlockAdded += counters.Added;
        grid.OnBlockRemoved += counters.Removed;
        return counters;
    }
}

/// <summary>
/// Something worked out from a grid's blocks, kept per grid for as long as the grid lives and made again once the
/// grid has had a block added or removed (<see cref="GridRevisions"/>), or whatever else the revision counts.
/// </summary>
public sealed class GridCache<T> where T : class
{
    private readonly ConditionalWeakTable<MyCubeGrid, Entry> kept = new ConditionalWeakTable<MyCubeGrid, Entry>();
    private readonly Func<MyCubeGrid, T> make;
    private readonly Func<MyCubeGrid, int> revisionOf;

    private sealed class Entry
    {
        public int Revision;
        public T Value;
    }

    /// <param name="make">Works the value out from the grid as it is now.</param>
    /// <param name="revisionOf">The revision the value is kept for, <see cref="GridRevisions.Of"/> by default.</param>
    public GridCache(Func<MyCubeGrid, T> make, Func<MyCubeGrid, int> revisionOf = null)
    {
        this.make = make;
        this.revisionOf = revisionOf ?? GridRevisions.Of;
    }

    public T Of(MyCubeGrid grid)
    {
        var revision = revisionOf(grid);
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
