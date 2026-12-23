using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using ClientPlugin.Multiplayer;
using Sandbox.Game.Entities;
using Sandbox.Game.Multiplayer;
using VRageMath;

namespace ClientPlugin.Editor;

/// <summary>
/// The histories of a shared world. Each player undoes and redoes only their own changes. The host records everyone's
/// and undoes them; a guest has the names of its own steps, with its selection steps in between.
/// </summary>
public static partial class UndoHistory
{
    private static long lastId;

    // A guest's selection when it asked the host for an edit: the selection before the step that comes of it
    private static List<(long Grid, Vector3I Min, string Subtype)> selectionAtRequest;
    private static double requestedAt;

    // A step that comes later than this isn't of the last request
    private const double RequestSeconds = 15;

    // Who last changed the grids
    private static ulong lastAuthor;

    /// <summary>Who made the last change to the grids, if it was another player, otherwise null.</summary>
    public static string LastOther => SharedWorld.IsShared && lastAuthor != 0 && lastAuthor != Sync.MyId ? SharedWorld.NameOf(lastAuthor) : null;

    /// <summary>A guest is about to ask the host for an edit.</summary>
    internal static void BeforeRequest()
    {
        selectionAtRequest = CurrentSelection();
        requestedAt = Presence.Now;
    }

    /// <summary>The player left: their step is over.</summary>
    internal static void Left(ulong player)
    {
        if (!Authors.TryGetValue(player, out var author))
            return;

        author.Held = 0;
        using (Acting.As(player))
            Commit();
        Authors.Remove(player);
    }

    /// <summary>
    /// Whose a grid is that just appeared, on the host. A paste or the first block of a new grid lands some frames after
    /// it was asked for: it belongs to who waits for a paste, or to who built its first block.
    /// </summary>
    private static ulong AuthorOfNew(MyCubeGrid grid)
    {
        if (!SharedWorld.IsHost || !Acting.IsLocal)
            return Acting.Current;

        foreach (var pair in Authors)
        {
            if (pair.Value.Capture?.IsAwaiting == true)
                return pair.Key;
        }

        var builder = grid.GetBlocks().FirstOrDefault()?.BuiltBy ?? 0;
        var player = builder == 0 ? 0 : Sync.Players.TryGetSteamId(builder);
        return player != 0 && SharedWorld.Find(player) != null ? player : Acting.Current;
    }

    /// <summary>Whose step a grid going away belongs to, on the host: the game closes a grid some time after its last block was removed.</summary>
    private static ulong AuthorOfChanged(MyCubeGrid grid)
    {
        if (!SharedWorld.IsHost || !Acting.IsLocal)
            return Acting.Current;

        foreach (var pair in Authors)
        {
            if (pair.Value.Capture?.Changes(grid) == true)
                return pair.Key;
        }

        return Acting.Current;
    }

    /// <summary>
    /// Until disposed, changes go to the player whose step changed the grid. For a grid merging into another, which the
    /// game does on its own some frames after the grid was made.
    /// </summary>
    internal static Acting.Scope AsAuthorOf(MyCubeGrid grid) => Acting.As(AuthorOfChanged(grid));

    #region Host

    internal static void ReadRedoCleared(BinaryReader reader, ulong player)
    {
        var ids = new HashSet<long>();
        for (var count = reader.ReadCount(); count > 0; count--)
            ids.Add(reader.ReadInt64());
        TimelineOf(player).Redo.RemoveAll(step => ids.Contains(step.Id));
    }

    private static void SendAdded(Step step)
    {
        GridSync.Flush();
        lastAuthor = Acting.Current;
        Channel.SendToOthers(MessageKind.StepAdded, writer =>
        {
            writer.Write(lastAuthor);
            WriteStep(writer, step);
        });
    }

    private static void SendApplied(Step step, bool undo, bool kept)
    {
        if (!SharedWorld.IsHost)
            return;

        GridSync.Flush();
        lastAuthor = Acting.Current;
        Channel.SendToOthers(MessageKind.StepApplied, writer =>
        {
            writer.Write(lastAuthor);
            WriteStep(writer, step);
            writer.Write(undo);
            writer.Write(kept);
            WriteRenumbered(writer);
        });
    }

    /// <summary>The player's own history, for when they join again.</summary>
    internal static void WriteHistory(BinaryWriter writer, ulong player)
    {
        var timeline = TimelineOf(player);
        foreach (var steps in new[] { timeline.Undo, timeline.Redo })
        {
            writer.WriteNumber(steps.Count);
            foreach (var step in steps)
                WriteStep(writer, step);
        }

        WriteRenumbered(writer);
    }

