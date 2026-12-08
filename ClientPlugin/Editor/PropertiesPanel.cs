using System;
using System.Collections.Generic;
using System.Linq;
using ClientPlugin.UI;
using Sandbox.Definitions;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Cube;
using Sandbox.Game.World;
using VRage.Game;
using VRage.Utils;
using VRageMath;

namespace ClientPlugin.Editor;

/// <summary>
/// Right side panel describing the selection: the block's details for a single block, otherwise totals and the
/// selected blocks grouped by type. A group can be clicked to keep only those blocks selected.
/// </summary>
public sealed class PropertiesPanel
{
    private readonly Selection selection;
    private readonly EditFocus focus;

    private readonly SubassemblyNameField nameField = new SubassemblyNameField();
    private int summaryVersion = -1;
    private int subassembliesVersion = -1;

    // The grid the selected blocks are on (null for several), and the subassemblies they hold completely
    private MyCubeGrid blocksGrid;
    private List<Subassembly> wholeSubassemblies = new List<Subassembly>();
    private bool exactlyOneSubassembly;
    private List<(MyCubeBlockDefinition Definition, int Count)> groups = new List<(MyCubeBlockDefinition, int)>();
    private int gridCount;
    private float mass;
    private int pcu;
    private float listScroll;

    public PropertiesPanel(Selection selection, EditFocus focus)
    {
        this.selection = selection;
        this.focus = focus;
    }

    public event Action DeleteRequested;

    public event Action PaintRequested;

    public event Action CopyRequested;

    /// <summary>Make the grid the one being edited.</summary>
    public event Action<MyCubeGrid> FocusRequested;

    /// <summary>Make a subassembly of the selected blocks.</summary>
    public event Action MakeSubassemblyRequested;

    /// <summary>Break up the selected subassemblies.</summary>
    public event Action BreakUpRequested;

    /// <summary>Open the selected subassembly, to work on its blocks.</summary>
    public event Action<MyCubeGrid, Subassembly> OpenSubassemblyRequested;

    /// <summary>The height the panel needs for the selection, at most <paramref name="max"/>. 0 with nothing selected.</summary>
    public float Height(Ui ui, float max)
    {
        if (selection.IsEmpty)
            return 0;

        if (summaryVersion != selection.Version || subassembliesVersion != Subassemblies.Version)
            Summarize();

        var padding = ui.Px(10);
        var rowHeight = ui.Px(28);
        var gap = ui.Px(6);
        var line = ui.LineHeight + ui.Px(4);
        var wholeGrids = selection.IsWholeGrids ? selection.WholeGrids() : null;
        var wholeGrid = wholeGrids?.Count == 1 ? wholeGrids[0] : null;

        // Title, content, actions
        var height = 2 * padding + rowHeight + gap + gap + rowHeight;
        if (exactlyOneSubassembly)
            height += rowHeight + gap;
        if (blocksGrid != null && wholeGrid == null)
            height += rowHeight + gap;

        if (wholeGrid != null)
            height += ui.LineHeight + ui.Px(8) + 5 * line + ui.LineHeight / 2 + ui.LineHeight;
        else if (selection.Count == 1)
            height += BlockHeight(ui, selection.Blocks.First());
        else
            height += 3 * line + line / 2 + line + groups.Count * ui.Px(24);

        return Math.Min(max, height);
    }

