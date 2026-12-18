using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using ClientPlugin.UI;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Cube;
using VRage.Input;
using VRage.Utils;
using VRageMath;

namespace ClientPlugin.Editor;

/// <summary>
/// The Paint tool's panel, in place of the block palette: the game colour picker's contents (colour slots, hue,
/// saturation, value, hex, skins, apply colour and apply skin), the colours and skins in use on the focused grid and
/// its subgrids, most used first, and painting every block of the focused grid.
/// <para>
/// The picker edits the selected colour slot, or the colour in use picked in the list. Then every block with that
/// colour and skin changes with it while the sliders move, one undo step per drag.
/// </para>
/// </summary>
public sealed class PaintPanel
{
    private const int RefreshFrames = 30;

    // Recolouring many blocks every frame is slow, so a large set follows the slider every few frames
    private const int LargeSet = 1500;
    private const int LargeSetFrames = 4;

    // A colour in use hovered or picked in the list outlines its blocks this long, then the outline fades out
    private const int OutlineHoldMs = 1000;
    private const int OutlineFadeMs = 500;

    private static readonly string[] SliderIds = { "paint.hue", "paint.saturation", "paint.value" };

    private readonly Selection selection;
    private readonly EditFocus focus;
    private readonly NonFunctionalFilter filter;
    private readonly Action<string, Color, int> showMessage;
    private readonly Action dropTransientState;
    private readonly StringBuilder hex = new StringBuilder();

    private List<ColorUse> uses = new List<ColorUse>();
    private MyCubeGrid usesGrid;
    private int usesFrame = int.MinValue / 2;
    private int frame;

    // The colour in use the picker edits, null while it edits the selected slot
    private ColorUse editing;
    private Vector3 editColor;
    private MyStringHash editSkin;

    // A slider is being dragged: the blocks (or the slot) follow it, and the step is recorded when it is let go
    private bool dragging;
    private int lastApplied;

    private ColorUse hovered;

    // The colour in use whose blocks are outlined, and when it was hovered or picked
    private ColorUse outlined;
    private int outlinedAt;

    // A colour taken with Alt + click, marked in the list for a moment
    private ColorUse revealed;
    private int revealedUntil;
    private bool scrollToRevealed;

    private float usesScroll;
    private float skinsScroll;

    public PaintPanel(Selection selection, EditFocus focus, NonFunctionalFilter filter, Action<string, Color, int> showMessage, Action dropTransientState)
    {
        this.selection = selection;
        this.focus = focus;
        this.filter = filter;
        this.showMessage = showMessage;
        this.dropTransientState = dropTransientState;
    }

    /// <summary>The colour the picker shows: the colour in use being edited, or the selected slot's.</summary>
    private Vector3 Current => editing != null ? editColor : ColorPalette.SelectedColor;

    /// <summary>
    /// Alt + click took a block's colour: the picker goes back to the slot, which has it now, and its row in the list
    /// is shown and marked.
    /// </summary>
    public void OnColorTaken(Vector3 color, MyStringHash skin)
    {
        Reset();
        Refresh(force: true);
        revealed = uses.FirstOrDefault(use => use.Is(color, skin));
        revealedUntil = frame + 120;
        scrollToRevealed = revealed != null;
    }

    /// <summary>Lets go of the colour in use being edited, finishing a drag first.</summary>
    public void Reset()
    {
        Finish();
        editing = null;
        hovered = null;
        outlined = null;
    }

