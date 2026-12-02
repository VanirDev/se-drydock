using System;
using ClientPlugin.UI;
using Sandbox.Definitions;
using Sandbox.Game;
using Sandbox.Game.Entities;
using Sandbox.Game.GUI;
using Sandbox.Game.Screens.Helpers;
using VRage.Audio;
using VRage.Game;
using VRage.Input;
using VRage.Utils;
using VRageMath;

namespace ClientPlugin.Editor;

/// <summary>
/// The character's own toolbar (the one the game shows at the bottom of the HUD), drawn at the same place in the
/// editor. Slots can be clicked or picked with the game's slot keys (1-9, 0), pages switched with the page keys
/// (Ctrl + 1-9), and blocks dragged onto slots from the palette. Only block items can be used in the editor.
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

    private readonly Action<string> notify;

    public ToolbarStrip(Action<string> notify)
    {
        this.notify = notify;
    }

    private static MyToolbar Toolbar => MyToolbarComponent.CurrentToolbar;

    /// <summary>Screen area the strip took in the last frame.</summary>
    public RectangleF Area { get; private set; }

    /// <summary>Slot and page keys. Call from the screen's input handling while the keyboard is not captured.</summary>
    public void HandleKeys(IMyInput input)
    {
        var toolbar = Toolbar;
        if (toolbar == null)
            return;

        for (var i = 0; i < SlotControls.Length; i++)
        {
            if (i < toolbar.PageCount && input.IsNewGameControlPressed(PageControls[i]))
            {
                SwitchToPage(toolbar, i);
                return;
            }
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

    public void Draw(Ui ui, float bottom, MyCubeBlockDefinition placing)
    {
        var toolbar = Toolbar;
        if (toolbar == null)
            return;

        var slot = ui.Px(56);
        var gap = ui.Px(4);
        var padding = ui.Px(6);
        var pagerWidth = ui.Px(64);
        var slotsWidth = toolbar.SlotCount * slot + (toolbar.SlotCount - 1) * gap;
        var width = pagerWidth + gap + slotsWidth + 2 * padding;
        var height = slot + 2 * padding;

        var area = new RectangleF(ui.Screen.Center.X - width / 2, bottom - height, width, height);
        Area = area;
        ui.Panel(area);

        DrawPager(ui, toolbar, new RectangleF(area.X + padding, area.Y + padding, pagerWidth, slot));

        var x = area.X + padding + pagerWidth + gap;
        for (var i = 0; i < toolbar.SlotCount; i++)
        {
            DrawSlot(ui, toolbar, i, new RectangleF(x, area.Y + padding, slot, slot), placing);
            x += slot + gap;
        }
    }

    private static void DrawPager(Ui ui, MyToolbar toolbar, RectangleF rect)
    {
        var half = rect.Height / 2 - ui.Px(1);
        var buttonWidth = ui.Px(22);

        if (ui.Button(new RectangleF(rect.X, rect.Y, buttonWidth, half), "-", hint: "Previous toolbar page"))
            SwitchToPage(toolbar, (toolbar.CurrentPage + toolbar.PageCount - 1) % toolbar.PageCount);
        if (ui.Button(new RectangleF(rect.X, rect.Bottom - half, buttonWidth, half), "+", hint: "Next toolbar page"))
            SwitchToPage(toolbar, (toolbar.CurrentPage + 1) % toolbar.PageCount);

        var labelCenter = new Vector2(rect.X + buttonWidth + (rect.Width - buttonWidth) / 2, rect.Center.Y);
        ui.Label(labelCenter, $"{toolbar.CurrentPage + 1}", Theme.TextBright, MyGuiDrawAlignEnum.HORISONTAL_CENTER_AND_VERTICAL_CENTER);
    }

    private void DrawSlot(Ui ui, MyToolbar toolbar, int slot, RectangleF rect, MyCubeBlockDefinition placing)
    {
        var item = toolbar.GetSlotItem(slot);
        var definition = (item as MyToolbarItemDefinition)?.Definition;
        var isBlock = item is MyToolbarItemCubeBlock;
        var hint = item == null ? $"Empty slot {slot + 1}" : definition?.DisplayNameText ?? item.DisplayName?.ToString();
        if (item != null && !isBlock)
            hint += " (not usable in Shipyard)";

        var icon = definition != null ? MyStringId.GetOrCompute(definition.Id.ToString()) : MyStringId.NullOrEmpty;
        // Also highlight while the slot's block is in hand in the other grid size or as another variant
        var selected = isBlock && placing != null && definition is MyCubeBlockDefinition slotBlock && SameFamily(slotBlock, placing);

        if (ui.IconButton(rect, icon, selected, hint, enabled: item == null || isBlock, empty: item == null))
            ActivateSlot(toolbar, slot);

        ui.Label(new Vector2(rect.X + ui.Px(4), rect.Y + ui.Px(2)), ((slot + 1) % 10).ToString(), Theme.TextDim);

        // Dropping a block from the palette puts it into this slot
        if (ui.TakeDrop(rect) is MyCubeBlockDefinition dropped)
        {
            var builder = MyToolbarItemFactory.ObjectBuilderFromDefinition(dropped);
            var newItem = builder != null ? MyToolbarItemFactory.CreateToolbarItem(builder) : null;
            if (newItem != null)
                toolbar.SetItemAtSlot(slot, newItem);
        }
    }

    private static bool SameFamily(MyCubeBlockDefinition a, MyCubeBlockDefinition b)
    {
        if (a == b)
            return true;
        if (!string.IsNullOrEmpty(a.BlockPairName) && a.BlockPairName == b.BlockPairName)
            return true;
        return a.BlockVariantsGroup != null && a.BlockVariantsGroup == b.BlockVariantsGroup;
    }

    private static void SwitchToPage(MyToolbar toolbar, int page)
    {
        if (page < 0 || page >= toolbar.PageCount || page == toolbar.CurrentPage)
            return;

        MyGuiAudio.PlaySound(MyGuiSounds.HudClick);
        toolbar.SwitchToPage(page);
    }

    /// <summary>Slot 9 is the 0 key: put the block away, like the game does.</summary>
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
            notify?.Invoke("Only blocks can be used in Shipyard");
            return;
        }

        // The game's own activation: picking the slot of the block already in hand switches its grid size
        toolbar.ActivateItemAtSlot(slot);
    }
}