    public void Draw(Ui ui, RectangleF area)
    {
        if (selection.IsEmpty)
        {
            nameField.Draw(ui, default, null, null);
            return;
        }

        if (summaryVersion != selection.Version || subassembliesVersion != SubassemblyScope.Version)
            Summarize();

        ui.Panel(area);
        var padding = ui.Px(10);
        var x = area.X + padding;
        var width = area.Width - 2 * padding;
        var y = area.Y + padding;
        var rowHeight = ui.Px(28);
        var gap = ui.Px(6);

        var wholeGrids = selection.IsWholeGrids ? selection.WholeGrids() : null;
        var wholeGrid = wholeGrids?.Count == 1 ? wholeGrids[0] : null;
        var title = wholeGrid != null ? "Selected grid"
            : exactlyOneSubassembly ? "Subassembly"
            : selection.Count == 1 ? "Selected block"
            : "Selection";
        ui.Caption(new Vector2(x, y + rowHeight / 2), title);
        if (selection.Count > 1 && wholeGrid == null)
            ui.Label(new Vector2(x + width, y + rowHeight / 2), Counts.Blocks(selection.Count), Theme.TextFaint, MyGuiDrawAlignEnum.HORISONTAL_RIGHT_AND_VERTICAL_CENTER);
        y += rowHeight + gap;

        // The subassembly's name, changed by typing into it
        nameField.Draw(ui, new RectangleF(x, y, width, rowHeight), blocksGrid, exactlyOneSubassembly ? wholeSubassemblies[0] : null);
        if (exactlyOneSubassembly)
            y += rowHeight + gap;

        // Actions at the bottom, with the subassembly actions on a row of their own above them
        var buttonsTop = area.Bottom - padding - rowHeight;
        var contentBottom = buttonsTop;
        if (blocksGrid != null && wholeGrid == null)
        {
            contentBottom = buttonsTop - rowHeight - gap;
            var gx = x;
            if (!exactlyOneSubassembly)
            {
                var w = ui.ButtonWidth("Make subassembly");
                if (ui.Button(new RectangleF(gx, contentBottom, w, rowHeight), "Make subassembly", hint: "Group the selected blocks so they are selected, moved and copied as one (Ctrl + G)"))
                    MakeSubassemblyRequested?.Invoke();
                gx += w + gap;
            }

            else
            {
                var w = ui.ButtonWidth("Open");
                if (ui.Button(new RectangleF(gx, contentBottom, w, rowHeight), "Open", hint: "Work inside the subassembly: its blocks are picked one by one, new blocks join it (double click it, Esc closes it)"))
                    OpenSubassemblyRequested?.Invoke(blocksGrid, wholeSubassemblies[0]);
                gx += w + gap;
            }

            if (wholeSubassemblies.Count > 0)
            {
                var label = wholeSubassemblies.Count == 1 ? "Break up" : $"Break up {wholeSubassemblies.Count}";
                if (ui.Button(new RectangleF(gx, contentBottom, ui.ButtonWidth(label), rowHeight), label, hint: "Undo the subassembly one level: its blocks and the subassemblies in it stay, in the one it was in (Ctrl + Shift + G)"))
                    BreakUpRequested?.Invoke();
            }
        }

        var bx = x;
        bool ActionButton(string label, string hint)
        {
            var buttonWidth = ui.ButtonWidth(label);
            var clicked = ui.Button(new RectangleF(bx, buttonsTop, buttonWidth, rowHeight), label, hint: hint);
            bx += buttonWidth + gap;
            return clicked;
        }

        // Paint shows the colour it paints with
        var paintLabel = "Paint";
        var paintWidth = ui.ButtonWidth(paintLabel) + ui.Px(20);
        var paintRect = new RectangleF(bx, buttonsTop, paintWidth, rowHeight);
        if (ui.Button(paintRect, "", hint: "Paint the selection with the colour and skin from the colour picker (P opens it)"))
            PaintRequested?.Invoke();
        var swatch = ui.Px(14);
        ui.Fill(new RectangleF(paintRect.X + ui.Px(10), paintRect.Center.Y - swatch / 2, swatch, swatch), Painter.CurrentColor);
        ui.Label(new Vector2(paintRect.X + ui.Px(30), paintRect.Center.Y), paintLabel, Theme.Text, MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_CENTER);
        bx += paintWidth + gap;

        // The grid being edited already is the focus (Ctrl + A selects all of it)
        if (wholeGrid != null && wholeGrid != focus.Grid && ActionButton("Focus", "Edit this grid: the camera centres on it (or double click it in the grids panel)"))
            FocusRequested?.Invoke(wholeGrid);
        if (ActionButton("Copy", "Copy the selection on top of itself, to drag it somewhere free (Ctrl + C, Ctrl + V pastes it with the mouse)"))
            CopyRequested?.Invoke();
        if (ActionButton("Delete", "Remove the selected blocks (Del)"))
            DeleteRequested?.Invoke();
        if (ActionButton("Clear", "Clear the selection (Esc)"))
            selection.Clear();

        var content = new RectangleF(x, y, width, contentBottom - gap - y);
        if (wholeGrid != null)
            DrawGrid(ui, content, wholeGrid);
        else if (selection.Count == 1)
            DrawBlock(ui, content, selection.Blocks.First());
        else
            DrawSummary(ui, content);
    }

