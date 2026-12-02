using System;
using System.Collections.Generic;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Cube;
using Sandbox.Game.World;
using VRage.Input;
using VRageMath;

namespace ClientPlugin.Editor;

/// <summary>
/// Selecting blocks with the left mouse button while nothing is in hand, the way CAD tools do:
/// <list type="bullet">
/// <item>Click a block to select it, Shift + click adds, Ctrl + click toggles, a click on nothing clears.</item>
/// <item>Drag a box: left to right selects blocks entirely inside it (window), right to left also selects blocks it
/// touches (crossing). Shift adds to the selection, Ctrl removes from it. Hidden blocks are included.</item>
/// </list>
/// </summary>
public sealed class SelectTool
{
    private const float DragThreshold = 5f;

    private readonly Selection selection;
    private readonly List<Vector2> projected = new List<Vector2>(8);

    private bool pressed;
    private Vector2 pressAt;
    private Vector2 cursor;
    private MySlimBlock pressedBlock;

    public SelectTool(Selection selection)
    {
        this.selection = selection;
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

    public void Cancel()
    {
        pressed = false;
        IsBoxing = false;
        pressedBlock = null;
    }

    /// <summary>Starts a click or box on a left press over the world.</summary>
    public void Press(Vector2 cursorPixels, MySlimBlock blockUnderCursor)
    {
        pressed = true;
        IsBoxing = false;
        pressAt = cursor = cursorPixels;
        pressedBlock = blockUnderCursor;
    }

    /// <summary>
    /// Follows the cursor while the button is held and applies the click or box on release.
    /// Returns the block that was clicked, if the press ended as a click on a block.
    /// </summary>
    public MySlimBlock Update(IMyInput input, Vector2 cursorPixels, Func<IEnumerable<MyCubeGrid>> boxGrids)
    {
        if (!pressed)
            return null;

        cursor = cursorPixels;
        if (!IsBoxing && Vector2.Distance(pressAt, cursor) > DragThreshold)
            IsBoxing = true;

        if (input.IsLeftMousePressed())
            return null;

        var add = input.IsAnyShiftKeyPressed();
        var subtract = input.IsAnyCtrlKeyPressed();
        var clicked = IsBoxing ? null : pressedBlock;

        if (IsBoxing)
            ApplyBox(boxGrids(), add, subtract);
        else
            ApplyClick(pressedBlock, add, subtract);

        Cancel();
        return clicked;
    }

    private void ApplyClick(MySlimBlock block, bool add, bool toggle)
    {
        if (block == null)
        {
            if (!add && !toggle)
                selection.Clear();
            return;
        }

        if (toggle)
            selection.Toggle(block);
        else if (add)
            selection.Add(new[] { block });
        else
            selection.Set(new[] { block });
    }

    private void ApplyBox(IEnumerable<MyCubeGrid> grids, bool add, bool subtract)
    {
        var box = Box;
        var crossing = IsCrossing;
        var found = new List<MySlimBlock>();
        foreach (var grid in grids)
        {
            if (grid == null || grid.MarkedForClose)
                continue;

            foreach (var block in grid.GetBlocks())
            {
                if (IsInBox(block, box, crossing))
                    found.Add(block);
            }
        }

        if (subtract)
            selection.Remove(found);
        else if (add)
            selection.Add(found);
        else
            selection.Set(found);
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
            if (TryProject(Vector3D.Transform(local, world), out var pixel))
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

    /// <summary>Screen pixel of a world position, the inverse of <c>MyCamera.WorldLineFromScreen</c>.</summary>
    public static bool TryProject(Vector3D world, out Vector2 pixel)
    {
        pixel = default;
        var camera = MySector.MainCamera;
        if (camera == null)
            return false;

        var clip = Vector4D.Transform(new Vector4D(world, 1.0), camera.ViewProjectionMatrix);
        if (clip.W <= 1e-6)
            return false;

        var x = clip.X / clip.W;
        var y = clip.Y / clip.W;
        pixel = new Vector2((float)((x + 1) * 0.5 * camera.Viewport.Width), (float)((1 - y) * 0.5 * camera.Viewport.Height));
        return true;
    }
}
