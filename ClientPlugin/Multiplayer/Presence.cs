using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Sandbox.Game.Multiplayer;

namespace ClientPlugin.Multiplayer;

/// <summary>
/// Shows everyone what the others are doing: cursor and camera, selection, and what is not applied yet. Each player
/// tells about their own; the host passes on what the guests tell. None of it changes anything for the others.
/// </summary>
public static class Presence
{
    // Often enough for a cursor to look smooth once it is eased (15 a second), and now and then without a change, as
    // these messages may get lost
    private const int PointerFrames = 4;
    private const int RepeatFrames = 60;

    // The larger messages, which always arrive
    private const int ShapeFrames = 6;

    private static readonly Stopwatch Clock = Stopwatch.StartNew();

    private static PointerState? pointer;
    private static PointerState? sentPointer;
    private static byte pointerNumber;

    private static IReadOnlyList<SelectedPart> selected = Array.Empty<SelectedPart>();
    private static IReadOnlyList<SelectedPart> sentSelected = Array.Empty<SelectedPart>();

    private static PendingShape pending;
    private static PendingShape sentPending;
    private static int frame;

    /// <summary>Seconds, for how long ago something was.</summary>
    public static double Now => Clock.Elapsed.TotalSeconds;

    /// <summary>What this player is doing. Told to the others when it has changed.</summary>
    /// <param name="selection">The same list as long as the selection is the same.</param>
    public static void Show(PointerState? at, IReadOnlyList<SelectedPart> selection, PendingShape about)
    {
        pointer = at;
        selected = selection;
        pending = about;
    }

    /// <summary>The editor closed: the others see nothing of this player any more.</summary>
    public static void Hide() => Show(null, Array.Empty<SelectedPart>(), null);

    /// <summary>Forgets this player's part, when the world unloads. The others' goes with them.</summary>
    public static void Reset()
    {
        Hide();
        sentPointer = null;
        sentSelected = selected;
        sentPending = null;
    }

    public static void Update()
    {
        frame++;
        if (SharedWorld.Me == null || SharedWorld.Peers.Count < 2)
            return;

        if (pointer != sentPointer ? frame % PointerFrames == 0 : pointer != null && frame % RepeatFrames == 0)
        {
            // The last one, that there is no cursor any more, must arrive
            sentPointer = pointer;
            pointerNumber++;
            Tell(MessageKind.Pointer, WritePointer, reliable: pointer == null);
        }

        if (frame % ShapeFrames != 0)
            return;

        if (!ReferenceEquals(selected, sentSelected))
        {
            sentSelected = selected;
            Tell(MessageKind.Selected, WriteSelected);
        }

        if (pending == null ? sentPending != null : !pending.IsSame(sentPending))
        {
            var withBoxes = pending?.HasBlocksOf(sentPending) != true;
            sentPending = pending;
            Tell(MessageKind.Pending, writer => WritePending(writer, withBoxes));
        }
    }

    private static void WritePointer(BinaryWriter writer)
    {
        writer.Write(pointerNumber);
        writer.Write(sentPointer.HasValue);
        sentPointer?.Write(writer);
    }

    private static void WriteSelected(BinaryWriter writer) => WriteSelected(writer, sentSelected);

    private static void WriteSelected(BinaryWriter writer, IReadOnlyList<SelectedPart> parts)
    {
        writer.WriteNumber(parts.Count);
        foreach (var part in parts)
            part.Write(writer);
    }

    private static void WritePending(BinaryWriter writer, bool withBoxes) => WritePending(writer, sentPending, withBoxes);

    private static void WritePending(BinaryWriter writer, PendingShape shape, bool withBoxes)
    {
        writer.Write(shape != null);
        shape?.Write(writer, withBoxes);
    }

    private static void Tell(MessageKind kind, Action<BinaryWriter> write, bool reliable = true)
    {
        if (SharedWorld.IsGuest)
            Channel.SendToHost(kind, write, reliable);
        else
            Channel.SendToOthers(kind, writer => From(Sync.MyId, writer, write), reliable);
    }

    // The host's messages say whose activity it is
    private static void From(ulong author, BinaryWriter writer, Action<BinaryWriter> write)
    {
        writer.Write(author);
        write(writer);
    }

    /// <summary>On the host: tells a player who just joined what everyone is doing.</summary>
    public static void Introduce(ulong player)
    {
        foreach (var peer in SharedWorld.Peers.Where(peer => peer.Id != player))
        {
            var isMe = peer == SharedWorld.Me;
            var parts = isMe ? sentSelected : peer.Activity.Selected;
            var shape = isMe ? sentPending : peer.Activity.Pending;
            if (parts.Count > 0)
                Channel.SendTo(player, MessageKind.Selected, writer => From(peer.Id, writer, body => WriteSelected(body, parts)));
            if (shape != null)
                Channel.SendTo(player, MessageKind.Pending, writer => From(peer.Id, writer, body => WritePending(body, shape, withBoxes: true)));
        }
    }

    /// <summary>Someone else's activity changed. The host passes it on.</summary>
    public static void Receive(Peer peer, MessageKind kind, BinaryReader reader)
    {
        if (SharedWorld.IsHost)
        {
            var body = reader.ReadBytes((int)(reader.BaseStream.Length - reader.BaseStream.Position));
            Channel.SendToOthers(kind, writer => From(peer.Id, writer, output => output.Write(body)), reliable: kind != MessageKind.Pointer, except: peer.Id);
            reader = new BinaryReader(new MemoryStream(body));
        }

        var activity = peer.Activity;
        switch (kind)
        {
            case MessageKind.Pointer:
                var number = reader.ReadByte();
                if (activity.Pointer != null && (sbyte)(number - activity.LastPointer) < 0)
                    break;

                PointerState? now = reader.ReadBoolean() ? PointerState.Read(reader) : null;
                if (now?.Cursor != activity.Pointer?.Cursor || now?.Grid != activity.Pointer?.Grid)
                    activity.PointedAt = Now;
                activity.LastPointer = number;
                activity.Pointer = now;
                break;
            case MessageKind.Selected:
                activity.Selected = Enumerable.Range(0, reader.ReadCount()).Select(_ => SelectedPart.Read(reader)).ToList();
                break;
            case MessageKind.Pending:
                activity.Pending = reader.ReadBoolean() ? PendingShape.Read(reader, activity.Pending) : null;
                break;
        }
    }
}
