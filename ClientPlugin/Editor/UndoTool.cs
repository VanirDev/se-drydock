using System;
using ClientPlugin.UI;
using VRage.Input;
using VRageMath;

namespace ClientPlugin.Editor;

/// <summary>
/// Undo and redo from the keys (Ctrl + Z, Ctrl + Y or Ctrl + Shift + Z) and the toolbar. The history puts the
/// selection back too, and selection changes are steps of their own (UndoHistory.Selection.cs).
/// </summary>
public sealed class UndoTool
{
    private readonly Selection selection;
    private readonly Action<string, Color, int> showMessage;
    private readonly Func<bool> cancelWaiting;
    private readonly Action dropTransientState;

    /// <param name="cancelWaiting">Drops a move that waits, true if there was one: the first Ctrl + Z does only that, like Esc.</param>
    /// <param name="dropTransientState">Drops what would be left over things an undo changes under it (previews, drags).</param>
    public UndoTool(Selection selection, Action<string, Color, int> showMessage, Func<bool> cancelWaiting, Action dropTransientState)
    {
        this.selection = selection;
        this.showMessage = showMessage;
        this.cancelWaiting = cancelWaiting;
        this.dropTransientState = dropTransientState;
    }

    public string UndoHint => UndoHistory.NextUndo is { } name ? $"Undo {name} (Ctrl + Z)" : "Nothing to undo (Ctrl + Z)";

    public string RedoHint => UndoHistory.NextRedo is { } name ? $"Redo {name} (Ctrl + Y)" : "Nothing to redo (Ctrl + Y)";

    public bool CanRedo => UndoHistory.NextRedo != null;

    /// <summary>Ctrl + Z, Ctrl + Y and Ctrl + Shift + Z. True if one of them was pressed.</summary>
    public bool HandleKeys(IMyInput input)
    {
        if (!input.IsAnyCtrlKeyPressed() || input.IsAnyAltKeyPressed())
            return false;

        if (input.IsNewKeyPressed(MyKeys.Z))
        {
            Apply(!input.IsAnyShiftKeyPressed());
            return true;
        }

        if (input.IsNewKeyPressed(MyKeys.Y) && !input.IsAnyShiftKeyPressed())
        {
            Apply(false);
            return true;
        }

        return false;
    }

    public void Undo() => Apply(true);

    public void Redo() => Apply(false);

    private void Apply(bool undo)
    {
        if (undo && cancelWaiting())
            return;

        dropTransientState();
        var done = undo ? UndoHistory.Undo(out var text) : UndoHistory.Redo(out text);
        showMessage(text, done ? Theme.Accent : Color.OrangeRed, done ? 2500 : 5000);

        selection.Prune();
        selection.Touch();
    }
}
