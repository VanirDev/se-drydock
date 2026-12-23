using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using ClientPlugin.Editor;
using Sandbox.Engine.Multiplayer;
using Sandbox.Game.Multiplayer;
using Sandbox.Game.World;
using VRage.Utils;

namespace ClientPlugin.Multiplayer;

/// <summary>
/// Editing a world together. The player hosting the world has the say over its grids: guests send their edits to the
/// host (<see cref="EditRequests"/>), the host makes them and sends everyone what the game doesn't send itself
/// (<see cref="GridSync"/>). The host also keeps the undo history of every player (<see cref="UndoHistory"/>).
/// Selections and what someone is about to do stay their own, and are shown to the others (<see cref="Presence"/>).
/// <para>
/// Everyone in the world needs Drydock: subassemblies, moved blocks and symmetric copies would be missing for a player
/// without it. The host finds out by the <see cref="MessageKind.Hello"/> each guest sends. Dedicated servers don't run
/// Drydock, so nobody can edit there.
/// </para>
/// </summary>
public static class SharedWorld
{
    private enum Role
    {
        /// <summary>An offline world.</summary>
        Alone,
        Host,
        Guest,
    }

    private const int CheckFrames = 30;

    // How long a guest waits for the host's answer before saying that the host has no Drydock, and how often it asks
    private const int HostAnswerFrames = 6 * 60;
    private const int HelloFrames = 2 * 60;

    // How long the host gives a player who is in the world to say hello
    private const int HelloWaitFrames = 10 * 60;

    private static readonly List<Peer> People = new List<Peer>();
    private static readonly Dictionary<ulong, int> SeenAt = new Dictionary<ulong, int>();
    private static readonly HashSet<ulong> OtherVersions = new HashSet<ulong>();
    private static Role role;
    private static int frame;
    private static int readyAt = -1;

    // Why nobody can edit now, as the host sees it
    private static List<string> missing = new List<string>();
    private static List<string> outdated = new List<string>();
    private static List<string> joining = new List<string>();

    static SharedWorld()
    {
        Channel.Received += OnReceived;
        Channel.OtherVersion += sender => OtherVersions.Add(sender);
    }

    /// <summary>The world is hosted for others, or someone else's.</summary>
    public static bool IsShared => role != Role.Alone;

    /// <summary>Others can join this world, and this player is its host.</summary>
    public static bool IsHost => role == Role.Host;

    /// <summary>The world is another player's: its grids are changed only by asking the host.</summary>
    public static bool IsGuest => role == Role.Guest;

    /// <summary>The players with Drydock, this one included. Empty in an offline world.</summary>
    public static IReadOnlyList<Peer> Peers => People;

    public static IEnumerable<Peer> Others => People.Where(peer => peer.Id != Sync.MyId);

    public static Peer Me => Find(Sync.MyId);

    public static Peer Find(ulong id) => People.FirstOrDefault(peer => peer.Id == id);

    /// <summary>The name of a player with Drydock, "Someone" once they have left.</summary>
    public static string NameOf(ulong id) => Find(id)?.Name ?? "Someone";

    /// <summary>Whether the editor may be open in this world, and why not. Offline always.</summary>
    /// <param name="opening">False for an editor that is open already, which stays open while a player is being checked.</param>
    public static bool CanEdit(bool opening, out string reason)
    {
        reason = Obstacle(opening);
        return reason == null;
    }

    private static string Obstacle(bool opening)
    {
        if (!IsShared)
            return null;

        if (IsGuest)
        {
            if (MyMultiplayer.Static is not MyMultiplayerLobbyClient)
                return "Drydock doesn't work on dedicated servers";
            if (OtherVersions.Contains(Sync.ServerId))
                return "The host has another version of Drydock";
            if (Me == null)
                return readyAt < 0 || frame - readyAt < HostAnswerFrames
                    ? "Checking whether the host has Drydock. Try again in a few seconds"
                    : "The host doesn't have Drydock";
        }

        if (missing.Count > 0)
            return $"{Listed(missing)} {Counts.Verb(missing.Count, "doesn't", "don't")} have Drydock";
        if (outdated.Count > 0)
            return $"{Listed(outdated)} {Counts.Verb(outdated.Count, "has", "have")} another version of Drydock";
        if (opening && joining.Count > 0)
            return $"Checking whether {Listed(joining)} {Counts.Verb(joining.Count, "has", "have")} Drydock. Try again in a few seconds";
        return null;
    }