    public void Draw(Ui ui, RectangleF area)
    {
        frame++;
        ui.Panel(area);
        if (!ColorPalette.Available)
            return;

        Refresh(force: false);

        var padding = ui.Px(12);
        var x = area.X + padding;
        var width = area.Width - 2 * padding;
        var y = area.Y + padding;
        var rowHeight = ui.Px(28);

        ui.Caption(new Vector2(x, y + rowHeight / 2), "Paint");
        var pickerWidth = ui.ButtonWidth("Game picker (P)");
        if (ui.Button(new RectangleF(x + width - pickerWidth, y, pickerWidth, rowHeight), "Game picker (P)", hint: "Open the game's colour picker"))
            Painter.OpenColorPicker();
        y += rowHeight + ui.Px(10);

        y = DrawSlots(ui, x, y, width);
        y = DrawEditor(ui, x, y, width, rowHeight);
        y = DrawSkins(ui, x, y, width);
        y = DrawPaintAll(ui, x, y, width, rowHeight);
        var controls = new RectangleF(area.X, area.Y, area.Width, y - area.Y);
        DrawUses(ui, x, y, width, area.Bottom - padding, rowHeight);

        // The outline would cover the paint being chosen
        if (ui.IsHovered(controls) || SliderIds.Any(ui.IsSliding))
            outlined = null;

        if (dragging && !SliderIds.Any(ui.IsSliding))
            Finish();
    }

    /// <summary>Outlines the blocks of the colour in use last hovered or picked in the list, fading out after a moment.</summary>
    public void DrawWorld(ScreenLines lines)
    {
        if (outlined == null)
            return;

        var opacity = OutlineOpacity(Now - outlinedAt);
        if (opacity > 0)
            Overlay.DrawFound(lines, outlined.Blocks.Where(SlimBlocks.IsLive).ToList(), opacity);
    }

    private static float OutlineOpacity(int shownMs) =>
        shownMs <= OutlineHoldMs ? 1f : Math.Max(0f, 1f - (float)(shownMs - OutlineHoldMs) / OutlineFadeMs);

    private static int Now => Sandbox.MySandboxGame.TotalGamePlayTimeInMilliseconds;

    private void Outline(ColorUse use)
    {
        outlined = use;
        outlinedAt = Now;
    }

    #region Picker

    private float DrawSlots(Ui ui, float x, float y, float width)
    {
        const int columns = 7;
        var gap = ui.Px(6);
        var size = (width - gap * (columns - 1)) / columns;
        var height = ui.Px(26);
        var count = ColorPalette.SlotCount;
        var selected = ColorPalette.SelectedSlot;
        for (var i = 0; i < count; i++)
        {
            var rect = new RectangleF(x + i % columns * (size + gap), y + i / columns * (height + gap), size, height);
            var isHovered = ui.IsHovered(rect);
            ui.Panel(rect, ColorPalette.ToColor(ColorPalette.Slot(i)));
            if (i == selected)
            {
                ui.Outline(rect, Color.Black, 3);
                ui.Outline(rect, editing == null ? Color.White : Theme.TextDim, 2);
            }
            else if (isHovered)
            {
                ui.Outline(rect, Theme.Border, 2);
            }

            if (isHovered)
            {
                ui.Hint($"Colour slot {i + 1}: {ColorPalette.Hex(ColorPalette.Slot(i))}. Click to paint and build with it, and edit it in the picker");
                if (MyInput.Static.IsNewLeftMousePressed())
                {
                    Finish();
                    editing = null;
                    ColorPalette.SelectedSlot = i;
                }
            }
        }

        return y + (count + columns - 1) / columns * (height + gap) + ui.Px(6);
    }

