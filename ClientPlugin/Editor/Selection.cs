using System.Collections.Generic;
using System.Linq;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Cube;
using VRage.Input;
using VRageMath;

namespace ClientPlugin.Editor;

/// <summary>How picked blocks change the selection.</summary>
public enum SelectionMode
{
    /// <summary>They become the selection.</summary>
    Set,

    /// <summary>They are added (Shift).</summary>
    Add,

    /// <summary>They are taken out if they are all selected, otherwise added (Ctrl on a click).</summary>
    Toggle,

    /// <summary>They are taken out (Ctrl on a box).</summary>
    Remove,
}

/// <summary>
/// The selected blocks. A grid "selected as a whole" is simply a grid all of whose blocks are selected
/// (<see cref="ContainsGrid"/>). Blocks that were removed from their grid, or whose grid was closed or split off into
/// a new grid, drop out of the selection on the next <see cref="Prune"/>.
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

    /// <summary>
    /// The selection was changed by Clear, Set, Add, Remove, Toggle or Apply: the blocks before and after. Not raised
    /// when nothing changed, nor for blocks that drop out by themselves (<see cref="Prune"/>).
    /// </summary>
    public event System.Action<IReadOnlyCollection<MySlimBlock>, IReadOnlyCollection<MySlimBlock>> Changed;

    public bool Contains(MySlimBlock block) => block != null && blocks.Contains(block);

    public void Clear() => Change(() => blocks.Clear());

    public void Set(IEnumerable<MySlimBlock> selected) => Change(() =>
    {
        blocks.Clear();
        AddAlive(selected);
    });

    public void Add(IEnumerable<MySlimBlock> selected) => Change(() => AddAlive(selected));

    public void Remove(IEnumerable<MySlimBlock> deselected) => Change(() =>
    {
        foreach (var block in deselected)
            blocks.Remove(block);
    });

    public void Toggle(MySlimBlock block) => Change(() =>
    {
        if (!blocks.Remove(block) && IsAlive(block))
            blocks.Add(block);
    });

    private void AddAlive(IEnumerable<MySlimBlock> selected)
    {
        foreach (var block in selected)
        {
            if (IsAlive(block))
                blocks.Add(block);
        }
    }

    /// <summary>Makes a change, and tells <see cref="Changed"/> what it changed.</summary>
    private void Change(System.Action change)
    {
        var before = Changed != null ? new HashSet<MySlimBlock>(blocks) : null;
        change();
        Version++;
        if (before != null && !before.SetEquals(blocks))
            Changed?.Invoke(before, blocks.ToList());
    }

    /// <summary>The mode Shift and Ctrl pick: Shift adds, Ctrl toggles a click or takes a box out (<paramref name="ctrl"/>).</summary>
    public static SelectionMode ModeFromKeys(IMyInput input, SelectionMode ctrl = SelectionMode.Toggle) =>
        input.IsAnyCtrlKeyPressed() ? ctrl : input.IsAnyShiftKeyPressed() ? SelectionMode.Add : SelectionMode.Set;

    /// <summary>Changes the selection by the picked blocks.</summary>
    public void Apply(ICollection<MySlimBlock> picked, SelectionMode mode)
    {
        switch (mode)
        {
            case SelectionMode.Add:
                Add(picked);
                break;
            case SelectionMode.Remove:
                Remove(picked);
                break;
            case SelectionMode.Toggle when picked.Count > 0 && picked.All(Contains):
                Remove(picked);
                break;
            case SelectionMode.Toggle:
                Add(picked);
                break;
            default:
                Set(picked);
                break;
        }
    }

    private int countsVersion = -1;
    private readonly Dictionary<MyCubeGrid, int> countsByGrid = new Dictionary<MyCubeGrid, int>();

    // The grids counted, with their GridRevisions then: a block moving to another grid (a split) changes the old one's
    private readonly Dictionary<MyCubeGrid, int> countedRevisions = new Dictionary<MyCubeGrid, int>();

    /// <summary>The grids that have blocks selected, with how many.</summary>
    private Dictionary<MyCubeGrid, int> CountsByGrid()
    {
        if (countsVersion == Version)
            return countsByGrid;

        countsVersion = Version;
        CountByGrid(blocks, countsByGrid);
        countedRevisions.Clear();
        foreach (var grid in countsByGrid.Keys)
            countedRevisions[grid] = GridRevisions.Of(grid);

        return countsByGrid;
    }

    /// <summary>Every block of the grid is selected.</summary>
    public bool ContainsGrid(MyCubeGrid grid) => grid != null && CountsByGrid().TryGetValue(grid, out var count) && count >= grid.BlocksCount;

    /// <summary>The grids every block of which is selected.</summary>
    public List<MyCubeGrid> WholeGrids() => CountsByGrid().Where(pair => pair.Value >= pair.Key.BlocksCount).Select(pair => pair.Key).ToList();

    /// <summary>The selection is whole grids and nothing else.</summary>
    public bool IsWholeGrids => !IsEmpty && CountsByGrid().All(pair => pair.Value >= pair.Key.BlocksCount);

    private SymmetrySplit symmetric = SymmetrySplit.None;
    private int symmetricVersion = -1;
    private string symmetricState;

    /// <summary>
    /// What the selection acts on: its blocks with the rest of their subassemblies (a subassembly is moved, removed
    /// and painted whole), split into leading blocks and their symmetric copies (<see cref="Symmetry.Split"/>).
    /// Worked out again when the selection, a grid's symmetry, the subassemblies or one of the blocks changes.
    /// </summary>
    public SymmetrySplit Symmetric()
    {
        var state = string.Join(";", CountsByGrid().Keys.Select(Symmetry.StateOf)) + ";" + SubassemblyScope.Version;
        if (symmetricVersion == Version && symmetricState == state && symmetric.IsAlive)
            return symmetric;

        symmetricVersion = Version;
        symmetricState = state;
        symmetric = Targets.Of(blocks);
        return symmetric;
    }

    /// <summary>
    /// Drops blocks that are no longer part of a live grid, and marks the selection as changed when selected blocks
    /// moved to another grid (a split).
    /// </summary>
    public void Prune()
    {
        pruned.Clear();
        foreach (var block in blocks)
        {
            if (!IsAlive(block))
                pruned.Add(block);
        }

        if (pruned.Count == 0)
        {
            if (MovedGrid())
                Version++;
            return;
        }

        foreach (var block in pruned)
            blocks.Remove(block);
        pruned.Clear();
        Version++;
    }

    // Looked into only once a counted grid had blocks added or removed, and while the counts are kept
    private bool MovedGrid()
    {
        if (countsVersion != Version)
            return false;

        var changed = false;
        foreach (var pair in countedRevisions)
            changed |= GridRevisions.Of(pair.Key) != pair.Value;
        if (!changed)
            return false;

        foreach (var grid in countedRevisions.Keys.ToList())
            countedRevisions[grid] = GridRevisions.Of(grid);

        var counts = new Dictionary<MyCubeGrid, int>();
        CountByGrid(blocks, counts);
        return counts.Count != countsByGrid.Count || counts.Any(pair => !countsByGrid.TryGetValue(pair.Key, out var count) || count != pair.Value);
    }

    /// <summary>How many of the blocks are on each grid, into <paramref name="counts"/>.</summary>
    private static void CountByGrid(IEnumerable<MySlimBlock> blocks, Dictionary<MyCubeGrid, int> counts)
    {
        counts.Clear();
        foreach (var block in blocks)
        {
            counts.TryGetValue(block.CubeGrid, out var count);
            counts[block.CubeGrid] = count + 1;
        }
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
                if (boundsGrid == null)
                {
                    boundsGrid = block.CubeGrid;
                }
                else if (block.CubeGrid != boundsGrid)
                {
                    boundsGrid = null;
                    break;
                }
            }

            if (boundsGrid != null)
                bounds = CellBox.Of(blocks);
        }

        grid = boundsGrid;
        box = bounds;
        return grid != null && !grid.MarkedForClose;
    }

    /// <summary>The selected blocks with the rest of their subassemblies (which go along), per grid.</summary>
    public Dictionary<MyCubeGrid, List<MySlimBlock>> ByGridWithSubassemblies() =>
        SubassemblyScope.Expand(blocks).GroupBy(block => block.CubeGrid).ToDictionary(group => group.Key, group => group.ToList());

    private static bool IsAlive(MySlimBlock block)
    {
        var grid = block?.CubeGrid;
        return grid != null && !grid.MarkedForClose && !grid.Closed && grid.GetCubeBlock(block.Position) == block;
    }
}