    private static string Listed(List<string> names) =>
        names.Count == 1 ? names[0] : string.Join(", ", names.Take(names.Count - 1)) + " and " + names[names.Count - 1];

    #region Following the session

    /// <summary>Once per frame, whether the editor is open or not.</summary>
    public static void Update()
    {
        var session = MySession.Static;
        var now = session == null || !Sync.MultiplayerActive || Sync.IsDedicated ? Role.Alone : Sync.IsServer ? Role.Host : Role.Guest;
        if (now != role)
        {
            Leave();
            role = now;
        }

        if (!IsShared)
            return;

        frame++;

        // As early as possible: what the host sends while this player is still joining is kept for the grids to come
        Channel.Open();
        if (session == null || !session.Ready)
            return;

        if (readyAt < 0)
        {
            readyAt = frame;
            GridSync.Open();
        }

        if (IsHost)
            FollowPlayers();
        else if (Me == null && (frame - readyAt) % HelloFrames == 0)
            Channel.SendToHost(MessageKind.Hello, writer => writer.Write(Sync.MyName ?? ""));

        ShareState();
        GridSync.Update();
        EditRequests.Update();
        Presence.Update();
        CloseWhenNotAllowed();
    }

    /// <summary>Lets go of everything about the world, when it unloads.</summary>
    public static void Leave()
    {
        if (IsShared)
            UndoHistory.Clear();

        role = Role.Alone;
        readyAt = -1;
        People.Clear();
        SeenAt.Clear();
        OtherVersions.Clear();
        missing.Clear();
        outdated.Clear();
        joining.Clear();
        Presence.Reset();
        EditRequests.Reset();
        GridSync.Close();
        Channel.Close();
    }

    /// <summary>On the host: who came and went, and who has no Drydock.</summary>
    private static void FollowPlayers()
    {
        if (frame % CheckFrames != 0)
            return;

        var changed = false;
        if (Me == null)
        {
            Add(Sync.MyId, Sync.MyName);
            changed = true;
        }

        foreach (var gone in People.Where(peer => peer.Id != Sync.MyId && !Sync.Clients.HasClient(peer.Id)).ToList())
        {
            People.Remove(gone);
            UndoHistory.Left(gone.Id);
            EditSession.Refresh();
            changed = true;
        }

        var lacking = new List<string>();
        var older = new List<string>();
        var waiting = new List<string>();
        var present = new HashSet<ulong>();
        foreach (var player in Sync.Players.GetOnlinePlayers())
        {
            var id = player.Id.SteamId;
            if (!player.IsRealPlayer || id == Sync.MyId || !present.Add(id) || Find(id) != null)
                continue;

            if (!SeenAt.TryGetValue(id, out var since))
                SeenAt[id] = since = frame;
            (OtherVersions.Contains(id) ? older : frame - since > HelloWaitFrames ? lacking : waiting).Add(player.DisplayName);
        }

        foreach (var id in SeenAt.Keys.Where(id => !present.Contains(id)).ToList())
            SeenAt.Remove(id);

        changed |= !lacking.SequenceEqual(missing) || !older.SequenceEqual(outdated) || !waiting.SequenceEqual(joining);
        missing = lacking;
        outdated = older;
        joining = waiting;
        if (changed)
            SendRoster();
    }

    private static Peer Add(ulong id, string name)
    {
        var color = Enumerable.Range(0, People.Count + 1).First(index => People.All(peer => peer.ColorIndex != index));
        var peer = new Peer { Id = id, Name = string.IsNullOrWhiteSpace(name) ? "Player" : name.Trim(), ColorIndex = color };
        People.Add(peer);
        return peer;
    }

    /// <summary>Tells the host when the editor opens or closes, and what new blocks are to join and mirror.</summary>
    public static void ShareState()
    {
        if (Me is not { } me)
            return;

        var (grid, opened) = SubassemblyScope.State;
        var state = new BuildState(DrydockController.IsOpen, DrydockController.IsOpen && Symmetry.MirrorMode, grid?.EntityId ?? 0, opened);
        if (state == me.State)
            return;

        var before = me.State;
        me.State = state;
        if (IsGuest)
            Channel.SendToHost(MessageKind.State, state.Write);
        else if (before.EditorOpen != state.EditorOpen)
            SendRoster();
    }

    private static void CloseWhenNotAllowed()
    {
        if (DrydockController.IsOpen && !CanEdit(opening: false, out var reason))
            DrydockController.CloseNow($"Drydock closed: {reason}");
    }

