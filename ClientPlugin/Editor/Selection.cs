using System.Collections.Generic;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Cube;
using VRageMath;

namespace ClientPlugin.Editor;

/// <summary>
/// The selected blocks. Blocks that were removed from their grid, or whose grid was closed or split off into a
/// new grid, drop out of the selection on the next <see cref="Prune"/>.
/// </summary>
public sealed class Selection
{
    private readonly HashSet<MySlimBlock> blocks = new HashSet<MySlimBlock>();
    private readonly List<MySlimBlock> pruned = new List<MySlimBlock>();

    public int Count => blocks.Count;

    public bool IsEmpty => blocks.Count == 0;

    public IReadOnlyCollection<MySlimBlock> Blocks => blocks;

    /// <summary>Changes whenever the set of selected blocks may have changed.</summary>
    public int Version { get; private set; }

    public bool Contains(MySlimBlock block) => block != null && blocks.Contains(block);

    public void Clear()
    {
        if (blocks.Count == 0)
            return;

        blocks.Clear();
        Version++;
    }

    public void Set(IEnumerable<MySlimBlock> selected)
    {
        blocks.Clear();
        Add(selected);
        Version++;
    }

    public void Add(IEnumerable<MySlimBlock> selected)
    {
        foreach (var block in selected)
        {
            if (IsAlive(block))
                blocks.Add(block);
        }

        Version++;
    }

    public void Remove(IEnumerable<MySlimBlock> deselected)
    {
        foreach (var block in deselected)
            blocks.Remove(block);

        Version++;
    }

    public void Toggle(MySlimBlock block)
    {
        if (!blocks.Remove(block) && IsAlive(block))
            blocks.Add(block);

        Version++;
    }

    /// <summary>Drops blocks that are no longer part of a live grid.</summary>
    public void Prune()
    {
        pruned.Clear();
        foreach (var block in blocks)
        {
            if (!IsAlive(block))
                pruned.Add(block);
        }

        if (pruned.Count == 0)
            return;

        foreach (var block in pruned)
            blocks.Remove(block);
        pruned.Clear();
        Version++;
    }

    /// <summary>Marks the selection as changed, e.g. after its blocks were moved.</summary>
    public void Touch() => Version++;

    private int boundsVersion = -1;
    private MyCubeGrid boundsGrid;
    private BoundingBoxI bounds;

    /// <summary>The grid and the cells the selection covers, false when it is empty or on several grids.</summary>
    public bool TryGetBounds(out MyCubeGrid grid, out BoundingBoxI box)
    {
        if (boundsVersion != Version)
        {
            boundsVersion = Version;
            boundsGrid = null;
            foreach (var block in blocks)
            {
                var blockBox = new BoundingBoxI(block.Min, block.Max);
                if (boundsGrid == null)
                {
                    boundsGrid = block.CubeGrid;
                    bounds = blockBox;
                }
                else if (block.CubeGrid != boundsGrid)
                {
                    boundsGrid = null;
                    break;
                }
                else
                {
                    bounds.Include(ref blockBox);
                }
            }
        }

        grid = boundsGrid;
        box = bounds;
        return grid != null && !grid.MarkedForClose;
    }

    /// <summary>The selected blocks per grid.</summary>
    public Dictionary<MyCubeGrid, List<MySlimBlock>> ByGrid()
    {
        var result = new Dictionary<MyCubeGrid, List<MySlimBlock>>();
        foreach (var block in blocks)
        {
            if (!result.TryGetValue(block.CubeGrid, out var list))
                result[block.CubeGrid] = list = new List<MySlimBlock>();
            list.Add(block);
        }

        return result;
    }

    private static bool IsAlive(MySlimBlock block)
    {
        var grid = block?.CubeGrid;
        return grid != null && !grid.MarkedForClose && !grid.Closed && grid.GetCubeBlock(block.Position) == block;
    }
}
