using ClientPlugin.Multiplayer;

namespace ClientPlugin.Editor;

/// <summary>
/// What goes on in the world while someone edits it: the undo history records every change, and grids stay in one
/// piece (<see cref="HeldSplits"/>). In a shared world the host does this as long as anyone's editor is open, also
/// with its own closed. A guest's history follows the host's.
/// </summary>
public static class EditSession
{
    /// <summary>This player's editor is open.</summary>
    public static bool IsOpenHere { get; private set; }

    /// <summary>Someone else's editor is open in a world this player hosts.</summary>
    public static bool OthersEdit
    {
        get
        {
            if (!SharedWorld.IsHost)
                return false;

            foreach (var peer in SharedWorld.Peers)
            {
                if (peer != SharedWorld.Me && peer.State.EditorOpen)
                    return true;
            }

            return false;
        }
    }

    public static void Open()
    {
        IsOpenHere = true;
        Refresh();
    }

    public static void Close(bool unloading)
    {
        IsOpenHere = false;
        Refresh(unloading);
    }

    /// <summary>Starts or stops recording and holding splits back, after someone opened or closed their editor.</summary>
    public static void Refresh(bool unloading = false)
    {
        var editing = IsOpenHere || (OthersEdit && !unloading);
        UndoHistory.Recording = editing;
        if (SharedWorld.IsGuest || editing == HeldSplits.AreHeld)
            return;

        if (editing)
            HeldSplits.Begin();
        else
            HeldSplits.End(unloading);
    }

    /// <summary>Once per frame: what the open editor does for the history, when only others have theirs open.</summary>
    public static void Update()
    {
        if (IsOpenHere || !UndoHistory.Recording)
            return;

        UndoHistory.Update();
        CopyPaste.Update();
    }
}