    #endregion

    #region Messages

    private static void OnReceived(ulong sender, MessageKind kind, BinaryReader reader)
    {
        if (IsHost)
            OnFromGuest(sender, kind, reader);
        else if (IsGuest && sender == Sync.ServerId)
            OnFromHost(kind, reader);
    }

    private static void OnFromGuest(ulong sender, MessageKind kind, BinaryReader reader)
    {
        if (kind == MessageKind.Hello)
        {
            Welcome(sender, reader.ReadString());
            return;
        }

        if (Find(sender) is not { } peer)
            return;

        switch (kind)
        {
            case MessageKind.State:
                var before = peer.State;
                peer.State = BuildState.Read(reader);
                if (before.EditorOpen == peer.State.EditorOpen)
                    break;
                MyLog.Default.WriteLine($"{Plugin.Name}: {peer.Name} {(peer.State.EditorOpen ? "opened" : "closed")} the editor");
                EditSession.Refresh();
                SendRoster();
                break;
            case MessageKind.Edit:
                EditRequests.Receive(peer, reader);
                break;
            case MessageKind.GridResend:
                GridSync.Resend(reader.ReadInt64());
                break;
            case MessageKind.RedoCleared:
                UndoHistory.ReadRedoCleared(reader, sender);
                break;
            case MessageKind.Pointer:
            case MessageKind.Selected:
            case MessageKind.Pending:
                Presence.Receive(peer, kind, reader);
                break;
        }
    }

    private static void OnFromHost(MessageKind kind, BinaryReader reader)
    {
        switch (kind)
        {
            case MessageKind.Roster:
                ReadRoster(reader);
                break;
            case MessageKind.EditResult:
                EditRequests.ReceiveResult(reader);
                break;
            case MessageKind.GridChange:
                GridSync.Receive(reader);
                break;
            case MessageKind.GridDigest:
                GridSync.ReceiveDigest(reader);
                break;
            case MessageKind.History:
                UndoHistory.ReadHistory(reader);
                break;
            case MessageKind.StepAdded:
                UndoHistory.ReadAdded(reader);
                break;
            case MessageKind.StepApplied:
                UndoHistory.ReadApplied(reader);
                break;
            case MessageKind.Pointer:
            case MessageKind.Selected:
            case MessageKind.Pending:
                if (Find(reader.ReadUInt64()) is { } peer && peer != Me)
                    Presence.Receive(peer, kind, reader);
                break;
        }
    }

    private static void Welcome(ulong sender, string name)
    {
        OtherVersions.Remove(sender);
        if (Me == null)
            Add(Sync.MyId, Sync.MyName);
        if (Find(sender) == null)
            MyLog.Default.WriteLine($"{Plugin.Name}: {Add(sender, name).Name} has Drydock");

        SendRoster();
        Channel.SendTo(sender, MessageKind.History, writer => UndoHistory.WriteHistory(writer, sender));
        Presence.Introduce(sender);
    }

    private static void SendRoster() => Channel.SendToOthers(MessageKind.Roster, writer =>
    {
        writer.WriteNumber(People.Count);
        foreach (var peer in People)
        {
            writer.Write(peer.Id);
            writer.Write(peer.Name);
            writer.WriteNumber(peer.ColorIndex);
            peer.State.Write(writer);
        }

        foreach (var names in new[] { missing, outdated, joining })
        {
            writer.WriteNumber(names.Count);
            names.ForEach(writer.Write);
        }
    });

    private static void ReadRoster(BinaryReader reader)
    {
        var count = reader.ReadCount();
        var there = new HashSet<ulong>();
        for (var i = 0; i < count; i++)
        {
            var id = reader.ReadUInt64();
            there.Add(id);
            var peer = Find(id);
            if (peer == null)
                People.Add(peer = new Peer { Id = id });
            peer.Name = reader.ReadString();
            peer.ColorIndex = Math.Max(0, reader.ReadNumber());

            // This player's own state is known best here
            var state = BuildState.Read(reader);
            if (id != Sync.MyId)
                peer.State = state;
        }

        People.RemoveAll(peer => !there.Contains(peer.Id));

        List<string> Names() => Enumerable.Range(0, reader.ReadCount()).Select(_ => reader.ReadString()).ToList();
        missing = Names();
        outdated = Names();
        joining = Names();
    }

    #endregion
}
