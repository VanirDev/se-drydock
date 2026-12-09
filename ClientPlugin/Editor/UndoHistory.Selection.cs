using System.Collections.Generic;
using System.Linq;
using Sandbox.Game.Entities.Cube;
using VRage.Input;
using VRageMath;

namespace ClientPlugin.Editor;

/// <summary>
/// The selection in the history. Every step keeps the selection from before it and after it, by grid, cell and block
/// type, so undo and redo bring it back with the grids. A selection change on its own (a click, a box, Ctrl + A, a
/// grid picked in the panel) is a step of its own; a selection an operation makes (what a paste, move or copy
/// selects) belongs to that operation's step. A drag that keeps changing the selection (a face of the selection box)
/// is one step.
/// </summary>
public static partial class UndoHistory
{
    // The editor's selection while the editor is open
    private static Selection trackedSelection;

    // Counted in Update, to tell a selection made right after a step was pushed (by the same operation)
    private static int frame;
    private static int pushedFrame = int.MinValue;

    /// <summary>The selection whose changes the history records, null when the editor closes.</summary>
    public static void Track(Selection selection)
    {
        if (trackedSelection != null)
            trackedSelection.Changed -= OnSelectionChanged;

        trackedSelection = selection;
        if (selection != null)
            selection.Changed += OnSelectionChanged;
    }

    /// <summary>The blocks, as the history finds them again: grid, min cell and block type.</summary>
    private static List<(long Grid, Vector3I Min, string Subtype)> Snapshot(IEnumerable<MySlimBlock> blocks) =>
        blocks.Where(block => block?.CubeGrid != null).Select(block => (block.CubeGrid.EntityId, block.Min, block.BlockDefinition.Id.SubtypeName)).ToList();

    /// <summary>The tracked selection now, null without one.</summary>
    private static List<(long Grid, Vector3I Min, string Subtype)> CurrentSelection() =>
        trackedSelection == null ? null : Snapshot(trackedSelection.Blocks);

    private static void OnSelectionChanged(IReadOnlyCollection<MySlimBlock> before, IReadOnlyCollection<MySlimBlock> after)
    {
        // Undo and redo put selections back while recording is suppressed
        if (!IsRecording)
            return;

        // The step being recorded (blocks removed and the selection cleared): it ends with this selection
        if (capture != null)
        {
            capture.SelectionAfter = Snapshot(after);
            return;
        }

        // A step just pushed: the selection its operation made goes with it
        var last = UndoSteps.Count > 0 ? UndoSteps[UndoSteps.Count - 1] : null;
        if (last != null && !last.SelectsOnly && frame - pushedFrame <= 1)
        {
            last.SelectionAfter = Snapshot(after);
            return;
        }

        // A drag that keeps changing the selection stays one step
        var input = MyInput.Static;
        var dragging = input.IsLeftMousePressed() && !input.IsNewLeftMousePressed();
        if (last != null && last.SelectsOnly && last.Dragged && dragging && RedoSteps.Count == 0)
        {
            last.SelectionAfter = Snapshot(after);
            last.Name = SelectionName(after.Count);
            return;
        }

        Push(new Step(SelectionName(after.Count), new List<Record>())
        {
            SelectionBefore = Snapshot(before),
            SelectionAfter = Snapshot(after),
            SelectsOnly = true,
            Dragged = input.IsLeftMousePressed(),
        });
    }

    private static string SelectionName(int count) => count == 0 ? "Deselect all" : $"Select {Counts.Blocks(count)}";

    /// <summary>
    /// Puts back the selection a step had before it (undo) or after it (redo). False if the step has none, or the
    /// editor isn't open.
    /// </summary>
    private static bool RestoreSelection(Step step, bool undo)
    {
        var saved = undo ? step.SelectionBefore : step.SelectionAfter;
        if (saved == null || trackedSelection == null)
            return false;

        RestoreSelection(Live(saved));
        return true;
    }

    /// <summary>Selects the blocks. Call it while recording is suppressed, so it isn't a step of its own.</summary>
    private static void RestoreSelection(List<MySlimBlock> blocks) => trackedSelection?.Set(blocks);
}