    private void Summarize()
    {
        summaryVersion = selection.Version;
        var counts = new Dictionary<MyCubeBlockDefinition, int>();
        var grids = new HashSet<MyCubeGrid>();
        mass = 0;
        pcu = 0;
        foreach (var block in selection.Blocks)
        {
            counts.TryGetValue(block.BlockDefinition, out var count);
            counts[block.BlockDefinition] = count + 1;
            grids.Add(block.CubeGrid);
            mass += block.GetMass();
            pcu += block.BlockDefinition.PCU;
        }

        gridCount = grids.Count;

        subassembliesVersion = SubassemblyScope.Version;
        blocksGrid = grids.Count == 1 ? grids.First() : null;
        wholeSubassemblies = blocksGrid == null ? new List<Subassembly>() : SubassemblyScope.WholeIn(selection, blocksGrid);
        exactlyOneSubassembly = wholeSubassemblies.Count == 1 && Subassemblies.Blocks(blocksGrid, wholeSubassemblies[0]).Count == selection.Count;
        groups = counts.Select(pair => (pair.Key, pair.Value))
            .OrderByDescending(group => group.Item2)
            .ThenBy(group => group.Item1.DisplayNameText)
            .ToList();
    }

    private void DrawSummary(Ui ui, RectangleF area)
    {
        var y = area.Y;
        var line = ui.LineHeight + ui.Px(4);
        Row(ui, area.X, area.Width, ref y, "Grids", gridCount.ToString());
        Row(ui, area.X, area.Width, ref y, "Mass", FormatMass(mass));
        Row(ui, area.X, area.Width, ref y, "PCU", pcu.ToString("N0"));
        y += line / 2;

        ui.Label(new Vector2(area.X, y), "Block types (click to keep only those)", Theme.TextDim);
        y += line;

        var viewport = new RectangleF(area.X, y, area.Width, area.Bottom - y);
        var itemHeight = ui.Px(24);
        ui.Fill(viewport, Theme.Pane);
        listScroll = ui.Scroll(viewport, listScroll, groups.Count * itemHeight, itemHeight * 3);
        using (ui.Clip(viewport))
        {
            var rowY = viewport.Y - listScroll;
            foreach (var (definition, count) in groups)
            {
                var rect = new RectangleF(viewport.X, rowY, viewport.Width - ui.Px(6), itemHeight);
                rowY += itemHeight;
                if (rect.Bottom < viewport.Y || rect.Y > viewport.Bottom)
                    continue;

                if (ui.ListItem(rect, $"{count} x  {definition.DisplayNameText}", false))
                {
                    var keep = selection.Blocks.Where(block => block.BlockDefinition == definition).ToList();
                    selection.Set(keep);
                    listScroll = 0;
                    return;
                }
            }
        }
    }

    /// <summary>A grid selected as a whole: what it is.</summary>
    private void DrawGrid(Ui ui, RectangleF area, MyCubeGrid grid)
    {
        var y = area.Y;
        ui.Label(new Vector2(area.X, y), grid.DisplayName, Theme.TextBright, maxWidth: area.Width);
        y += ui.LineHeight + ui.Px(8);
        var x = area.X;
        var width = area.Width;
        Row(ui, x, width, ref y, "Grid size", $"{(grid.GridSizeEnum == MyCubeSize.Large ? "Large" : "Small")}, {(grid.IsStatic ? "station" : "ship")}");
        Row(ui, x, width, ref y, "Blocks", grid.BlocksCount.ToString("N0"));
        var size = grid.Max - grid.Min + Vector3I.One;
        Row(ui, x, width, ref y, "Size", $"{size.X} x {size.Y} x {size.Z}");
        Row(ui, x, width, ref y, "Mass", FormatMass(mass));
        Row(ui, x, width, ref y, "PCU", pcu.ToString("N0"));
        y += ui.LineHeight / 2;
        ui.Label(new Vector2(x, y), "Click one of its blocks to select just that block", Theme.TextDim, maxWidth: width);
    }

    /// <summary>Height of <see cref="DrawBlock"/> for the block.</summary>
    private static float BlockHeight(Ui ui, MySlimBlock block)
    {
        var line = ui.LineHeight + ui.Px(4);
        var rows = 10 + (block.FatBlock != null && block.FatBlock.IDModule != null ? 1 : 0);
        var height = ui.Px(64) + ui.Px(10) + rows * line;
        if (!string.IsNullOrEmpty(block.BlockDefinition.Context?.ModName))
            height += 2 * ui.LineHeight + ui.Px(6);
        return height;
    }

