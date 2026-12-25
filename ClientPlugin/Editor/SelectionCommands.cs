using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using ClientPlugin.UI;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Cube;
using Sandbox.Graphics.GUI;
using VRageMath;

namespace ClientPlugin.Editor;

/// <summary>What can be done to the selection as a whole: remove it, paint it, select everything.</summary>
public sealed class SelectionCommands
{
    private readonly Selection selection;
    private readonly Action<string, Color, int> showMessage;
    private readonly Action dropTransientState;
    private readonly NonFunctionalFilter filter;

    /// <param name="dropTransientState">Called right before the blocks change: drops previews that would be recorded with them.</param>
    public SelectionCommands(Selection selection, Action<string, Color, int> showMessage, Action dropTransientState, NonFunctionalFilter filter)
    {
        this.selection = selection;
        this.showMessage = showMessage;
        this.dropTransientState = dropTransientState;
        this.filter = filter;
    }

    /// <summary>Removes the selected blocks, after asking when that is a lot of blocks or a whole grid.</summary>
    public void RequestDelete() => RequestRemove("Delete", removed => showMessage($"Removed {Counts.Blocks(removed)}", Theme.Accent, 2500));

    /// <summary>Removes the selected blocks after they were copied (Ctrl + X), the same way.</summary>
    /// <param name="removed">Called with the number of blocks removed once they are gone, not when No keeps them.</param>
    public void RequestCut(Action<int> removed) => RequestRemove("Cut", removed);

    /// <param name="verb">Names the undo step.</param>
    /// <param name="removed">Called with the number of blocks removed once they are gone.</param>
    private void RequestRemove(string verb, Action<int> removed)
    {
        var byGrid = ByGrid();
        if (byGrid.Count == 0)
            return;

        var total = byGrid.Sum(pair => pair.Value.Count);
        var wholeGrids = byGrid.Where(pair => pair.Value.Count >= pair.Key.BlocksCount).Select(pair => pair.Key.DisplayName).ToList();
        if (total < 100 && wholeGrids.Count == 0)
        {
            Delete(byGrid, verb, removed);
            return;
        }

        var text = new StringBuilder($"Remove {Counts.Blocks(total)}?");
        if (wholeGrids.Count > 0)
            text.Append($"\n\nThis removes every block of {string.Join(", ", wholeGrids)}, so the grid will be gone.");

        // No has the focus, so Enter doesn't remove a whole ship
        MyGuiSandbox.AddScreen(MyGuiSandbox.CreateMessageBox(MyMessageBoxStyleEnum.Info, MyMessageBoxButtonsType.YES_NO, text,
            new StringBuilder("Remove blocks"), callback: result =>
            {
                if (result == MyGuiScreenMessageBox.ResultEnum.YES)
                    Delete(ByGrid(), verb, removed);
            }, focusedResult: MyGuiScreenMessageBox.ResultEnum.NO));
    }

    /// <summary>
    /// Removes the blocks as one undo step. Not through the block builder's removal, which drops inventories into
    /// space: an undo brings the blocks back with what they held.
    /// </summary>
    private void Delete(Dictionary<MyCubeGrid, List<MySlimBlock>> byGrid, string verb, Action<int> onRemoved)
    {
        dropTransientState();
        UndoHistory.Label($"{verb} {Counts.Blocks(byGrid.Sum(pair => pair.Value.Count))}");
        var removed = 0;
        foreach (var pair in byGrid)
        {
            var grid = pair.Key;
            foreach (var block in pair.Value)
            {
                if (grid.MarkedForClose || grid.GetCubeBlock(block.Min) != block)
                    continue;

                grid.RemoveBlock(block, updatePhysics: true);
                removed++;
            }
        }

        // The removed blocks leave the selection in the same step
        using (UndoHistory.OperationSelection())
            selection.Clear();
        UndoHistory.Commit();
        onRemoved(removed);
    }

    /// <summary>The selected blocks with their symmetric copies (symmetry mode), per grid.</summary>
    private Dictionary<MyCubeGrid, List<MySlimBlock>> ByGrid() =>
        selection.Symmetric().All.GroupBy(block => block.CubeGrid).ToDictionary(group => group.Key, group => group.ToList());

    /// <summary>Paints the selection with the colour and skin from the colour picker, as one undo step.</summary>
    public void Paint()
    {
        if (selection.IsEmpty)
            return;

        dropTransientState();
        UndoHistory.Label($"Paint {Counts.Blocks(selection.Count)}");
        var painted = Painter.Paint(selection.Symmetric().All);
        UndoHistory.Commit();
        if (painted < 0)
            showMessage("The colour picker applies neither colour nor skin", Color.OrangeRed, 2500);
        else if (painted == 0)
            showMessage("The selection has that colour and skin already", Theme.Accent, 2500);
        else
            showMessage($"Painted {Counts.Blocks(painted)}", Theme.Accent, 2500);
    }

    /// <summary>
    /// Selects all blocks of the grids, those in the opened subassembly on its grid, but not the ones the Overlays menu
    /// fades or hides.
    /// </summary>
    public void SelectAll(IEnumerable<MyCubeGrid> grids)
    {
        selection.Set(grids.SelectMany(grid => grid.GetBlocks()).Where(block => SubassemblyScope.IsInside(block) && !filter.Filters(block)).ToList());
        showMessage($"Selected {Counts.Blocks(selection.Count)}", Theme.Accent, 2500);
    }
}
