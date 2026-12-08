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
    // A large subassembly is shown by its box alone
    private const int MaxHoverOutlines = 400;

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
        showMessage($"Made {created.Name} of {Counts.Blocks(created.Members.Count)}: it is selected, moved and copied as one (Alt + click picks a single block)", Theme.Accent, 4000);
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

    /// <summary>A subassembly picked in the grids panel: its blocks are selected (Shift adds, Ctrl toggles).</summary>
    public void Select(MyCubeGrid grid, Subassembly subassembly)
    {
        var blocks = Subassemblies.Blocks(grid, subassembly);
        if (blocks.Count > 0)
            selection.Apply(blocks, Selection.ModeFromKeys(MyInput.Static));
    }

    /// <summary>
    /// A box around each subassembly the selection holds completely, and with a block in hand, all of the
    /// subassembly a right click would remove whole.
    /// </summary>
    public void Draw()
    {
        WholeSubassemblyRemoval.Draw();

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

    /// <summary>
    /// The hovered block's whole subassembly lit up, with its box. False if the block is in none, or
    /// <paramref name="single"/> (Alt) picks single blocks.
    /// </summary>
    public static bool DrawHover(MySlimBlock block, bool single)
    {
        var subassembly = single ? null : Subassemblies.Find(block);
        if (subassembly == null)
            return false;

        var members = Subassemblies.Blocks(block.CubeGrid, subassembly);
        foreach (var member in members.Take(MaxHoverOutlines))
            Overlay.DrawHoverHighlight(member);
        Overlay.DrawCellBox(block.CubeGrid, CellBox.Of(members));
        return true;
    }
}