    private float DrawEditor(Ui ui, float x, float y, float width, float rowHeight)
    {
        // What the picker edits
        string title;
        if (editing != null)
            title = $"Editing the colour of {Counts.Blocks(editing.Blocks.Count)}";
        else
            title = $"Editing colour slot {ColorPalette.SelectedSlot + 1}";
        ui.Label(new Vector2(x, y + rowHeight / 2), title, editing != null ? Theme.TextBright : Theme.Text, MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_CENTER,
            width - ui.Px(80));
        if (editing != null)
        {
            var doneWidth = ui.ButtonWidth("Done");
            if (ui.Button(new RectangleF(x + width - doneWidth, y, doneWidth, rowHeight), "Done", hint: "Stop editing this colour. The picker goes back to the colour slot"))
                Reset();
        }

        y += rowHeight + ui.Px(6);

        var hsv = ColorPalette.ToHsv(Current);
        var hue = hsv.X * 360f;
        var saturation = hsv.Y * 100f;
        var value = hsv.Z * 100f;
        var newHue = ui.ColorSlider(SliderIds[0], new RectangleF(x, y, width, rowHeight), "Hue", hue, 0, 360, v => $"{v:0}°",
            t => new Vector3(t, hsv.Y, hsv.Z).HSVtoColor());
        y += rowHeight + ui.Px(4);
        var newSaturation = ui.ColorSlider(SliderIds[1], new RectangleF(x, y, width, rowHeight), "Saturation", saturation, 0, 100, v => $"{v:0}%",
            t => new Vector3(hsv.X, t, hsv.Z).HSVtoColor());
        y += rowHeight + ui.Px(4);
        var newValue = ui.ColorSlider(SliderIds[2], new RectangleF(x, y, width, rowHeight), "Value", value, 0, 100, v => $"{v:0}%",
            t => new Vector3(hsv.X, hsv.Y, t).HSVtoColor());
        y += rowHeight + ui.Px(8);

        if (newHue != hue || newSaturation != saturation || newValue != value)
            SetColor(ColorPalette.FromHsv(new Vector3(newHue / 360f, newSaturation / 100f, newValue / 100f)), final: false);

        // The colour, and its hex code to type in
        var swatch = new RectangleF(x, y, ui.Px(56), rowHeight);
        ui.Fill(swatch, ColorPalette.ToColor(Current));
        ui.Outline(swatch, Theme.Border);
        ui.Label(new Vector2(swatch.Right + ui.Px(12), y + rowHeight / 2), "Hex", Theme.Text, MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_CENTER);
        var hexRect = new RectangleF(swatch.Right + ui.Px(48), y, ui.Px(140), rowHeight);
        if (!ui.IsFocused("paint.hex"))
            hex.Clear().Append(ColorPalette.Hex(Current));
        if (ui.TextBox("paint.hex", hexRect, hex, "#RRGGBB") && ColorPalette.TryParseHex(hex.ToString(), out var typed))
            SetColor(typed, final: true);

        return y + rowHeight + ui.Px(10);
    }

    private float DrawSkins(Ui ui, float x, float y, float width)
    {
        var skins = ColorPalette.Skins();
        var columns = 9;
        var gap = ui.Px(4);
        var size = (width - gap * (columns - 1)) / columns;
        var rows = (skins.Count + columns - 1) / columns;
        var shownRows = Math.Min(rows, 2);
        var viewport = new RectangleF(x, y, width, shownRows * (size + gap) - gap);
        var current = editing != null ? editSkin.String ?? string.Empty : ColorPalette.Skin;

        skinsScroll = ui.Scroll(viewport, skinsScroll, rows * (size + gap) - gap, size + gap);
        using (ui.Clip(viewport))
        {
            for (var i = 0; i < skins.Count; i++)
            {
                var skin = skins[i];
                var rect = new RectangleF(x + i % columns * (size + gap), y + i / columns * (size + gap) - skinsScroll, size - (rows > shownRows ? ui.Px(2) : 0), size);
                if (rect.Bottom < viewport.Y || rect.Y > viewport.Bottom)
                    continue;

                var hint = skin.Usable ? skin.Name : $"{skin.Name}: not owned";
                if (ui.TextureTile(rect, new[] { skin.Icon }, null, null, skin.Usable, skin.Id == current, hint) && skin.Usable)
                    SetSkin(skin.Id);
            }
        }

        return viewport.Bottom + ui.Px(10);
    }

