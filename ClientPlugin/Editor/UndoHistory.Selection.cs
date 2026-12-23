using System;
using System.Collections.Generic;
using System.Linq;
using ClientPlugin.Multiplayer;
using Sandbox.Game.Entities.Cube;
using VRageMath;

namespace ClientPlugin.Editor;

/// <summary>
/// The selection in the history. Every step keeps the selection from before it and after it, by grid, cell and block
/// type, so undo and redo bring it back with the grids. A selection change on its own (a click, a box, Ctrl + A, a
/// grid picked in the panel) is a step of its own. Callers say when it is otherwise: a selection an operation makes
/// (what a paste, move or copy selects, the selection a delete clears) goes with that operation's step
/// (<see cref="OperationSelection"/>), and the changes of one gesture (a drag of a face of the selection box) are one
/// step (<see cref="BeginSelectionGesture"/>).
/// </summary>
public static partial class UndoHistory
{
    // The editor's selection while the editor is open
    private static Selection trackedSelection;

    private static int operationSelections;
    private static bool gestureOpen;

    // The step the open gesture's changes go to, once it made one
    private static Step gestureStep;

    /// <summary>
    /// The selection whose changes the history records, null when the editor closes. When the editor opens, the
    /// selection after the last step comes back, so the history goes on from where it was left.
    /// </summary>
    public static void Track(Selection selection)
    {
        if (trackedSelection != null)
            trackedSelection.Changed -= OnSelectionChanged;

        trackedSelection = selection;
        resuming = null;
        EndSelectionGesture();
        if (selection == null)
            return;

        selection.Changed += OnSelectionChanged;
        if (Own.Undo.LastOrDefault()?.SelectionAfter is { } after)
        {
            using (Suppress())
                RestoreSelection(Live(after));
        }
    }

    /// <summary>
    /// Selection changes made inside the scope are what the operation that just happened selects: the end of the step
    /// being recorded, or with none open, of the step pushed last. For callers that select what they made or moved, or
    /// clear what they removed.
    /// </summary>
    public static OperationSelectionScope OperationSelection()
    {
        operationSelections++;
        return new OperationSelectionScope();
    }

    public readonly struct OperationSelectionScope : IDisposable
    {
        public void Dispose() => operationSelections--;
    }

    /// <summary>Selection changes from here to <see cref="EndSelectionGesture"/> are one step, however many there are.</summary>
    public static void BeginSelectionGesture()
    {
        gestureOpen = true;
        gestureStep = null;
    }

    public static void EndSelectionGesture()
    {
        gestureOpen = false;
        gestureStep = null;
    }

    /// <summary>The blocks, as the history finds them again: grid, min cell and block type.</summary>
    private static List<(long Grid, Vector3I Min, string Subtype)> Snapshot(IEnumerable<MySlimBlock> blocks) =>
        blocks.Where(block => block?.CubeGrid != null).Select(block => (block.CubeGrid.EntityId, block.Min, block.BlockDefinition.Id.SubtypeName)).ToList();

    /// <summary>The tracked selection now, null without one and for changes made for another player, whose selection is their own.</summary>
    private static List<(long Grid, Vector3I Min, string Subtype)> CurrentSelection() =>
        trackedSelection == null || !Acting.IsLocal ? null : Snapshot(trackedSelection.Blocks);

    private static void OnSelectionChanged(IReadOnlyCollection<MySlimBlock> before, IReadOnlyCollection<MySlimBlock> after)
    {
        // Undo and redo put selections back while recording is suppressed
        if (!IsRecording)
            return;

        resuming = null;
        var last = Own.Undo.LastOrDefault();
        if (operationSelections > 0)
        {
            // A guest may have selected something else before the host answered
            var step = SharedWorld.IsGuest ? Own.Undo.FindLast(other => other.ChangesGrids) : last;
            if (Now.Capture != null)
                Now.Capture.SelectionAfter = Snapshot(after);
            else if (step != null)
                step.SelectionAfter = Snapshot(after);
            return;
        }

        // More of the same gesture, while its step is still the last one
        if (gestureStep != null && gestureStep == last && Own.Redo.Count == 0)
        {
            last.SelectionAfter = Snapshot(after);
            last.Name = SelectionName(after.Count);
            return;
        }

        var selected = new Step(SelectionName(after.Count), new List<Record>())
        {
            SelectionBefore = Snapshot(before),
            SelectionAfter = Snapshot(after),
        };
        Push(selected);
        if (gestureOpen)
            gestureStep = selected;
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

        var live = Live(saved);
        RestoreSelection(live);

        // A grid the step brought back takes a moment to reach a guest
        if (SharedWorld.IsGuest && live.Count < saved.Count)
            resuming = (saved, live.Count, ResumeFrames);
        return true;
    }

    private const int ResumeFrames = 10 * 60;

    // A selection some of whose blocks aren't there yet, how many are, and for how many frames more to look for them
    private static (List<(long Grid, Vector3I Min, string Subtype)> Saved, int Found, int Frames)? resuming;

    /// <summary>Once per frame: selects more of a restored selection as its blocks come, until the user selects something else.</summary>
    private static void ResumeSelection()
    {
        if (resuming is not { } waiting)
            return;

        resuming = waiting.Frames > 0 ? (waiting.Saved, waiting.Found, waiting.Frames - 1) : null;
        if (waiting.Frames % 10 != 0)
            return;

        var live = Live(waiting.Saved);
        if (live.Count <= waiting.Found)
            return;

        using (Suppress())
            RestoreSelection(live);
        resuming = live.Count < waiting.Saved.Count ? (waiting.Saved, live.Count, waiting.Frames) : null;
    }

    /// <summary>Selects the blocks. Call it while recording is suppressed, so it isn't a step of its own.</summary>
    private static void RestoreSelection(List<MySlimBlock> blocks) => trackedSelection?.Set(blocks);
}
