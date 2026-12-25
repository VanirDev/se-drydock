using System.Collections.Generic;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Cube;

namespace ClientPlugin.Editor;

/// <summary>How the editor shows the blocks with no terminal presence: armour, conveyors, windows and the like.</summary>
public enum NonFunctionalBlocks
{
    Shown,

    /// <summary>Mostly dissolved, so the blocks behind them show through.</summary>
    Faded,

    Hidden,
}

/// <summary>
/// Fades or hides the blocks of the focused grid and its subgrids that have no terminal presence, so the functional
/// blocks among them show. The editor's tools treat them as not there: the mouse picks through them, and selecting and
/// painting leave them out, except where a subassembly they belong to is taken whole. Blocks get their look back when
/// the setting changes, when they leave the focused grids and when the editor closes. The look goes through
/// <see cref="BlockLook"/>, so a move's fade of the same blocks comes and goes without undoing it.
/// </summary>
public sealed class NonFunctionalFilter
{
    private const float FadedDithering = 0.65f;
    private const float HiddenDithering = 1f;

    private readonly EditFocus focus;
    private HashSet<MySlimBlock> filtered = new HashSet<MySlimBlock>();
    private HashSet<MySlimBlock> next = new HashSet<MySlimBlock>();
    private readonly Dictionary<MyCubeGrid, int> counts = new Dictionary<MyCubeGrid, int>();
    private float appliedDithering;
    private long appliedFor;

    public NonFunctionalFilter(EditFocus focus)
    {
        this.focus = focus;
    }

    public static bool IsFunctional(MySlimBlock block) => block.FatBlock is MyTerminalBlock;

    /// <summary>The block is faded or hidden.</summary>
    public bool Filters(MySlimBlock block) => filtered.Contains(block);

    /// <summary>How many blocks of the grid are faded or hidden.</summary>
    public int CountOn(MyCubeGrid grid) => grid != null && counts.TryGetValue(grid, out var count) ? count : 0;

    /// <summary>Once per frame, before the mouse picks.</summary>
    public void Update()
    {
        var mode = Config.Current.NonFunctionalBlocks;
        var grid = focus.Grid;
        if (mode == NonFunctionalBlocks.Shown || grid == null || grid.MarkedForClose)
        {
            Release();
            return;
        }

        var grids = focus.Grids();
        var dithering = mode == NonFunctionalBlocks.Faded ? FadedDithering : HiddenDithering;
        var key = GridRevisions.Fingerprint(grids, GridRevisions.Of);
        if (dithering == appliedDithering && key == appliedFor)
            return;

        next.Clear();
        counts.Clear();
        foreach (var found in grids)
        {
            var count = 0;
            foreach (var block in found.GetBlocks())
            {
                if (IsFunctional(block))
                    continue;

                next.Add(block);
                count++;
                BlockLook.Set(block, SeeThrough.NotFunctional, dithering);
            }

            counts[found] = count;
        }

        foreach (var block in filtered)
        {
            if (!next.Contains(block))
                BlockLook.Clear(block, SeeThrough.NotFunctional);
        }

        (filtered, next) = (next, filtered);
        next.Clear();
        appliedDithering = dithering;
        appliedFor = key;
    }

    /// <summary>Gives every faded or hidden block its look back.</summary>
    public void Release()
    {
        if (filtered.Count == 0 && appliedDithering == 0f)
            return;

        foreach (var block in filtered)
            BlockLook.Clear(block, SeeThrough.NotFunctional);

        filtered.Clear();
        counts.Clear();
        appliedDithering = 0f;
    }
}
