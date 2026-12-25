using System;
using System.Collections.Generic;
using ClientPlugin.Editor.ShipCores;
using ClientPlugin.UI;
using HarmonyLib;
using Sandbox.Definitions;
using Sandbox.Game;
using Sandbox.Game.GUI;
using Sandbox.Game.Gui;
using Sandbox.Game.Screens.Helpers;
using Sandbox.Graphics.GUI;
using Sandbox.ModAPI;
using VRage.Audio;
using VRage.Game;
using VRage.Game.ObjectBuilders.Definitions;
using VRage.Input;
using VRage.Utils;
using VRageMath;

namespace ClientPlugin.Editor;

/// <summary>
/// The character's own toolbar, drawn by the game's own toolbar control with the HUD's toolbar style, at the
/// HUD's position. The control is only used for drawing: clicks, drops and keys are handled here, so a click can
/// never equip a tool while the editor is open. Only block items can be used, the others are shown disabled. With
/// the Ship Core Framework, block slots show what one more of their block does to the core limits (<see cref="BlockMarks"/>).
/// </summary>
public sealed class ToolbarStrip
{
    private static readonly MyStringId[] SlotControls =
    {
        MyControlsSpace.SLOT1, MyControlsSpace.SLOT2, MyControlsSpace.SLOT3, MyControlsSpace.SLOT4, MyControlsSpace.SLOT5,
        MyControlsSpace.SLOT6, MyControlsSpace.SLOT7, MyControlsSpace.SLOT8, MyControlsSpace.SLOT9, MyControlsSpace.SLOT0,
    };

    private static readonly MyStringId[] PageControls =
    {
        MyControlsSpace.PAGE1, MyControlsSpace.PAGE2, MyControlsSpace.PAGE3, MyControlsSpace.PAGE4, MyControlsSpace.PAGE5,
        MyControlsSpace.PAGE6, MyControlsSpace.PAGE7, MyControlsSpace.PAGE8, MyControlsSpace.PAGE9, MyControlsSpace.PAGE0,
    };

    // The grid's hover index has a private setter, it is normally set by the grid's own input handling
    private static readonly Action<MyGuiControlGrid, int> SetMouseOverIndex =
        AccessTools.MethodDelegate<Action<MyGuiControlGrid, int>>(AccessTools.PropertySetter(typeof(MyGuiControlGrid), nameof(MyGuiControlGrid.MouseOverIndex)));

    /// <summary>Exposes the page labels, which the base class keeps protected.</summary>
    private sealed class ToolbarControl : MyGuiControlToolbar
    {
        public ToolbarControl(MyObjectBuilder_ToolbarControlVisualStyle style)
            : base(style, blockPlayerUseForShownToolbar: false)
        {
        }

        public List<MyGuiControlLabel> PageLabels => m_pageLabelList;
    }

    private readonly Action<string> notify;
    private readonly List<RectangleF> slotRects = new List<RectangleF>();

    private ToolbarControl control;
    private bool toolbarControlWasShown;

    public ToolbarStrip(Action<string> notify)
    {
        this.notify = notify;
    }

    private static MyToolbar Toolbar => MyToolbarComponent.CurrentToolbar;

    /// <summary>Screen area of the slots and page buttons in the last frame.</summary>
    public RectangleF Area { get; private set; }

    /// <summary>Screen rectangle of the highlighted slot in the last frame, if any.</summary>
    public RectangleF? ActiveSlotRect { get; private set; }

    public void Open()
    {
        var style = MyHud.HudDefinition?.Toolbar;
        if (style == null)
            return;

        // Creating the control marks the toolbar control as shown, which changes how the game handles toolbar keys
        toolbarControlWasShown = MyToolbarComponent.IsToolbarControlShown;
        control = new ToolbarControl(style)
        {
            Position = style.CenterPosition,
            OriginAlign = style.OriginAlign,
            IsActiveControl = false,
        };
        MyToolbarComponent.IsToolbarControlShown = toolbarControlWasShown;
    }

    public void Close()
    {
        control?.OnRemoving();
        control = null;
        MyToolbarComponent.IsToolbarControlShown = toolbarControlWasShown;
    }

