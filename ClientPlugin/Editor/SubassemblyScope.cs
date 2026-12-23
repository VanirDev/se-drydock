using System;
using System.Collections.Generic;
using System.Linq;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Cube;
using VRageMath;

namespace ClientPlugin.Editor;

/// <summary>
/// The subassembly the editor works inside, if one is opened (<see cref="Open"/>), and how blocks are picked from
/// there: its own blocks one by one, the subassemblies in it as single blocks, and blocks outside it as at the grid's
/// top level. Blocks placed or pasted onto its grid join it.
/// </summary>
public static class SubassemblyScope
{
    private static MyCubeGrid openGrid;
    private static Guid openId;
    private static int changes;

    // Lets go of the opened subassembly when it is gone (removed, undone)
    static SubassemblyScope() => Subassemblies.Stored += grid =>
    {
        if (grid == openGrid && Subassemblies.ById(grid, openId) == null)
            CloseAll();
    };

    /// <summary>Counts changes to any grid's subassemblies and to the opened one, so panels notice them.</summary>
    public static int Version => Subassemblies.Version + changes;

    /// <summary>The subassembly being worked inside, null at the top level.</summary>
    public static Subassembly Opened => openGrid == null || openGrid.MarkedForClose ? null : Subassemblies.ById(openGrid, openId);

    public static MyCubeGrid OpenedGrid => Opened != null ? openGrid : null;

    /// <summary>The id of the grid's opened subassembly, <see cref="Guid.Empty"/> when none is open there.</summary>
    public static Guid OpenIn(MyCubeGrid grid) => grid != null && grid == openGrid ? openId : Guid.Empty;

    /// <summary>Works inside the subassembly (null: the grid's top level).</summary>
    public static void Open(MyCubeGrid grid, Subassembly subassembly)
    {
        openGrid = subassembly == null ? null : grid;
        openId = subassembly?.Id ?? Guid.Empty;
        changes++;
    }

    /// <summary>Goes up one level, to the subassembly the opened one is in or the grid's top level. False if none was open.</summary>
    public static bool CloseOne()
    {
        var opened = Opened;
        if (opened == null)
        {
            CloseAll();
            return false;
        }

        Open(openGrid, Subassemblies.ById(openGrid, opened.Parent));
        return true;
    }

    /// <summary>The grid and id of the opened subassembly as they are kept, null and <see cref="Guid.Empty"/> without one.</summary>
    internal static (MyCubeGrid Grid, Guid Id) State => (openGrid, openId);

    /// <summary>Works inside another player's opened subassembly while their edits are made, until <see cref="Restore"/>.</summary>
    internal static void Swap(long grid, Guid id)
    {
        openGrid = grid != 0 && MyEntities.TryGetEntityById(grid, out MyCubeGrid found) ? found : null;
        openId = openGrid == null ? Guid.Empty : id;
    }

    /// <summary>Goes back to what <see cref="State"/> gave, unless it went away meanwhile.</summary>
    internal static void Restore((MyCubeGrid Grid, Guid Id) state)
    {
        (openGrid, openId) = state;
        if (openGrid != null && Opened == null)
            CloseAll();
    }

    public static void CloseAll()
    {
        if (openGrid == null && openId == Guid.Empty)
            return;

        openGrid = null;
        openId = Guid.Empty;
        changes++;
    }

    /// <summary>The opened subassembly and the ones it is in, outermost first.</summary>
    public static List<Subassembly> OpenedPath()
    {
        var opened = Opened;
        if (opened == null)
            return new List<Subassembly>();

        var chain = Subassemblies.Chain(openGrid, opened);
        chain.Reverse();
        return chain;
    }

    /// <summary>The block is in the opened subassembly of its grid, or none is open there.</summary>
    public static bool IsInside(MySlimBlock block) => Subassemblies.IsIn(block, OpenIn(block?.CubeGrid));

    /// <summary>
    /// The subassembly the block acts as part of: in the opened subassembly, the outermost one in it that holds the
    /// block; elsewhere the outermost one. Null when the block acts on its own.
    /// </summary>
    public static Subassembly UnitOf(MySlimBlock block) => Subassemblies.UnitOf(block, OpenIn(block?.CubeGrid));

    /// <summary>The block, or all blocks of the subassembly it acts as part of.</summary>
    public static List<MySlimBlock> Pick(MySlimBlock block) => Expand(new[] { block });

    /// <summary>The blocks, with every other block of the subassemblies they act as part of (<see cref="UnitOf"/>).</summary>
    public static List<MySlimBlock> Expand(IEnumerable<MySlimBlock> blocks)
    {
        var result = new HashSet<MySlimBlock>();
        var done = new HashSet<Subassembly>();
        foreach (var block in blocks)
        {
            if (!result.Add(block))
                continue;

            var unit = UnitOf(block);
            if (unit != null && done.Add(unit))
                result.UnionWith(Subassemblies.Blocks(block.CubeGrid, unit));
        }

        return result.ToList();
    }

    /// <summary>The subassemblies of the grid that act as single blocks there and all of whose blocks are selected.</summary>
    public static List<Subassembly> WholeIn(Selection selection, MyCubeGrid grid)
    {
        var result = new List<Subassembly>();
        var seen = new HashSet<Subassembly>();
        foreach (var block in selection.Blocks)
        {
            if (block.CubeGrid != grid)
                continue;

            var unit = UnitOf(block);
            if (unit != null && seen.Add(unit) && Subassemblies.Blocks(grid, unit).All(selection.Contains))
                result.Add(unit);
        }

        return result;
    }

    /// <summary>A block placed on the grid (or copied there) joins the grid's opened subassembly, if it isn't in a subassembly already.</summary>
    internal static void Added(MyCubeGrid grid, MySlimBlock block)
    {
        var open = OpenIn(grid);
        if (open != Guid.Empty && !grid.IsBlockTrasferInProgress && Subassemblies.Find(block) == null)
            Subassemblies.Join(grid, open, new[] { block.Min }, Array.Empty<Guid>());
    }

    /// <summary>
    /// Pasted blocks that landed on the opened subassembly's grid join it: those on their own become its blocks, and
    /// the pasted subassemblies go into it.
    /// </summary>
    public static void JoinPasted(IEnumerable<MySlimBlock> pasted)
    {
        var grid = OpenedGrid;
        if (grid == null)
            return;

        var mins = new List<Vector3I>();
        var outermost = new HashSet<Guid>();
        foreach (var block in pasted)
        {
            if (block.CubeGrid != grid)
                continue;

            var subassembly = Subassemblies.Find(block);
            if (subassembly == null)
                mins.Add(block.Min);
            else if (!IsInside(block))
                outermost.Add(Subassemblies.Chain(grid, subassembly).Last().Id);
        }

        Subassemblies.Join(grid, openId, mins, outermost);
    }
}