    private float DrawPaintAll(Ui ui, float x, float y, float width, float rowHeight)
    {
        var half = (width - ui.Px(10)) / 2;
        Painter.ApplyColor = ui.Checkbox(new RectangleF(x, y, half, rowHeight), "Apply colour", Painter.ApplyColor,
            "Painting changes colour. Same switch as in the colour picker");
        Painter.ApplySkin = ui.Checkbox(new RectangleF(x + half + ui.Px(10), y, half, rowHeight), "Apply skin", Painter.ApplySkin,
            "Painting changes skin. Same switch as in the colour picker");
        y += rowHeight + ui.Px(6);

        var grid = focus.Grid;
        var filtered = filter.CountOn(grid);
        var total = (grid?.BlocksCount ?? 0) - filtered;
        var label = filtered > 0 ? $"Paint all {Counts.FunctionalBlocks(total)}" : $"Paint all {Counts.Blocks(total)}";
        var what = filtered > 0 ? "every functional block" : "every block";
        if (ui.Button(new RectangleF(x, y, width, rowHeight), label,
                hint: $"Paint {what} of the grid you are editing, not its subgrids, with the colour and skin of the selected slot, in one undo step. "
                      + "Ctrl + Shift + click in the world paints the grid under the cursor")
            && total > 0)
            PaintGrid(grid);

        return y + rowHeight + ui.Px(14);
    }

    #endregion

    #region Colours in use

    private void DrawUses(Ui ui, float x, float y, float width, float bottom, float rowHeight)
    {
        var grid = focus.Grid;
        var subgrids = focus.Grids().Count - 1;
        var title = grid == null ? "In use" : $"In use on {grid.DisplayName}{(subgrids > 0 ? $" (+{subgrids} subgrids)" : "")}";
        ui.Caption(new Vector2(x, y + ui.LineHeight / 2), title, maxWidth: width);
        y += ui.LineHeight + ui.Px(6);

        // The actions on the picked colour in use, at the bottom
        var actionsHeight = editing != null ? rowHeight + ui.Px(8) : 0;
        var viewport = new RectangleF(x, y, width, Math.Max(0, bottom - y - actionsHeight));
        if (grid == null)
        {
            ui.Label(new Vector2(x, y), "Focus a grid to see its colours", Theme.TextDim);
            hovered = null;
            return;
        }

        var row = ui.Px(30);
        if (scrollToRevealed)
        {
            scrollToRevealed = false;
            var index = uses.IndexOf(revealed);
            if (index >= 0 && (index * row < usesScroll || (index + 1) * row > usesScroll + viewport.Height))
                usesScroll = index * row - (viewport.Height - row) / 2;
        }

        usesScroll = ui.Scroll(viewport, usesScroll, uses.Count * row, row);
        var wasHovered = hovered;
        hovered = null;
        using (ui.Clip(viewport))
        {
            for (var i = 0; i < uses.Count; i++)
            {
                var rect = new RectangleF(x, viewport.Y + i * row - usesScroll, width - ui.Px(8), row - ui.Px(2));
                if (rect.Bottom < viewport.Y || rect.Y > viewport.Bottom)
                    continue;

                if (DrawUse(ui, rect, uses[i]))
                {
                    Finish();
                    editing = editing == uses[i] ? null : uses[i];
                    if (editing != null)
                    {
                        editColor = editing.Color;
                        editSkin = editing.Skin;
                        Outline(editing);
                    }
                }
            }
        }

        // The list is made again now and then, a row is the same while its colour and skin are
        if (hovered != null && (wasHovered == null || !hovered.Is(wasHovered)))
            Outline(hovered);

        if (editing != null)
            DrawUseActions(ui, new RectangleF(x, bottom - rowHeight, width, rowHeight));
    }