    private static void WriteStep(BinaryWriter writer, Step step)
    {
        writer.Write(step.Id);
        writer.Write(step.Name);
    }

    private static void WriteRenumbered(BinaryWriter writer)
    {
        writer.WriteNumber(RenumberedGrids.Count);
        foreach (var pair in RenumberedGrids)
        {
            writer.Write(pair.Key);
            writer.Write(pair.Value);
        }
    }

    /// <summary>
    /// Undoes or redoes what is still as the step left it. The step then has just what was done, so that applying it the
    /// other way gives back exactly the grids of this moment.
    /// </summary>
    private static void ApplyAmongOthers(Step step, bool undo, Outcome outcome)
    {
        var grids = step.Records.Select(record => record.GridId).Distinct().Where(id => FindGrid(id) != null).ToList();
        var before = grids.ToDictionary(id => id, id => SubassembliesOf(FindGrid(id)));

        var done = new List<Record>();
        var ordered = undo ? Enumerable.Reverse(step.Records) : step.Records;
        foreach (var record in ordered.Where(record => record is not SubassemblyRecord))
        {
            if (Apply(record, step, undo, outcome) is { } part)
                done.Add(part);
        }

        if (undo)
            done.Reverse();

        // Subassemblies hold blocks, so they come after those
        foreach (var record in step.Records.OfType<SubassemblyRecord>())
            Apply(record, step, undo, outcome);

        foreach (var id in grids)
        {
            if (FindGrid(id) is not { } grid)
                continue;

            var after = SubassembliesOf(grid);
            if (!Subassemblies.AreSame(before[id], after))
                done.Add(undo ? new SubassemblyRecord(id, after, before[id]) : new SubassemblyRecord(id, before[id], after));
        }

        step.Records.Clear();
        step.Records.AddRange(done);
    }

    private static string SubassembliesOf(MyCubeGrid grid)
    {
        Subassemblies.DropMissing(grid);
        return Subassemblies.Snapshot(grid);
    }

    #endregion

    #region Guest

    private static void SendRedoCleared(List<long> ids)
    {
        if (ids.Count == 0)
            return;

        Channel.SendToHost(MessageKind.RedoCleared, writer =>
        {
            writer.WriteNumber(ids.Count);
            ids.ForEach(writer.Write);
        });
    }

    private static Step ReadStep(BinaryReader reader) => new Step(null, new List<Record>())
    {
        Id = reader.ReadInt64(),
        Name = reader.ReadString(),
    };

    private static void ReadRenumbered(BinaryReader reader)
    {
        RenumberedGrids.Clear();
        var count = reader.ReadCount();
        for (var i = 0; i < count; i++)
        {
            var from = reader.ReadInt64();
            RenumberedGrids[from] = reader.ReadInt64();
        }
    }

    /// <summary>This player's history from when they were in the world before.</summary>
    internal static void ReadHistory(BinaryReader reader)
    {
        Clear();
        foreach (var steps in new[] { Own.Undo, Own.Redo })
        {
            var count = reader.ReadCount();
            for (var i = 0; i < count; i++)
                steps.Add(ReadStep(reader));
        }

        ReadRenumbered(reader);
    }

    internal static void ReadAdded(BinaryReader reader)
    {
        lastAuthor = reader.ReadUInt64();
        var step = ReadStep(reader);
        if (lastAuthor != Sync.MyId)
            return;

        step.SelectionBefore = (Presence.Now - requestedAt < RequestSeconds ? selectionAtRequest : null) ?? CurrentSelection();
        step.SelectionAfter = CurrentSelection();
        selectionAtRequest = null;
        Append(Own, step);
    }

    internal static void ReadApplied(BinaryReader reader)
    {
        lastAuthor = reader.ReadUInt64();
        var applied = ReadStep(reader);
        var undo = reader.ReadBoolean();
        var kept = reader.ReadBoolean();
        ReadRenumbered(reader);
        if (lastAuthor != Sync.MyId)
            return;

        // Selecting something while the host redid the step has taken it from the steps to redo
        var from = undo ? Own.Undo : Own.Redo;
        var step = from.FindLast(other => other.Id == applied.Id);
        if (step == null)
            from.Add(step = applied);

        Shift(Own, step, undo, kept);
        if (!kept)
            return;

        using (Suppress())
            RestoreSelection(step, undo);
    }

    #endregion
}
