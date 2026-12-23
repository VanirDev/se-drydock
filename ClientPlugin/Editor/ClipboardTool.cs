using System;
using System.Collections.Generic;
using ClientPlugin.UI;
using Sandbox.Game.Entities.Cube;
using VRage.Input;
using VRageMath;

namespace ClientPlugin.Editor;

/// <summary>
/// Copy, cut and paste:
/// <list type="bullet">
/// <item>Ctrl + C copies the selection into the game's clipboard. (A Ctrl + drag of the Move or Rotate gizmo drags a
/// copy instead, see <see cref="TransformTool"/>.)</item>
/// <item>Ctrl + X copies the selection, removes it, and shows the paste preview at the mouse.</item>
/// <item>Ctrl + V shows the paste preview of what was copied last; what a paste places is selected.</item>
/// </list>
/// </summary>
public sealed class ClipboardTool
{
    private readonly Selection selection;
    private readonly TransformTool transform;
    private readonly SelectionCommands commands;
    private readonly Func<MySlimBlock> blockUnderCursor;
    private readonly Func<Vector3D> viewPosition;
    private readonly Action<string, Color, int> showMessage;
    private readonly Action dropTransientState;

    /// <param name="blockUnderCursor">The paste preview hangs from this block when it is selected.</param>
    /// <param name="viewPosition">Where the paste preview is seen from.</param>
    public ClipboardTool(Selection selection, TransformTool transform, SelectionCommands commands, Func<MySlimBlock> blockUnderCursor,
        Func<Vector3D> viewPosition, Action<string, Color, int> showMessage, Action dropTransientState)
    {
        this.dropTransientState = dropTransientState;
        this.selection = selection;
        this.transform = transform;
        this.commands = commands;
        this.blockUnderCursor = blockUnderCursor;
        this.viewPosition = viewPosition;
        this.showMessage = showMessage;
    }

    public void Open() => CopyPaste.Pasted += OnPasted;

    public void Close()
    {
        CopyPaste.Pasted -= OnPasted;
        CopyPaste.Close();
    }

    /// <summary>Ctrl + C, X and V, also while a block is in hand or a move waits (which they drop). True if one was pressed.</summary>
    public bool HandleKeys(IMyInput input)
    {
        if (!input.IsAnyCtrlKeyPressed() || input.IsAnyShiftKeyPressed() || input.IsAnyAltKeyPressed())
            return false;

        if (input.IsNewKeyPressed(MyKeys.C))
        {
            CopyOnly();
            return true;
        }

        if (input.IsNewKeyPressed(MyKeys.X))
        {
            transform.Close();
            if (Copy())
                commands.RequestCut(OnCut);
            return true;
        }

        if (input.IsNewKeyPressed(MyKeys.V))
        {
            transform.Close();
            Paste();
            return true;
        }

        return false;
    }

    /// <summary>Copies the selection, for Ctrl + V to paste it with the mouse.</summary>
    public void CopyOnly()
    {
        if (Copy())
            showMessage($"Copied {Counts.Blocks(selection.Count)}. Ctrl + V to paste", Theme.Accent, 2500);
    }

    /// <summary>Copies the selection, hanging from the selected block under the cursor if there is one.</summary>
    private bool Copy()
    {
        if (selection.IsEmpty)
        {
            showMessage("Select blocks to copy first", Color.OrangeRed, 2500);
            return false;
        }

        // Previews (the paint tool's colours) must not be copied
        dropTransientState();
        BlockInHand.PutAway();
        return CopyPaste.Copy(selection, blockUnderCursor(), viewPosition());
    }

    /// <summary>
    /// The cut blocks are gone: shows the paste preview of them. Not before, as removing the blocks drops the preview
    /// (and the dialog for many blocks leaves it up over them while it asks). The preview's anchor was worked out when
    /// copying, so it doesn't move with the blocks gone.
    /// </summary>
    private void OnCut(int removed)
    {
        var text = $"Cut {Counts.Blocks(removed)}";
        if (CopyPaste.StartPaste())
            text += ". Click to paste, Esc to stop";
        showMessage(text, Theme.Accent, 2500);
    }

    private void Paste()
    {
        if (!CopyPaste.HasCopy)
        {
            showMessage("Nothing copied yet", Color.OrangeRed, 2500);
            return;
        }

        BlockInHand.PutAway();
        if (CopyPaste.StartPaste())
            showMessage("Click to paste, Esc to stop", Theme.Accent, 2500);
    }

    /// <summary>A paste selects the blocks it placed.</summary>
    private void OnPasted(CopyPaste.PasteResult result)
    {
        if (result.Blocks.Count == 0)
            return;

        using (UndoHistory.OperationSelection())
            selection.Set(result.Blocks);
        var text = $"Pasted and selected {Counts.Blocks(result.Blocks.Count - result.Symmetric)}";
        if (result.Symmetric > 0)
            text += $", and {result.Symmetric} symmetric";
        if (result.Skipped > 0)
            text += $" ({Counts.Blocks(result.Skipped)} of the symmetric copy didn't fit)";
        showMessage(text, result.Skipped > 0 ? Theme.Warning : Theme.Accent, result.Skipped > 0 ? 4000 : 2500);
    }
}
