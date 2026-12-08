using System;
using ClientPlugin.UI;
using Sandbox.Definitions;
using Sandbox.Game.Entities;
using VRage.Input;
using VRage.Utils;
using VRageMath;

namespace ClientPlugin.Editor;

/// <summary>
/// Ctrl + wheel steps through the variants of the block in hand, and shows the whole variant group as a grid of icons
/// above the active toolbar slot, with the block in hand highlighted. A variant can be clicked to take it. Shown from
/// the first wheel step until a few seconds after the last one (kept open while the cursor is over it), and hidden as
/// soon as Ctrl is released.
/// </summary>
public sealed class VariantPane
{
    private const int Milliseconds = 2500;

    private readonly Ui ui;
    private readonly ToolbarStrip toolbar;
    private int until;

    public VariantPane(Ui ui, ToolbarStrip toolbar)
    {
        this.ui = ui;
        this.toolbar = toolbar;
    }

    /// <summary>Ctrl + wheel with a block in hand, wherever the cursor is. True if it took the wheel.</summary>
    public bool HandleWheel(IMyInput input, float wheel)
    {
        if (wheel == 0 || !input.IsAnyCtrlKeyPressed() || MyCubeBuilder.Static?.IsActivated != true)
            return false;

        BuilderBlocks.CycleVariant(wheel > 0 ? -1 : 1);
        until = Now + Milliseconds;
        return true;
    }

    /// <summary>The pane, if shown, with its bottom at <paramref name="bottom"/>.</summary>
    /// <param name="current">The block in hand.</param>
    public void Draw(MyCubeBlockDefinition current, float bottom)
    {
        if (!MyInput.Static.IsAnyCtrlKeyPressed())
            until = 0;

        if (current == null || Now >= until)
            return;

        var variants = BuilderBlocks.GetVariants();
        var index = variants.IndexOf(current);
        if (variants.Count < 2 || index < 0)
            return;

        // Grows sideways up to 5 tiles, then adds rows. Very large groups show a window of rows around the block in hand.
        const int maxColumns = 5;
        const int maxRows = 8;
        var columns = Math.Min(variants.Count, maxColumns);
        var totalRows = (variants.Count + columns - 1) / columns;
        var rows = Math.Min(totalRows, maxRows);
        var firstRow = MathHelper.Clamp(index / columns - rows / 2, 0, totalRows - rows);

        var padding = ui.Px(6);
        var gap = ui.Px(4);
        var tile = ui.Px(56);
        var width = 2 * padding + columns * tile + (columns - 1) * gap;
        var height = 2 * padding + rows * tile + (rows - 1) * gap;
        var centerX = toolbar.ActiveSlotRect?.Center.X ?? toolbar.Area.Center.X;
        var x = MathHelper.Clamp(centerX - width / 2, ui.Screen.X + padding, ui.Screen.Right - width - padding);
        var pane = new RectangleF(x, bottom - height, width, height);

        ui.Panel(pane);
        if (ui.IsHovered(pane))
            until = Math.Max(until, Now + Milliseconds);

        for (var row = 0; row < rows; row++)
        {
            for (var column = 0; column < columns; column++)
            {
                var i = (firstRow + row) * columns + column;
                if (i >= variants.Count)
                    break;

                var variant = variants[i];
                var rect = new RectangleF(pane.X + padding + column * (tile + gap), pane.Y + padding + row * (tile + gap), tile, tile);
                var icon = MyStringId.GetOrCompute(variant.Id.ToString());
                if (ui.IconButton(rect, icon, i == index, variant.DisplayNameText) && i != index)
                    BuilderBlocks.SetVariant(variant);
            }
        }

        // More variants above or below the visible rows
        if (firstRow > 0)
            ui.Label(new Vector2(pane.Right - padding, pane.Y), "...", Theme.TextDim, MyGuiDrawAlignEnum.HORISONTAL_RIGHT_AND_VERTICAL_BOTTOM);
        if (firstRow + rows < totalRows)
            ui.Label(new Vector2(pane.Right - padding, pane.Bottom), "...", Theme.TextDim, MyGuiDrawAlignEnum.HORISONTAL_RIGHT_AND_VERTICAL_TOP);
    }

    private static int Now => Sandbox.MySandboxGame.TotalGamePlayTimeInMilliseconds;
}
