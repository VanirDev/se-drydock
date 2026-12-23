using System;
using System.Collections.Generic;
using System.Linq;
using ClientPlugin.UI;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Cube;
using VRage.Input;
using VRage.Utils;
using VRageMath;

namespace ClientPlugin.Editor;

/// <summary>
/// Making and breaking up subassemblies (Ctrl + G, Ctrl + Shift + G, or the properties panel), picking one from the
/// grids panel, opening and closing them (<see cref="SubassemblyScope"/>), and showing them: a box around each
/// selected one and the opened one, and the path down to the opened one.
/// </summary>
public sealed class SubassemblyTool
{
    private readonly Selection selection;
    private readonly Action<string, Color, int> showMessage;

    /// <param name="properties">Its buttons make, break up and open subassemblies.</param>
    /// <param name="explorer">Its subassembly rows pick and open them.</param>
    public SubassemblyTool(Selection selection, Action<string, Color, int> showMessage, PropertiesPanel properties, ExplorerPanel explorer)
    {
        this.selection = selection;
        this.showMessage = showMessage;
        properties.MakeSubassemblyRequested += Make;
        properties.BreakUpRequested += BreakUp;
        properties.OpenSubassemblyRequested += Open;
        explorer.SubassemblyClicked += Select;
        explorer.SubassemblyOpened += Open;
    }

    /// <summary>Ctrl + G makes, Ctrl + Shift + G breaks up. True if one was pressed.</summary>
    public bool HandleKeys(IMyInput input)
    {
        if (!input.IsAnyCtrlKeyPressed() || input.IsAnyAltKeyPressed() || !input.IsNewKeyPressed(MyKeys.G))
            return false;

        if (input.IsAnyShiftKeyPressed())
            BreakUp();
        else
            Make();
        return true;
    }

    /// <summary>The one grid the selection is on, null if it is on none or several.</summary>
    private MyCubeGrid SelectionGrid
    {
        get
        {
            var grids = selection.Blocks.Select(block => block.CubeGrid).Distinct().Take(2).ToList();
            return grids.Count == 1 ? grids[0] : null;
        }
    }

    /// <summary>Makes a subassembly of the selected blocks, which must be on one grid.</summary>
    public void Make()
    {
        var grid = SelectionGrid;
        if (grid == null)
        {
            showMessage("Select blocks of one grid to make a subassembly", Color.OrangeRed, 2500);
            return;
        }

        Edits.Do(new MakeSubassemblyEdit(grid, selection.Blocks.ToList(), SubassemblyScope.OpenIn(grid)), result =>
        {
            if (!result.Ok)
            {
                showMessage(result.Message, Color.OrangeRed, 2500);
                return;
            }

            selection.Touch();
            showMessage($"Made {result.Message} of {Counts.Blocks(result.Count)}: it acts as one block (double click opens it)", Theme.Accent, 4000);
        });
    }

    /// <summary>Breaks up the subassemblies the selection holds completely.</summary>
    public void BreakUp()
    {
        var grid = SelectionGrid;
        var whole = grid == null ? null : SubassemblyScope.WholeIn(selection, grid);
        if (whole == null || whole.Count == 0)
        {
            showMessage("No subassembly selected", Color.OrangeRed, 2500);
            return;
        }

        Edits.Do(new ChangeSubassembliesEdit(grid, whole), result =>
        {
            selection.Touch();
            if (result.Ok)
                showMessage(whole.Count == 1 ? $"Broke up {whole[0].Name}" : $"Broke up {whole.Count} subassemblies", Theme.Accent, 2500);
            else
                showMessage(result.Message, Color.OrangeRed, 2500);
        });
    }

    /// <summary>
    /// A subassembly picked in the grids panel: its blocks are selected (Shift adds, Ctrl toggles), with the one it
    /// is in opened, so that it acts as one block.
    /// </summary>
    public void Select(MyCubeGrid grid, Subassembly subassembly)
    {
        var blocks = Subassemblies.Blocks(grid, subassembly);
        if (blocks.Count == 0)
            return;

        var parent = Subassemblies.ById(grid, subassembly.Parent);
        if (parent?.Id != SubassemblyScope.Opened?.Id || (parent != null && SubassemblyScope.OpenedGrid != grid))
        {
            SubassemblyScope.Open(grid, parent);
            selection.Set(blocks);
            return;
        }

        selection.Apply(blocks, Selection.ModeFromKeys(MyInput.Static));
    }

    /// <summary>Opens the subassembly, to work on its blocks, with nothing selected.</summary>
    public void Open(MyCubeGrid grid, Subassembly subassembly)
    {
        SubassemblyScope.Open(grid, subassembly);
        selection.Clear();
        showMessage($"Opened {subassembly.Name}: clicks pick single blocks, and new blocks join it. Esc closes it", Theme.Subassembly, 3500);
    }