    private static void DrawBlock(Ui ui, RectangleF area, MySlimBlock block)
    {
        var definition = block.BlockDefinition;
        var grid = block.CubeGrid;
        var y = area.Y;
        var x = area.X;
        var width = area.Width;

        // Icon and names
        var iconSize = ui.Px(64);
        ui.TextureLayers(new RectangleF(x, y, iconSize, iconSize), definition.Icons, Color.White);
        var nameX = x + iconSize + ui.Px(10);
        var customName = (block.FatBlock as MyTerminalBlock)?.CustomName?.ToString();
        ui.Label(new Vector2(nameX, y + ui.Px(4)), string.IsNullOrEmpty(customName) ? definition.DisplayNameText : customName, Theme.TextBright,
            maxWidth: area.Right - nameX);
        ui.Label(new Vector2(nameX, y + ui.Px(4) + ui.LineHeight), definition.DisplayNameText, Theme.TextDim, maxWidth: area.Right - nameX);
        y += iconSize + ui.Px(10);

        Row(ui, x, width, ref y, "Grid", $"{grid.DisplayName}");
        Row(ui, x, width, ref y, "Grid size", $"{(grid.GridSizeEnum == MyCubeSize.Large ? "Large" : "Small")}, {(grid.IsStatic ? "station" : "ship")}");
        Row(ui, x, width, ref y, "Position", $"{block.Position.X}, {block.Position.Y}, {block.Position.Z}");
        var size = definition.Size;
        Row(ui, x, width, ref y, "Size", $"{size.X} x {size.Y} x {size.Z}");
        Row(ui, x, width, ref y, "Facing", $"forward {block.Orientation.Forward}, up {block.Orientation.Up}");

        // Colour as a swatch with its HSV values the way the colour picker shows them
        var hsv = MyColorPickerConstants.HSVOffsetToHSV(block.ColorMaskHSV);
        var colorY = y;
        Row(ui, x, width, ref y, "Color", $"H {hsv.X * 360:0}  S {hsv.Y * 100:0}  V {hsv.Z * 100:0}");
        var swatch = ui.Px(16);
        ui.Fill(new RectangleF(area.Right - swatch, colorY + ui.Px(1), swatch, swatch), hsv.HSVtoColor());

        Row(ui, x, width, ref y, "Skin", SkinName(block.SkinSubtypeId));
        var integrity = block.MaxIntegrity > 0 ? block.Integrity / block.MaxIntegrity : 1f;
        Row(ui, x, width, ref y, "Integrity", $"{integrity * 100:0}%");
        Row(ui, x, width, ref y, "Mass", FormatMass(block.GetMass()));
        Row(ui, x, width, ref y, "PCU", definition.PCU.ToString());

        if (block.FatBlock != null && block.FatBlock.IDModule != null)
        {
            var owner = block.OwnerId == 0 ? "Nobody" : MySession.Static.Players.TryGetIdentity(block.OwnerId)?.DisplayName ?? "Unknown";
            Row(ui, x, width, ref y, "Owner", owner);
        }

        // Mod names are often long, the name gets its own line
        if (!string.IsNullOrEmpty(definition.Context?.ModName))
        {
            ui.Label(new Vector2(x, y), "Mod", Theme.TextDim);
            y += ui.LineHeight + ui.Px(2);
            ui.Label(new Vector2(x, y), definition.Context.ModName, Theme.Text, maxWidth: width);
            y += ui.LineHeight + ui.Px(4);
        }
    }

    /// <summary>A label on the left and a value on the right, then advances <paramref name="y"/>.</summary>
    private static void Row(Ui ui, float x, float width, ref float y, string label, string value)
    {
        var labelWidth = ui.Px(90);
        ui.Label(new Vector2(x, y), label, Theme.TextDim);
        ui.Label(new Vector2(x + labelWidth, y), value, Theme.Text, maxWidth: width - labelWidth);
        y += ui.LineHeight + ui.Px(4);
    }

    /// <summary>"Clean_Armor" as "Clean Armor", for skins without a display name.</summary>
    private static string Readable(string id) => id.Replace('_', ' ');

    private static string FormatMass(float kilograms)
    {
        return kilograms >= 10000 ? $"{kilograms / 1000:N1} t" : $"{kilograms:N0} kg";
    }

    private static string SkinName(MyStringHash skin)
    {
        if (skin == MyStringHash.NullOrEmpty)
            return "None";

        try
        {
            var definition = MyDefinitionManager.Static.GetAssetModifierDefinition(new MyDefinitionId(typeof(MyObjectBuilder_AssetModifierDefinition), skin));
            var name = definition?.DisplayNameText;
            return string.IsNullOrEmpty(name) || name == skin.String ? Readable(skin.String) : name;
        }
        catch (Exception)
        {
            return Readable(skin.String);
        }
    }
}