    /// <summary>A colour in use: its colour, skin, hex code and number of blocks. True when clicked.</summary>
    private bool DrawUse(Ui ui, RectangleF rect, ColorUse use)
    {
        var isHovered = ui.IsHovered(rect);
        if (isHovered)
            hovered = use;

        var picked = use == editing;
        if (picked || isHovered)
            ui.Fill(rect, picked ? Theme.ButtonActive : Theme.ButtonHover);
        if (use == revealed && frame < revealedUntil)
            ui.Outline(rect, Theme.Accent, 2);

        var inset = ui.Px(4);
        var swatch = new RectangleF(rect.X + inset, rect.Y + inset, ui.Px(40), rect.Height - 2 * inset);
        ui.Fill(swatch, ColorPalette.ToColor(use.Color));
        ui.Outline(swatch, Theme.Border);
        var icon = ColorPalette.SkinIcon(use.Skin);
        var iconRect = new RectangleF(swatch.Right + ui.Px(6), swatch.Y, swatch.Height, swatch.Height);
        if (icon != null && use.Skin != MyStringHash.NullOrEmpty)
            ui.TextureLayers(iconRect, new[] { icon }, Color.White);

        // The colour and skin take the room the block count leaves
        var text = $"{ColorPalette.Hex(use.Color)}   {ColorPalette.SkinName(use.Skin)}";
        var count = use.Blocks.Count.ToString("N0");
        var textColor = picked || isHovered ? Theme.TextBright : Theme.Text;
        var textX = iconRect.Right + ui.Px(8);
        var countRight = rect.Right - ui.Px(8);
        ui.Label(new Vector2(textX, rect.Center.Y), text, textColor, MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_CENTER,
            Math.Max(0, countRight - ui.MeasureText(count).X - ui.Px(12) - textX));
        ui.Label(new Vector2(countRight, rect.Center.Y), count, textColor, MyGuiDrawAlignEnum.HORISONTAL_RIGHT_AND_VERTICAL_CENTER);

        if (isHovered)
            ui.Hint(picked ? "Click to stop editing it" : "Click to edit this colour with the picker: every block with it changes as you go");
        return isHovered && MyInput.Static.IsNewLeftMousePressed();
    }

    private void DrawUseActions(Ui ui, RectangleF rect)
    {
        var gap = ui.Px(6);
        var width = (rect.Width - 2 * gap) / 3;
        var use = editing;
        if (ui.Button(new RectangleF(rect.X, rect.Y, width, rect.Height), "Select", hint: "Select the blocks with this colour and skin"))
        {
            var blocks = use.Blocks.Where(SlimBlocks.IsLive).ToList();
            selection.Set(blocks);
            showMessage($"Selected {Counts.Blocks(blocks.Count)}", Theme.Accent, 2500);
        }

        if (ui.Button(new RectangleF(rect.X + width + gap, rect.Y, width, rect.Height), "Paint slot", hint: "Paint these blocks with the colour and skin of the selected slot"))
            PaintUse(use);

        if (ui.Button(new RectangleF(rect.X + 2 * (width + gap), rect.Y, width, rect.Height), "Take", hint: "Paint and build with this colour and skin (like Alt + click)"))
        {
            ColorPalette.Take(editColor, editSkin);
            Reset();
            showMessage("Picked the colour and skin", Theme.Accent, 2500);
        }
    }

    /// <summary>Works the colours in use out again now and then, and at once when the grid changes.</summary>
    private void Refresh(bool force)
    {
        // Letting go of the colour being edited may finish a drag, which works the colours out for the new grid
        var grid = focus.Grid;
        if (grid != usesGrid)
        {
            usesGrid = grid;
            usesFrame = int.MinValue / 2;
            Reset();
        }

        if (dragging || (!force && frame - usesFrame < RefreshFrames))
            return;

        usesFrame = frame;
        uses = GridColors.Of(focus.Grids());
        if (outlined != null)
            outlined = uses.FirstOrDefault(use => use.Is(outlined));

        // The colour in use being edited is the one with its colour and skin now (a change may have merged it into
        // another). When that colour is gone (an undo, a redo, painting elsewhere), it is the one most of its blocks
        // have now, and the picker follows them.
        if (editing == null)
            return;

        // A colour that looks the same can differ in its exact values (the hue of a grey), the picker shows the row's
        var before = editing.Blocks;
        editing = uses.FirstOrDefault(use => use.Is(editColor, editSkin));
        if (editing == null)
        {
            var picked = new HashSet<MySlimBlock>(before);
            editing = uses.Select(use => (Use: use, Count: use.Blocks.Count(picked.Contains)))
                .Where(pair => pair.Count > 0)
                .OrderByDescending(pair => pair.Count)
                .Select(pair => pair.Use)
                .FirstOrDefault();
        }

        if (editing != null)
        {
            editColor = editing.Color;
            editSkin = editing.Skin;
        }
    }

