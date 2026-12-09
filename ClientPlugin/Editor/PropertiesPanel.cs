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
    private readonly RowList rows = new RowList();
    private int summaryVersion = -1;
    private int subassembliesVersion = -1;
    private float rowsScale;
    private bool rowsWholeGrids;

    // The grid selected as a whole, if one is; the grid the selected blocks are on (null for several), and the
    // subassemblies they hold completely
    private MyCubeGrid wholeGrid;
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

        Update(ui);
        return Math.Min(max, rows.Height + 2 * ui.Px(10));
    }

    public void Draw(Ui ui, RectangleF area)
    {
        if (selection.IsEmpty)
        {
            nameField.Draw(ui, default, null, null);
            return;
        }

        Update(ui);
        ui.Panel(area);
        if (!exactlyOneSubassembly)
            nameField.Draw(ui, default, blocksGrid, null);

        var padding = ui.Px(10);
        rows.Draw(new RectangleF(area.X + padding, area.Y + padding, area.Width - 2 * padding, area.Height - 2 * padding));
    }

    /// <summary>Builds the rows again when the selection or its subassemblies change, or a grid selected whole gains a block.</summary>
    private void Update(Ui ui)
    {
        var wholeGrids = selection.IsWholeGrids;
        if (summaryVersion == selection.Version && subassembliesVersion == SubassemblyScope.Version && rowsScale == ui.Scale && rowsWholeGrids == wholeGrids)
            return;

        Summarize();
        rowsScale = ui.Scale;
        rowsWholeGrids = wholeGrids;
        BuildRows(ui);
    }

    /// <summary>
    /// The title, the subassembly's name, what is selected, and the actions at the bottom, with the subassembly
    /// actions on a row of their own above them.
    /// </summary>
    private void BuildRows(Ui ui)
    {
        var rowHeight = ui.Px(28);
        var gap = ui.Px(6);
        rows.Clear();
        rows.Add(rowHeight, row => DrawTitle(ui, row)).Add(gap);

        // The subassembly's name, changed by typing into it
        if (exactlyOneSubassembly)
            rows.Add(rowHeight, row => nameField.Draw(ui, row, blocksGrid, wholeSubassemblies[0])).Add(gap);

        if (wholeGrid != null)
            AddGrid(ui, wholeGrid);
        else if (selection.Count == 1)
            AddBlock(ui, selection.Blocks.First());
        else
            AddSummary(ui);

        rows.Add(gap);
        if (blocksGrid != null && wholeGrid == null)
            rows.Add(rowHeight, row => DrawSubassemblyActions(ui, row, gap)).Add(gap);
        rows.Add(rowHeight, row => DrawActions(ui, row, gap));
    }

    private void DrawTitle(Ui ui, RectangleF row)
    {
        var title = wholeGrid != null ? "Selected grid"
            : exactlyOneSubassembly ? "Subassembly"
            : selection.Count == 1 ? "Selected block"
            : "Selection";
        ui.Caption(new Vector2(row.X, row.Center.Y), title);
        if (selection.Count > 1 && wholeGrid == null)
            ui.Label(new Vector2(row.Right, row.Center.Y), Counts.Blocks(selection.Count), Theme.TextFaint, MyGuiDrawAlignEnum.HORISONTAL_RIGHT_AND_VERTICAL_CENTER);
    }

    private void DrawSubassemblyActions(Ui ui, RectangleF row, float gap)
    {
        var x = row.X;
        if (!exactlyOneSubassembly)
        {
            var w = ui.ButtonWidth("Make subassembly");
            if (ui.Button(new RectangleF(x, row.Y, w, row.Height), "Make subassembly", hint: "Group the selected blocks so they are selected, moved and copied as one (Ctrl + G)"))
                MakeSubassemblyRequested?.Invoke();
            x += w + gap;
        }
        else
        {
            var w = ui.ButtonWidth("Open");
            if (ui.Button(new RectangleF(x, row.Y, w, row.Height), "Open", hint: "Work inside the subassembly: its blocks are picked one by one, new blocks join it (double click it, Esc closes it)"))
                OpenSubassemblyRequested?.Invoke(blocksGrid, wholeSubassemblies[0]);
            x += w + gap;
        }

        if (wholeSubassemblies.Count > 0)
        {
            var label = wholeSubassemblies.Count == 1 ? "Break up" : $"Break up {wholeSubassemblies.Count}";
            if (ui.Button(new RectangleF(x, row.Y, ui.ButtonWidth(label), row.Height), label, hint: "Undo the subassembly one level: its blocks and the subassemblies in it stay, in the one it was in (Ctrl + Shift + G)"))
                BreakUpRequested?.Invoke();
        }
    }

    private void DrawActions(Ui ui, RectangleF row, float gap)
    {
        var x = row.X;
        bool ActionButton(string label, string hint)
        {
            var buttonWidth = ui.ButtonWidth(label);
            var clicked = ui.Button(new RectangleF(x, row.Y, buttonWidth, row.Height), label, hint: hint);
            x += buttonWidth + gap;
            return clicked;
        }

        // Paint shows the colour it paints with
        var paintLabel = "Paint";
        var paintWidth = ui.ButtonWidth(paintLabel) + ui.Px(20);
        var paintRect = new RectangleF(x, row.Y, paintWidth, row.Height);
        if (ui.Button(paintRect, "", hint: "Paint the selection with the colour and skin from the colour picker (P opens it)"))
            PaintRequested?.Invoke();
        var swatch = ui.Px(14);
        ui.Fill(new RectangleF(paintRect.X + ui.Px(10), paintRect.Center.Y - swatch / 2, swatch, swatch), Painter.CurrentColor);
        ui.Label(new Vector2(paintRect.X + ui.Px(30), paintRect.Center.Y), paintLabel, Theme.Text, MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_CENTER);
        x += paintWidth + gap;

        // The grid being edited already is the focus (Ctrl + A selects all of it)
        if (wholeGrid != null && wholeGrid != focus.Grid && ActionButton("Focus", "Edit this grid: the camera centres on it (or double click it in the grids panel)"))
            FocusRequested?.Invoke(wholeGrid);
        if (ActionButton("Copy", "Copy the selection, Ctrl + V pastes it with the mouse (Ctrl + C). Ctrl + drag the Move or Rotate gizmo for an array of copies"))
            CopyRequested?.Invoke();
        if (ActionButton("Delete", "Remove the selected blocks (Del)"))
            DeleteRequested?.Invoke();
        if (ActionButton("Clear", "Clear the selection (Esc)"))
            selection.Clear();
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
        var wholeGrids = selection.IsWholeGrids ? selection.WholeGrids() : null;
        wholeGrid = wholeGrids?.Count == 1 ? wholeGrids[0] : null;
        blocksGrid = grids.Count == 1 ? grids.First() : null;
        wholeSubassemblies = blocksGrid == null ? new List<Subassembly>() : SubassemblyScope.WholeIn(selection, blocksGrid);
        exactlyOneSubassembly = wholeSubassemblies.Count == 1 && Subassemblies.Blocks(blocksGrid, wholeSubassemblies[0]).Count == selection.Count;
        groups = counts.Select(pair => (pair.Key, pair.Value))
            .OrderByDescending(group => group.Item2)
            .ThenBy(group => group.Item1.DisplayNameText)
            .ToList();
    }

    /// <summary>Totals, and the selected blocks grouped by type in a list that takes the room left.</summary>
    private void AddSummary(Ui ui)
    {
        var line = ui.LineHeight + ui.Px(4);
        AddRow(ui, "Grids", () => gridCount.ToString());
        AddRow(ui, "Mass", () => FormatMass(mass));
        AddRow(ui, "PCU", () => pcu.ToString("N0"));
        rows.Add(line / 2)
            .Add(line, row => ui.Label(row.Position, "Block types (click to keep only those)", Theme.TextDim))
            .Stretch(groups.Count * ui.Px(24), viewport => DrawGroups(ui, viewport));
    }

    private void DrawGroups(Ui ui, RectangleF viewport)
    {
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
    private void AddGrid(Ui ui, MyCubeGrid grid)
    {
        rows.Add(ui.LineHeight + ui.Px(8), row => ui.Label(row.Position, grid.DisplayName, Theme.TextBright, maxWidth: row.Width));
        AddRow(ui, "Grid size", () => $"{(grid.GridSizeEnum == MyCubeSize.Large ? "Large" : "Small")}, {(grid.IsStatic ? "station" : "ship")}");
        AddRow(ui, "Blocks", () => grid.BlocksCount.ToString("N0"));
        AddRow(ui, "Size", () =>
        {
            var size = grid.Max - grid.Min + Vector3I.One;
            return $"{size.X} x {size.Y} x {size.Z}";
        });
        AddRow(ui, "Mass", () => FormatMass(mass));
        AddRow(ui, "PCU", () => pcu.ToString("N0"));
        rows.Add(ui.LineHeight / 2)
            .Add(ui.LineHeight, row => ui.Label(row.Position, "Click one of its blocks to select just that block", Theme.TextDim, maxWidth: row.Width))
            .Stretch(0);
    }

    /// <summary>A single block: its icon and names, and what it is.</summary>
    private void AddBlock(Ui ui, MySlimBlock block)
    {
        var definition = block.BlockDefinition;
        var grid = block.CubeGrid;
        var iconSize = ui.Px(64);
        rows.Add(iconSize + ui.Px(10), row =>
        {
            ui.TextureLayers(new RectangleF(row.X, row.Y, iconSize, iconSize), definition.Icons, Color.White);
            var nameX = row.X + iconSize + ui.Px(10);
            var customName = (block.FatBlock as MyTerminalBlock)?.CustomName?.ToString();
            ui.Label(new Vector2(nameX, row.Y + ui.Px(4)), string.IsNullOrEmpty(customName) ? definition.DisplayNameText : customName, Theme.TextBright,
                maxWidth: row.Right - nameX);
            ui.Label(new Vector2(nameX, row.Y + ui.Px(4) + ui.LineHeight), definition.DisplayNameText, Theme.TextDim, maxWidth: row.Right - nameX);
        });

        AddRow(ui, "Grid", () => grid.DisplayName);
        AddRow(ui, "Grid size", () => $"{(grid.GridSizeEnum == MyCubeSize.Large ? "Large" : "Small")}, {(grid.IsStatic ? "station" : "ship")}");
        AddRow(ui, "Position", () => $"{block.Position.X}, {block.Position.Y}, {block.Position.Z}");
        AddRow(ui, "Size", () => $"{definition.Size.X} x {definition.Size.Y} x {definition.Size.Z}");
        AddRow(ui, "Facing", () => $"forward {block.Orientation.Forward}, up {block.Orientation.Up}");

        // Colour as a swatch with its HSV values the way the colour picker shows them
        AddRow(ui, "Color", () =>
        {
            var hsv = MyColorPickerConstants.HSVOffsetToHSV(block.ColorMaskHSV);
            return $"H {hsv.X * 360:0}  S {hsv.Y * 100:0}  V {hsv.Z * 100:0}";
        }, row =>
        {
            var swatch = ui.Px(16);
            ui.Fill(new RectangleF(row.Right - swatch, row.Y + ui.Px(1), swatch, swatch), MyColorPickerConstants.HSVOffsetToHSV(block.ColorMaskHSV).HSVtoColor());
        });

        AddRow(ui, "Skin", () => SkinName(block.SkinSubtypeId));
        AddRow(ui, "Integrity", () => $"{(block.MaxIntegrity > 0 ? block.Integrity / block.MaxIntegrity : 1f) * 100:0}%");
        AddRow(ui, "Mass", () => FormatMass(block.GetMass()));
        AddRow(ui, "PCU", () => definition.PCU.ToString());
        if (block.FatBlock != null && block.FatBlock.IDModule != null)
            AddRow(ui, "Owner", () => block.OwnerId == 0 ? "Nobody" : MySession.Static.Players.TryGetIdentity(block.OwnerId)?.DisplayName ?? "Unknown");

        // Mod names are often long, the name gets its own line
        if (!string.IsNullOrEmpty(definition.Context?.ModName))
        {
            rows.Add(ui.LineHeight + ui.Px(2), row => ui.Label(row.Position, "Mod", Theme.TextDim))
                .Add(ui.LineHeight + ui.Px(4), row => ui.Label(row.Position, definition.Context.ModName, Theme.Text, maxWidth: row.Width));
        }

        rows.Stretch(0);
    }

    /// <summary>A label on the left and a value on the right, and anything else <paramref name="extra"/> draws in the row.</summary>
    private void AddRow(Ui ui, string label, Func<string> value, Action<RectangleF> extra = null)
    {
        rows.Add(ui.LineHeight + ui.Px(4), row =>
        {
            var labelWidth = ui.Px(90);
            ui.Label(row.Position, label, Theme.TextDim);
            ui.Label(new Vector2(row.X + labelWidth, row.Y), value(), Theme.Text, maxWidth: row.Width - labelWidth);
            extra?.Invoke(row);
        });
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
