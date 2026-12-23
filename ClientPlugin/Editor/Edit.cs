using System;
using System.Collections.Generic;
using System.IO;
using ClientPlugin.Multiplayer;
using Sandbox.Game.Entities.Cube;

namespace ClientPlugin.Editor;

/// <summary>How an edit went.</summary>
public sealed class EditResult
{
    public bool Ok { get; set; } = true;

    /// <summary>What to tell the user, null to leave that to the tool.</summary>
    public string Message { get; set; }

    /// <summary>How many blocks were changed or made.</summary>
    public int Count { get; set; }

    /// <summary>The symmetric copies that came along.</summary>
    public int Symmetric { get; set; }

    /// <summary>The copies that didn't fit and were left out.</summary>
    public int Skipped { get; set; }

    /// <summary>The blocks to select afterwards, null for none.</summary>
    public List<MySlimBlock> Blocks { get; set; }

    public static EditResult Failed(string message) => new EditResult { Ok = false, Message = message };
}

/// <summary>
/// Something a tool does to the world's grids, which can be sent to the host when the world is another player's
/// (<see cref="Edits"/>). An edit names its blocks by grid and cell on the way, so <see cref="Run"/> must expect blocks
/// to have changed since it was asked for when it isn't <see cref="Acting.IsLocal"/>.
/// </summary>
public abstract class Edit
{
    /// <summary>Makes the edit, where the world's grids are. <paramref name="done"/> is called once, at once or later.</summary>
    public abstract void Run(Action<EditResult> done);

    /// <summary>
    /// On a guest, right before the edit is sent: shows what can be shown without the host. Returns what to do when the
    /// host has answered, null for nothing.
    /// </summary>
    public virtual Action Foresee() => null;

    public abstract void Write(BinaryWriter writer);

    public abstract void Read(BinaryReader reader);
}

/// <summary>Makes the tools' edits: here in this player's world, by the host in another player's.</summary>
public static class Edits
{
    /// <summary>Edits are made by the host and take a moment.</summary>
    public static bool TakeTime => SharedWorld.IsGuest;

    /// <param name="done">Called when the edit is made or has failed, null if it doesn't matter.</param>
    public static void Do(Edit edit, Action<EditResult> done = null)
    {
        if (SharedWorld.IsGuest)
        {
            UndoHistory.BeforeRequest();
            var answered = edit.Foresee();
            EditRequests.Send(edit, answered == null ? done : result =>
            {
                answered();
                done?.Invoke(result);
            });
            return;
        }

        edit.Run(result => done?.Invoke(result));
        GridSync.Flush();
    }
}