    /// <summary>Slot and page keys. Call from the screen's input handling while the keyboard is not captured.</summary>
    public void HandleKeys(IMyInput input)
    {
        var toolbar = Toolbar;
        if (toolbar == null)
            return;

        // The next and previous page controls (. and , by default). The game only handles them while the game
        // screen or its G menu has focus, never over the editor, so they are always handled here.
        if (input.IsNewGameControlPressed(MyControlsSpace.TOOLBAR_UP))
        {
            CyclePage(toolbar, 1);
            return;
        }

        if (input.IsNewGameControlPressed(MyControlsSpace.TOOLBAR_DOWN))
        {
            CyclePage(toolbar, -1);
            return;
        }

        // The game switches pages itself while its toolbar control counts as shown (the HUD's control normally
        // keeps that set), regardless of which screen has focus. Only do it here when the game doesn't.
        if (!MyToolbarComponent.IsToolbarControlShown)
        {
            for (var i = 0; i < SlotControls.Length; i++)
            {
                if (i < toolbar.PageCount && input.IsNewGameControlPressed(PageControls[i]))
                {
                    SwitchToPage(toolbar, i);
                    return;
                }
            }
        }
        else if (IsPageKey(input, toolbar))
        {
            return;
        }

        // Ctrl + number is a page switch, never a slot
        if (input.IsAnyCtrlKeyPressed())
            return;

        for (var i = 0; i < SlotControls.Length; i++)
        {
            if (input.IsNewGameControlPressed(SlotControls[i]))
            {
                ActivateSlot(toolbar, i);
                return;
            }
        }
    }

    private static bool IsPageKey(IMyInput input, MyToolbar toolbar)
    {
        for (var i = 0; i < PageControls.Length && i < toolbar.PageCount; i++)
        {
            if (input.IsNewGameControlPressed(PageControls[i]))
                return true;
        }

        return false;
    }

    /// <param name="ui">Editor UI, for hit testing, tooltips and drops.</param>
    /// <param name="isActive">Whether a slot's block is the block in hand, including its other size and variants.</param>
    public void Draw(Ui ui, Func<MyCubeBlockDefinition, bool> isActive)
    {
        var toolbar = Toolbar;
        if (control == null || toolbar == null)
            return;

        if (control.ShownToolbar != toolbar)
            control.ShowToolbar(toolbar);

        var grid = control.ToolbarGrid;
        var columns = grid.ColumnsCount;

        slotRects.Clear();
        var area = default(RectangleF);
        for (var i = 0; i < columns; i++)
        {
            var rect = ToPixels(grid.GetDrawPositionTopLeft(i, 0), grid.ItemSize);
            slotRects.Add(rect);
            area = i == 0 ? rect : Union(area, rect);
        }

        var pageRects = new List<RectangleF>();
        foreach (var label in control.PageLabels)
        {
            var rect = ToPixels(label.GetPositionAbsoluteTopLeft(), label.Size);
            pageRects.Add(rect);
            area = Union(area, rect);
        }

        Area = area;
        ui.Block(area);

        // Highlight the slot of the block in hand ourselves: picks from the palette and variant changes don't
        // go through the toolbar's own selection
        int? active = null;
        var hovered = -1;
        ActiveSlotRect = null;
        for (var i = 0; i < columns; i++)
        {
            var item = i < toolbar.SlotCount ? toolbar.GetSlotItem(i) : null;
            var gridItem = grid.GetItemAt(i);
            if (gridItem != null && i < toolbar.SlotCount)
                gridItem.Enabled = item == null || item is MyToolbarItemCubeBlock;

            if (active == null && item is MyToolbarItemCubeBlock && (item as MyToolbarItemDefinition)?.Definition is MyCubeBlockDefinition block && isActive(block))
            {
                active = i;
                ActiveSlotRect = slotRects[i];
            }

            if (ui.IsHovered(slotRects[i]))
            {
                hovered = i;
                ui.Hint(i < toolbar.SlotCount ? Describe(item, i) : (Tooltip)"Put the block away (0)");
            }
        }

        grid.SelectedIndex = active;
        SetMouseOverIndex(grid, hovered);

        control.Update();
        var marks = new MarkKind[columns];
        for (var i = 0; i < columns && i < toolbar.SlotCount; i++)
        {
            marks[i] = BlockOf(toolbar.GetSlotItem(i)) is { } block ? BlockMarks.Of(block).Kind : MarkKind.None;
            if (grid.GetItemAt(i) is { } gridItem)
                gridItem.IconColorMask = BlockMarks.IconMask(marks[i]);
        }

        control.Draw(1f, 1f);
        for (var i = 0; i < columns; i++)
            BlockMarks.Draw(ui, slotRects[i], marks[i]);

        HandleMouse(ui, toolbar, hovered, pageRects);
    }

