using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Sandbox.Game.Multiplayer;
using Sandbox.ModAPI;
using VRage.Utils;

namespace ClientPlugin.Multiplayer;

/// <summary>What a message between players is about.</summary>
public enum MessageKind : byte
{
    /// <summary>A piece of a message too long to send whole.</summary>
    Part,

    /// <summary>To the host: this player has Drydock. The host answers with the <see cref="Roster"/>.</summary>
    Hello,

    /// <summary>From the host: who is there, and who lacks Drydock.</summary>
    Roster,

    /// <summary>To the host: whether the editor is open, and what new blocks join and mirror.</summary>
    State,

    /// <summary>To the host: an edit to make.</summary>
    Edit,

    /// <summary>From the host: how an edit went.</summary>
    EditResult,

    /// <summary>From the host: changes to a grid that the game doesn't send.</summary>
    GridChange,

    /// <summary>From the host: a grid's state in short, to notice when it isn't the same here.</summary>
    GridDigest,

    /// <summary>To the host: a grid isn't as it should be here, send it again.</summary>
    GridResend,

    /// <summary>From the host: what a player who joins again can undo and redo.</summary>
    History,

    /// <summary>From the host: someone changed grids, which is a step in their history.</summary>
    StepAdded,

    /// <summary>From the host: someone undid or redid a step of theirs.</summary>
    StepApplied,

    /// <summary>To the host: this player selected something after undoing these steps, so they can't redo them any more.</summary>
    RedoCleared,

    /// <summary>Where someone's cursor and camera are.</summary>
    Pointer,

    /// <summary>What someone has selected.</summary>
    Selected,

    /// <summary>What someone is about to do: a move, an array, a paste.</summary>
    Pending,
}

/// <summary>
/// Messages between the players that have Drydock, over the game's mod messages. They travel in the same ordered
/// stream as the game's own changes to grids. Players without Drydock never see them.
/// </summary>
public static class Channel
{
    /// <summary>Raised whenever the messages change. Players with different numbers can't edit together.</summary>
    private const ushort Protocol = 1;

    private const ushort Id = 0xD7D0;
    private const uint Magic = 0x4B434F44;

    // Longer messages are sent in parts, below what one network message may hold
    private const int MaxLength = 400_000;
    private const int PartHeader = 64;

    private static readonly Dictionary<(ulong Sender, int Message), byte[][]> Parts = new Dictionary<(ulong, int), byte[][]>();
    private static int lastSplit;

    // The game keeps the handler for as long as it runs, so it is registered once
    private static bool registered;
    private static bool open;

    /// <summary>A message arrived: who sent it, what it is about, and its contents.</summary>
    public static event Action<ulong, MessageKind, BinaryReader> Received;

    /// <summary>Someone's Drydock speaks another version of the protocol.</summary>
    public static event Action<ulong> OtherVersion;

    public static void Open()
    {
        if (open || MyAPIGateway.Multiplayer == null)
            return;

        if (!registered)
            MyAPIGateway.Multiplayer.RegisterSecureMessageHandler(Id, OnMessage);
        registered = true;
        open = true;
    }

    public static void Close()
    {
        open = false;
        Parts.Clear();
    }

    public static void SendToHost(MessageKind kind, Action<BinaryWriter> write, bool reliable = true) => Send(Compose(kind, write), Sync.ServerId, reliable);

    public static void SendTo(ulong player, MessageKind kind, Action<BinaryWriter> write, bool reliable = true) => Send(Compose(kind, write), player, reliable);

    /// <summary>From the host, to every other player but <paramref name="except"/>, also those still joining.</summary>
    public static void SendToOthers(MessageKind kind, Action<BinaryWriter> write, bool reliable = true, ulong except = 0)
    {
        var others = Sync.Clients.GetClients().Select(client => client.SteamUserId).Where(id => id != Sync.MyId && id != except).ToList();
        if (others.Count == 0)
            return;

        var message = Compose(kind, write);
        foreach (var other in others)
            Send(message, other, reliable);
    }

    private static byte[] Compose(MessageKind kind, Action<BinaryWriter> write)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(Magic);
        writer.Write(Protocol);
        writer.Write((byte)kind);
        write?.Invoke(writer);
        writer.Flush();
        return stream.ToArray();
    }

    private static void Send(byte[] message, ulong player, bool reliable)
    {
        if (!open)
            return;

        if (message.Length <= MaxLength)
        {
            if (player == Sync.ServerId && !Sync.IsServer)
                MyAPIGateway.Multiplayer.SendMessageToServer(Id, message, reliable);
            else
                MyAPIGateway.Multiplayer.SendMessageTo(Id, message, player, reliable);
            return;
        }

        var split = ++lastSplit;
        const int size = MaxLength - PartHeader;
        var count = (message.Length + size - 1) / size;
        for (var i = 0; i < count; i++)
        {
            var start = i * size;
            var length = Math.Min(size, message.Length - start);
            var index = i;
            Send(Compose(MessageKind.Part, writer =>
            {
                writer.WriteNumber(split);
                writer.WriteNumber(index);
                writer.WriteNumber(count);
                writer.WriteNumber(length);
                writer.Write(message, start, length);
            }), player, reliable: true);
        }
    }

    private static void OnMessage(ushort id, byte[] message, ulong sender, bool fromHost)
    {
        if (!open || message == null || sender == Sync.MyId)
            return;

        try
        {
            using var reader = new BinaryReader(new MemoryStream(message));
            if (message.Length < 7 || reader.ReadUInt32() != Magic)
                return;

            if (reader.ReadUInt16() != Protocol)
            {
                OtherVersion?.Invoke(sender);
                return;
            }

            var kind = (MessageKind)reader.ReadByte();
            if (kind != MessageKind.Part)
                Received?.Invoke(sender, kind, reader);
            else if (Join(sender, reader) is { } whole)
                OnMessage(id, whole, sender, fromHost);
        }
        catch (Exception e)
        {
            MyLog.Default.WriteLine($"{Plugin.Name}: a message from another player could not be handled: {e}");
        }
    }

    /// <summary>Keeps a part; the whole message once all its parts are there.</summary>
    private static byte[] Join(ulong sender, BinaryReader reader)
    {
        var key = (sender, reader.ReadNumber());
        var index = reader.ReadNumber();
        var count = reader.ReadNumber();
        var part = reader.ReadBytes(reader.ReadCount());
        if (count is < 1 or > 1000 || index < 0 || index >= count)
            throw new InvalidDataException("A part of a message doesn't fit in it");

        if (!Parts.TryGetValue(key, out var parts) || parts.Length != count)
            Parts[key] = parts = new byte[count][];
        parts[index] = part;
        if (parts.Any(piece => piece == null))
            return null;

        Parts.Remove(key);
        return parts.SelectMany(piece => piece).ToArray();
    }
}
