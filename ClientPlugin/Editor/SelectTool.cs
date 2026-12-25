using System;
using System.Collections.Generic;
using System.Linq;
using ClientPlugin.UI;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Cube;
using Sandbox.Game.World;
using VRage.Input;
using VRageMath;

namespace ClientPlugin.Editor;

/// <summary>
/// Selecting blocks with the left mouse button while nothing is in hand, the way CAD tools do:
/// <list type="bullet">
/// <item>Click a block to select it, Shift + click adds, Ctrl + click toggles, a click on nothing clears. A block of
/// another grid than the one being edited selects its whole grid first (<see cref="PicksWholeGrid"/>).</item>
/// <item>A subassembly is picked whole. Double click one to open it (<see cref="SubassemblyScope.Open"/>): then its
/// blocks are picked one by one. A click outside it closes it, one level at a time until the block is inside, and
/// Esc closes one level.</item>
/// <item>Drag a box: left to right selects blocks entirely inside it (window), right to left also selects blocks it
/// touches (crossing). Shift adds to the selection, Ctrl removes from it. Blocks behind others are included, the ones
/// the Overlays menu fades or hides are not (<see cref="NonFunctionalFilter"/>).</item>
/// </list>
/// </summary>
public sealed class SelectTool
{
    private const float DragThreshold = 5f;

    private readonly Selection selection;
    private readonly EditFocus focus;
    private readonly NonFunctionalFilter filter;
    private readonly List<Vector2> projected = new List<Vector2>(8);

    private bool pressed;
    private Vector2 pressAt;
    private Vector2 cursor;
    private MySlimBlock pressedBlock;

    // On the subassembly a click picked
    private readonly DoubleClick doubleClick = new DoubleClick();

    public SelectTool(Selection selection, EditFocus focus, NonFunctionalFilter filter)
    {
        this.selection = selection;
        this.focus = focus;
        this.filter = filter;
    }

    /// <summary>The left button is down after a press in the world.</summary>
    public bool IsActive => pressed;

    public bool IsBoxing { get; private set; }

    /// <summary>Right to left: blocks touching the box are selected too.</summary>
    public bool IsCrossing => cursor.X < pressAt.X;

    public RectangleF Box
    {
        get
        {
            var min = Vector2.Min(pressAt, cursor);
            var max = Vector2.Max(pressAt, cursor);
            return new RectangleF(min.X, min.Y, max.X - min.X, max.Y - min.Y);
        }
    }

    /// <summary>The box of a box selection: blue for a window (left to right), green for crossing (right to left).</summary>
    public void Draw(Ui ui)
    {
        if (!IsBoxing)
            return;

        var color = IsCrossing ? new Color(90, 210, 120) : Theme.Accent;
        ui.Fill(Box, color * 0.15f);
        ui.Outline(Box, color);
    }

    public void Cancel()
    {
        pressed = false;
        IsBoxing = false;
        pressedBlock = null;
    }

    /// <summary>Cancels a click or box being made. False if none was.</summary>
    public bool TryCancel()
    {
        if (!IsActive)
            return false;

        Cancel();
        return true;
    }

    /// <summary>Starts a click or box on a left press over the world.</summary>
    public void Press(Vector2 cursorPixels, MySlimBlock blockUnderCursor)
    {
        pressed = true;
        IsBoxing = false;
        pressAt = cursor = cursorPixels;
        pressedBlock = blockUnderCursor;
    }

    /// <summary>Follows the cursor while the button is held and applies the click or box on release.</summary>
    public void Update(IMyInput input, Vector2 cursorPixels, Func<IEnumerable<MyCubeGrid>> boxGrids)
    {
        if (!pressed)
            return;

        cursor = cursorPixels;
        if (!IsBoxing && Vector2.Distance(pressAt, cursor) > DragThreshold)
            IsBoxing = true;

        if (input.IsLeftMousePressed())
            return;

        if (IsBoxing)
            ApplyBox(boxGrids(), Selection.ModeFromKeys(input, SelectionMode.Remove));
        else
            ApplyClick(pressedBlock, Selection.ModeFromKeys(input));

        Cancel();
    }

    /// <summary>
    /// A click on this block picks its whole grid: a grid that isn't being edited is selected as a whole first, unless
    /// it is already, then its blocks are picked one by one.
    /// </summary>
    public bool PicksWholeGrid(MySlimBlock block) => block != null && !focus.Contains(block.CubeGrid) && !selection.ContainsGrid(block.CubeGrid);

    private void ApplyClick(MySlimBlock block, SelectionMode mode)
    {
        if (block == null)
        {
            doubleClick.Click(null);
            if (mode == SelectionMode.Set)
                selection.Clear();
            return;
        }

        if (PicksWholeGrid(block))
        {
            selection.Apply(block.CubeGrid.GetBlocks().ToList(), mode);
            return;
        }

        while (IsOutsideOpened(block))
            SubassemblyScope.CloseOne();

        var unit = SubassemblyScope.UnitOf(block);
        if (doubleClick.Click(unit?.Id) && unit != null && mode == SelectionMode.Set)
        {
            SubassemblyScope.Open(block.CubeGrid, unit);
            selection.Set(SubassemblyScope.Pick(block));
            return;
        }

        selection.Apply(SubassemblyScope.Pick(block), mode);
    }

    private static bool IsOutsideOpened(MySlimBlock block) =>
        SubassemblyScope.OpenedGrid is { } grid && (block.CubeGrid != grid || !SubassemblyScope.IsInside(block));

    private void ApplyBox(IEnumerable<MyCubeGrid> grids, SelectionMode mode)
    {
        var box = Box;
        var crossing = IsCrossing;
        var found = new List<MySlimBlock>();
        foreach (var grid in grids)
        {
            if (grid == null || grid.MarkedForClose)
                continue;

            // In an opened subassembly, a box picks from inside it
            foreach (var block in grid.GetBlocks())
            {
                if (SubassemblyScope.IsInside(block) && !filter.Filters(block) && IsInBox(block, box, crossing))
                    found.Add(block);
            }
        }

        selection.Apply(SubassemblyScope.Expand(found), mode);
    }

    private bool IsInBox(MySlimBlock block, RectangleF box, bool crossing)
    {
        var grid = block.CubeGrid;
        var world = grid.PositionComp.WorldMatrixRef;
        var min = block.Min * grid.GridSize - grid.GridSizeHalfVector;
        var max = block.Max * grid.GridSize + grid.GridSizeHalfVector;

        projected.Clear();
        var allInFront = true;
        for (var i = 0; i < 8; i++)
        {
            var local = new Vector3D((i & 1) == 0 ? min.X : max.X, (i & 2) == 0 ? min.Y : max.Y, (i & 4) == 0 ? min.Z : max.Z);
            if (Screen3D.TryProject(Vector3D.Transform(local, world), out var pixel))
                projected.Add(pixel);
            else
                allInFront = false;
        }

        if (!crossing)
        {
            if (!allInFront)
                return false;

            foreach (var pixel in projected)
            {
                if (!box.Contains(pixel))
                    return false;
            }

            return true;
        }

        // Crossing: the block's outline on screen overlaps the box
        if (projected.Count == 0)
            return false;

        var low = projected[0];
        var high = projected[0];
        foreach (var pixel in projected)
        {
            low = Vector2.Min(low, pixel);
            high = Vector2.Max(high, pixel);
        }

        return low.X <= box.Right && high.X >= box.X && low.Y <= box.Bottom && high.Y >= box.Y;
    }
}
