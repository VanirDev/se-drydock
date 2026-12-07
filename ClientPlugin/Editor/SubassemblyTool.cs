using System;
using System.Collections.Generic;
using System.Linq;
using ClientPlugin.UI;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Cube;
using VRage.Input;
using VRageMath;

namespace ClientPlugin.Editor;

/// <summary>
/// Making and breaking up subassemblies (Ctrl + G, Ctrl + Shift + G, or the properties panel), picking one from the
/// grids panel, and showing them: a box around each selected one, and all its members lit up when one is hovered.
/// </summary>
public sealed class SubassemblyTool
{
    private readonly Selection selection;
    private readonly Action<string, Color, int> showMessage;

    public SubassemblyTool(Selection selection, Action<string, Color, int> showMessage)
    {
        this.selection = selection;
        this.showMessage = showMessage;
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
        var created = grid == null ? null : Subassemblies.Create(grid, selection.Blocks);
        if (created == null)
        {
            showMessage("Select blocks of one grid to make a subassembly", Color.OrangeRed, 2500);
            return;
        }

        selection.Touch();
        showMessage($"Made {created.Name} of {Counts.Blocks(Subassemblies.Blocks(grid, created).Count)}: it acts as one block (double click opens it)", Theme.Accent, 4000);
    }

    /// <summary>Breaks up the subassemblies the selection holds completely.</summary>
    public void BreakUp()
    {
        var grid = SelectionGrid;
        var whole = grid == null ? null : Subassemblies.WholeIn(selection, grid);
        if (whole == null || whole.Count == 0)
        {
            showMessage("No subassembly selected", Color.OrangeRed, 2500);
            return;
        }

        Subassemblies.Dissolve(grid, whole);
        selection.Touch();
        showMessage(whole.Count == 1 ? $"Broke up {whole[0].Name}" : $"Broke up {whole.Count} subassemblies", Theme.Accent, 2500);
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
        if (parent?.Id != Subassemblies.Opened?.Id || (parent != null && Subassemblies.OpenedGrid != grid))
        {
            Subassemblies.Open(grid, parent);
            selection.Set(blocks);
            return;
        }

        selection.Apply(blocks, Selection.ModeFromKeys(MyInput.Static));
    }

    /// <summary>Opens the subassembly, to work on its blocks, with nothing selected.</summary>
    public void Open(MyCubeGrid grid, Subassembly subassembly)
    {
        Subassemblies.Open(grid, subassembly);
        selection.Clear();
        showMessage($"Opened {subassembly.Name}: its blocks are picked one by one, new blocks join it (Esc closes it)", Theme.Subassembly, 3500);
    }

    /// <summary>Closes the opened subassembly, going up one level, and selects it. False if none was open.</summary>
    public bool CloseOne()
    {
        var opened = Subassemblies.Opened;
        var grid = Subassemblies.OpenedGrid;
        if (!Subassemblies.CloseOne())
            return false;

        var blocks = Subassemblies.Blocks(grid, opened);
        if (blocks.Count > 0)
            selection.Set(blocks);
        return true;
    }

    /// <summary>
    /// A box around each subassembly the selection holds completely and around the opened one, and with a block in
    /// hand, what a right click would remove.
    /// </summary>
    public void Draw()
    {
        WholeSubassemblyRemoval.Draw();

        if (Subassemblies.Opened is { } opened)
        {
            if (openedBox.Version != Subassemblies.Version)
            {
                var blocks = Subassemblies.Blocks(Subassemblies.OpenedGrid, opened);
                openedBox = (Subassemblies.Version, blocks.Count > 0 ? CellBox.Of(blocks) : (BoundingBoxI?)null);
            }

            if (openedBox.Box is { } box)
                Overlay.DrawOpenedBox(Subassemblies.OpenedGrid, box);
        }

        if (boxesSelection != selection.Version || boxesSubassemblies != Subassemblies.Version || selectedBoxes.Any(box => box.Grid.MarkedForClose))
        {
            boxesSelection = selection.Version;
            boxesSubassemblies = Subassemblies.Version;
            selectedBoxes.Clear();
            foreach (var grid in selection.Blocks.Select(block => block.CubeGrid).Distinct().ToList())
            {
                if (selection.ContainsGrid(grid))
                    continue;

                foreach (var subassembly in Subassemblies.WholeIn(selection, grid))
                    selectedBoxes.Add((grid, CellBox.Of(Subassemblies.Blocks(grid, subassembly))));
            }
        }

        foreach (var (grid, box) in selectedBoxes)
            Overlay.DrawCellBox(grid, box);
    }

    // The boxes Draw draws around selected subassemblies, worked out again when the selection or the subassemblies change
    private readonly List<(MyCubeGrid Grid, BoundingBoxI Box)> selectedBoxes = new List<(MyCubeGrid, BoundingBoxI)>();
    private int boxesSelection = -1;
    private int boxesSubassemblies = -1;
    private (int Version, BoundingBoxI? Box) openedBox = (-1, null);

}