    #endregion

    #region Changes

    /// <summary>
    /// Changes the colour being edited. Without <paramref name="final"/> it is a slider being dragged, finished when
    /// it is let go (<see cref="Finish"/>).
    /// </summary>
    private void SetColor(Vector3 color, bool final)
    {
        // As blocks keep it, so it matches what painting gives
        color = ColorPalette.Packed(color);
        if (editing == null)
        {
            ColorPalette.SetSelectedColor(color, final);
            dragging = !final;
            return;
        }

        if (!dragging)
        {
            dropTransientState();
            UndoHistory.Label("Recolour {p}");
            UndoHistory.Hold();
            dragging = true;
        }

        editColor = color;
        if (final || editing.Blocks.Count < LargeSet || frame - lastApplied >= LargeSetFrames)
        {
            Recolor(editing.Blocks, color, null);
            lastApplied = frame;
        }

        if (final)
            Finish();
    }

    /// <summary>A slider was let go: the colour is kept, the blocks' change becomes an undo step.</summary>
    private void Finish()
    {
        if (!dragging)
            return;

        dragging = false;
        if (editing == null)
        {
            ColorPalette.SetSelectedColor(ColorPalette.SelectedColor, final: true);
            return;
        }

        var count = Recolor(editing.Blocks, editColor, null);
        UndoHistory.Release();
        UndoHistory.Commit();
        Refresh(force: true);
        if (count > 0)
            showMessage($"Recoloured {Counts.Blocks(count)}", Theme.Accent, 2000);
    }

    private void SetSkin(string id)
    {
        if (editing == null)
        {
            ColorPalette.Skin = id;
            return;
        }

        var skin = MyStringHash.GetOrCompute(id);
        if (skin == editSkin)
            return;

        dropTransientState();
        UndoHistory.Label("Change the skin of {p}");
        Recolor(editing.Blocks, null, skin);
        UndoHistory.Commit();
        editSkin = skin;
        Refresh(force: true);
        showMessage($"{ColorPalette.SkinName(skin)} on {Counts.Blocks(editing?.Blocks.Count ?? 0)}", Theme.Accent, 2000);
    }

    /// <summary>Changes the blocks' colour or skin as they are; returns how many are on their grid.</summary>
    private static int Recolor(List<MySlimBlock> blocks, Vector3? color, MyStringHash? skin)
    {
        var count = 0;
        foreach (var block in blocks)
        {
            if (!SlimBlocks.IsLive(block))
                continue;

            block.CubeGrid.ChangeColorAndSkin(block, color, skin);
            count++;
        }

        return count;
    }

    /// <summary>
    /// Paints every block of the grid, not its subgrids and not the ones the Overlays menu fades or hides, in one undo
    /// step (Paint all, Ctrl + Shift + click).
    /// </summary>
    public void PaintGrid(MyCubeGrid grid)
    {
        if (grid == null || grid.MarkedForClose)
            return;

        var what = filter.CountOn(grid) > 0 ? $"Painted the functional blocks of {grid.DisplayName}" : $"Painted all of {grid.DisplayName}";
        PaintBlocks(grid.GetBlocks().Where(block => !filter.Filters(block)).ToList(), what);
    }

    private void PaintUse(ColorUse use) => PaintBlocks(use.Blocks.ToList(), null);

    private void PaintBlocks(List<MySlimBlock> blocks, string what)
    {
        Finish();
        dropTransientState();
        UndoHistory.Label("Paint {p}");
        var painted = Painter.Paint(blocks.Where(SlimBlocks.IsLive));
        UndoHistory.Commit();
        editing = null;
        Refresh(force: true);
        if (painted < 0)
            showMessage("Apply colour and Apply skin are both off", Color.OrangeRed, 2500);
        else if (painted == 0)
            showMessage("They have that colour and skin already", Theme.Accent, 2500);
        else
            showMessage(what != null ? $"{what}: {Counts.Blocks(painted)} changed" : $"Painted {Counts.Blocks(painted)}", Theme.Accent, 2500);
    }

    #endregion
}