    private void HandleMouse(Ui ui, MyToolbar toolbar, int hovered, List<RectangleF> pageRects)
    {
        // Dropping a block from the palette, or one picked up with the eyedropper, puts it into the slot
        for (var i = 0; i < toolbar.SlotCount && i < slotRects.Count; i++)
        {
            // Blocks, and like in the G menu, tools, consumables and emotes too
            var drop = ui.TakeDrop(slotRects[i]);
            if (((drop as BlockEyedropper.Pick)?.Definition ?? drop as MyDefinitionBase) is { } dropped)
            {
                var builder = MyToolbarItemFactory.ObjectBuilderFromDefinition(dropped);
                var newItem = builder != null ? MyToolbarItemFactory.CreateToolbarItem(builder) : null;
                if (newItem != null)
                    toolbar.SetItemAtSlot(i, newItem);
            }
        }

        if (!MyInput.Static.IsNewLeftMousePressed() || ui.IsDragging)
            return;

        if (hovered >= 0)
        {
            // The column after the slots is the 0 slot
            ActivateSlot(toolbar, hovered < toolbar.SlotCount ? hovered : SlotControls.Length - 1);
            return;
        }

        for (var page = 0; page < pageRects.Count; page++)
        {
            if (ui.IsHovered(pageRects[page]))
            {
                SwitchToPage(toolbar, page);
                return;
            }
        }
    }

    private static MyCubeBlockDefinition BlockOf(MyToolbarItem item) => item is MyToolbarItemCubeBlock ? (item as MyToolbarItemDefinition)?.Definition as MyCubeBlockDefinition : null;

    private static Tooltip Describe(MyToolbarItem item, int slot)
    {
        if (item == null)
            return $"Empty slot {slot + 1}";

        var name = (item as MyToolbarItemDefinition)?.Definition?.DisplayNameText ?? item.DisplayName?.ToString();
        return item is MyToolbarItemCubeBlock ? BlockMarks.Of(BlockOf(item)).Tooltip(name) : $"{name} (not usable in Drydock)";
    }

    private static RectangleF Union(RectangleF a, RectangleF b)
    {
        var left = Math.Min(a.X, b.X);
        var top = Math.Min(a.Y, b.Y);
        return new RectangleF(left, top, Math.Max(a.Right, b.Right) - left, Math.Max(a.Bottom, b.Bottom) - top);
    }

    private static RectangleF ToPixels(Vector2 normalizedTopLeft, Vector2 normalizedSize)
    {
        return new RectangleF(MyScreenSpace.NormalizedToPixels(normalizedTopLeft), MyScreenSpace.NormalizedSizeToPixels(normalizedSize));
    }

    private static void SwitchToPage(MyToolbar toolbar, int page)
    {
        if (page < 0 || page >= toolbar.PageCount || page == toolbar.CurrentPage)
            return;

        MyGuiAudio.PlaySound(MyGuiSounds.HudClick);
        toolbar.SwitchToPage(page);
    }

    /// <summary>The page after or before the current one, wrapping around at the ends like the game does.</summary>
    private static void CyclePage(MyToolbar toolbar, int step)
    {
        if (toolbar.PageCount > 0)
            SwitchToPage(toolbar, MyMath.Mod(toolbar.CurrentPage + step, toolbar.PageCount));
    }

    /// <summary>Slot index 9 is the 0 key: put the block away, like the game does.</summary>
    private void ActivateSlot(MyToolbar toolbar, int slot)
    {
        var item = slot < toolbar.SlotCount ? toolbar.GetSlotItem(slot) : null;

        if (item == null)
        {
            BlockInHand.PutAway();
            return;
        }

        if (item is not MyToolbarItemCubeBlock)
        {
            notify?.Invoke("Only blocks can be used in Drydock");
            return;
        }

        // The game's own activation: picking the slot of the block already in hand switches its grid size
        toolbar.ActivateItemAtSlot(slot);
    }
}
