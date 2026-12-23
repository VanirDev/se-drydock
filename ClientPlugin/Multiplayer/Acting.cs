using System;
using ClientPlugin.Editor;
using Sandbox.Game.Entities;
using Sandbox.Game.Multiplayer;
using VRage.Network;

namespace ClientPlugin.Multiplayer;

/// <summary>
/// Whose edits the host is making. Changes to grids are this player's own unless they are made inside
/// <see cref="As"/>: then they go into that player's undo step, and symmetric copies and subassemblies follow that
/// player's mirror mode and opened subassembly.
/// </summary>
public static class Acting
{
    private static ulong other;

    // This player's own mirror mode and opened subassembly, while edits are made for someone else
    private static (bool MirrorMode, (MyCubeGrid Grid, Guid Id) Opened) own;

    /// <summary>The player whose edits are being made. 0 in an offline world.</summary>
    public static ulong Current => other != 0 ? other : SharedWorld.IsShared ? Sync.MyId : 0;

    /// <summary>The edits are this player's own.</summary>
    public static bool IsLocal => other == 0;

    /// <summary>The editor of the player whose edits are being made is open.</summary>
    public static bool HasEditorOpen => IsLocal ? EditSession.IsOpenHere : SharedWorld.Find(other)?.State.EditorOpen == true;

    /// <summary>Until disposed, edits are made for the player.</summary>
    public static Scope As(ulong player)
    {
        var scope = new Scope(other);
        Switch(SharedWorld.IsShared && player != Sync.MyId ? player : 0);
        return scope;
    }

    /// <summary>For one of the game's own requests the host is handling: for the player who sent it.</summary>
    public static Scope AsSender()
    {
        if (!SharedWorld.IsHost)
            return new Scope(other);

        var context = MyEventContext.Current;
        var sender = context.IsLocallyInvoked || context.Sender.Value == 0 ? Current : context.Sender.Value;
        UndoHistory.TurnTo(sender);
        return As(sender);
    }

    private static void Switch(ulong next)
    {
        if (next == other)
            return;

        if (other == 0)
            own = (Symmetry.MirrorMode, SubassemblyScope.State);

        other = next;
        if (next == 0)
        {
            Symmetry.MirrorMode = own.MirrorMode;
            SubassemblyScope.Restore(own.Opened);
            return;
        }

        var state = SharedWorld.Find(next)?.State ?? default;
        Symmetry.MirrorMode = state.EditorOpen && state.MirrorMode;
        SubassemblyScope.Swap(state.EditorOpen ? state.OpenedGrid : 0, state.Opened);
    }

    public readonly struct Scope : IDisposable
    {
        private readonly ulong before;

        internal Scope(ulong before) => this.before = before;

        public void Dispose() => Switch(before);
    }
}