    /// <summary>Closes the opened subassembly, going up one level, and selects it. False if none was open.</summary>
    public bool CloseOne()
    {
        var opened = SubassemblyScope.Opened;
        if (opened == null)
            return false;

        CloseTo(Subassemblies.ById(SubassemblyScope.OpenedGrid, opened.Parent));
        return true;
    }

    /// <summary>
    /// Goes up the opened path to <paramref name="level"/> (null: the grid's top level), with the subassembly just
    /// below it on the path selected, as one block.
    /// </summary>
    private void CloseTo(Subassembly level)
    {
        var grid = SubassemblyScope.OpenedGrid;
        var path = SubassemblyScope.OpenedPath();
        var left = path[level == null ? 0 : path.FindIndex(subassembly => subassembly.Id == level.Id) + 1];
        SubassemblyScope.Open(grid, level);
        selection.Set(Subassemblies.Blocks(grid, left));
    }

    /// <summary>
    /// While a subassembly is opened, where the editing is: the grid, then the subassemblies down to the opened one,
    /// centred on <paramref name="centerX"/>. Each goes back up to its level when clicked. Returns the y below it.
    /// </summary>
    public float DrawOpenedPath(Ui ui, float top, float centerX)
    {
        var path = SubassemblyScope.OpenedPath();
        var grid = SubassemblyScope.OpenedGrid;
        if (path.Count == 0 || grid == null)
            return top;

        var names = new List<string> { grid.DisplayName ?? "Grid" };
        names.AddRange(path.Select(subassembly => subassembly.Name));

        var height = ui.Px(34);
        var padding = ui.Px(4);
        var rowHeight = height - 2 * padding;
        var separator = ui.Px(16);
        var label = ui.CaptionWidth("Inside") + ui.Px(14);
        var width = 2 * padding + label + names.Sum(name => ui.ToolButtonWidth(name)) + (names.Count - 1) * separator;
        var rect = new RectangleF(centerX - width / 2, top, width, height);
        ui.Panel(rect);
        ui.Fill(new RectangleF(rect.X, rect.Y, ui.Px(2), rect.Height), Theme.Subassembly);
        ui.Caption(new Vector2(rect.X + padding + ui.Px(8), rect.Center.Y), "Inside", Theme.TextDim);

        var x = rect.X + padding + label;
        var y = rect.Y + padding;
        for (var i = 0; i < names.Count; i++)
        {
            if (i > 0)
            {
                ui.Label(new Vector2(x + separator / 2, rect.Center.Y), "/", Theme.TextFaint, MyGuiDrawAlignEnum.HORISONTAL_CENTER_AND_VERTICAL_CENTER);
                x += separator;
            }

            var last = i == names.Count - 1;
            var buttonWidth = ui.ToolButtonWidth(names[i]);
            var hint = last ? "The opened subassembly: clicks pick single blocks, and new blocks join it. Esc closes it"
                : i == 0 ? "Close the subassemblies, back to the whole grid" : $"Back to {names[i]}";
            if (ui.ToolButton(new RectangleF(x, y, buttonWidth, rowHeight), names[i], active: last, hint: hint) && !last)
                CloseTo(i == 0 ? null : path[i - 1]);

            x += buttonWidth;
        }

        return rect.Bottom + ui.Px(6);
    }

    /// <summary>A box around each subassembly the selection holds completely, and around the opened one.</summary>
    public void Draw(ScreenLines lines)
    {
        if (SubassemblyScope.Opened is { } opened)
        {
            if (openedBox.Version != SubassemblyScope.Version)
            {
                var blocks = Subassemblies.Blocks(SubassemblyScope.OpenedGrid, opened);
                openedBox = (SubassemblyScope.Version, blocks.Count > 0 ? CellBox.Of(blocks) : (BoundingBoxI?)null);
            }

            if (openedBox.Box is { } box)
                Overlay.DrawOpenedBox(lines, SubassemblyScope.OpenedGrid, box);
        }

        if (boxesSelection != selection.Version || boxesSubassemblies != SubassemblyScope.Version || selectedBoxes.Any(box => box.Grid.MarkedForClose))
        {
            boxesSelection = selection.Version;
            boxesSubassemblies = SubassemblyScope.Version;
            selectedBoxes.Clear();
            foreach (var grid in selection.Blocks.Select(block => block.CubeGrid).Distinct().ToList())
            {
                if (selection.ContainsGrid(grid))
                    continue;

                foreach (var subassembly in SubassemblyScope.WholeIn(selection, grid))
                    selectedBoxes.Add((grid, CellBox.Of(Subassemblies.Blocks(grid, subassembly))));
            }
        }

        foreach (var (grid, box) in selectedBoxes)
            Overlay.DrawCellBox(lines, grid, box);
    }

    // The boxes Draw draws around selected subassemblies, worked out again when the selection or the subassemblies change
    private readonly List<(MyCubeGrid Grid, BoundingBoxI Box)> selectedBoxes = new List<(MyCubeGrid, BoundingBoxI)>();
    private int boxesSelection = -1;
    private int boxesSubassemblies = -1;
    private (int Version, BoundingBoxI? Box) openedBox = (-1, null);

}
