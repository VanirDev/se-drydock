using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using ClientPlugin.Editor;
using HarmonyLib;
using Sandbox.Engine.Multiplayer;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Cube;
using Sandbox.Game.Replication;
using VRage.Game.Entity;
using VRage.Network;
using VRage.Utils;
using VRageMath;

namespace ClientPlugin.Multiplayer;

/// <summary>
/// Keeps the guests' grids like the host's. The game itself sends what its block builder and paste do, removed blocks,
/// and whole grids when they appear or come near. What the editor changes directly is sent here, as
/// <see cref="GridChange"/>s: blocks added and moved, paint, subassemblies and symmetry (<see cref="GridWrites"/>).
/// <para>
/// A grid the game sends whole has the number of the last change it includes in its mod storage, so a guest leaves out
/// the changes that came before it, and keeps those for a grid that isn't there yet.
/// </para>
/// </summary>
public static class GridSync
{
    /// <summary>The grid's last change, in its mod storage while the game sends it.</summary>
    public static readonly Guid RevisionKey = new Guid("5b0e6f2a-93d1-4c57-8a1e-d6407b29c3f8");

    // How long a guest keeps changes for a grid that isn't there
    private const int KeepFrames = 120 * 60;

    // A changed grid is compared once nothing changed on it for a while
    private const int CompareFrames = 5 * 60;
    private const int QuietFrames = 2 * 60;

    // A grid is sent again at most this often, and a grid that stays different (a mod changes it here only) this many times
    private const int ResendFrames = 15 * 60;
    private const int MaxResends = 3;

    private sealed class Counter
    {
        public int Value;
    }

    private sealed class Queue
    {
        public readonly List<GridChange> Changes = new List<GridChange>();
        public int Since;
    }

    private static readonly AccessTools.FieldRef<MyCubeGrid, List<Vector3I>> RemovedQueue = AccessTools.FieldRefAccess<MyCubeGrid, List<Vector3I>>("m_removeBlockQueue");

    private static readonly ConditionalWeakTable<MyCubeGrid, Counter> Revisions = new ConditionalWeakTable<MyCubeGrid, Counter>();

    // Host: the change being put together, of one grid
    private static MyCubeGrid gatheredGrid;
    private static readonly List<MySlimBlock> GatheredBlocks = new List<MySlimBlock>();
    private static BlocksPainted gatheredPaint;
    private static readonly HashSet<MyCubeGrid> ChangedSettings = new HashSet<MyCubeGrid>();
    private static (ulong Author, int Sequence) paintedBy;

    // Host: when each grid last changed, until it was compared
    private static readonly Dictionary<MyCubeGrid, int> ChangedAt = new Dictionary<MyCubeGrid, int>();

    // Guest: changes to grids that aren't there yet, or that wait for the next frame
    private static readonly Dictionary<long, Queue> Waiting = new Dictionary<long, Queue>();

    // When each grid was last sent again (host) or asked for (guest)
    private static readonly Dictionary<long, int> ResentAt = new Dictionary<long, int>();

    // Guest: how often a grid was found different, since it was last found alike
    private static readonly Dictionary<long, int> Unlike = new Dictionary<long, int>();
    private static int frame;

    public static void Open()
    {
        if (SharedWorld.IsGuest)
            MyEntities.OnEntityAdd += OnEntityAdded;
    }

    public static void Close()
    {
        MyEntities.OnEntityAdd -= OnEntityAdded;
        gatheredGrid = null;
        GatheredBlocks.Clear();
        gatheredPaint = null;
        paintedBy = default;
        ChangedSettings.Clear();
        ChangedAt.Clear();
        Waiting.Clear();
        ResentAt.Clear();
        Unlike.Clear();
        PaintAhead.Clear();
    }

    public static void Update()
    {
        frame++;
        if (SharedWorld.IsHost)
        {
            Flush();
            if (frame % CompareFrames == 0)
                SendDigests();
        }
        else
        {
            MakeWaiting();
        }
    }

    // Counted from the grid the game sent, which has the number in its storage; taken out so that copies don't have it
    private static Counter RevisionOf(MyCubeGrid grid)
    {
        if (Revisions.TryGetValue(grid, out var counter))
            return counter;

        counter = new Counter();
        if (SharedWorld.IsGuest && int.TryParse(GridStorage.Read(grid, RevisionKey), out var revision))
            counter.Value = revision;
        GridStorage.Write(grid, RevisionKey, null);
        Revisions.Add(grid, counter);
        return counter;
    }

    private static void OnEntityAdded(MyEntity entity)
    {
        if (entity is MyCubeGrid { IsPreview: false } grid)
            RevisionOf(grid);
    }

    #region Host

    /// <summary>Before a block is added: blocks removed from the grid before it are gone for the guests too, so its cells are free.</summary>
    public static void BeforeAdding(MyCubeGrid grid)
    {
        if (!SharedWorld.IsHost || RemovedQueue(grid).Count == 0)
            return;

        SendGathered();
        grid.SendRemovedBlocks();
    }

    /// <summary>Before a block is removed, which the game sends: what was added to the grid before is sent first.</summary>
    public static void BeforeRemoving(MyCubeGrid grid)
    {
        if (gatheredGrid == grid)
            SendGathered();
    }

    /// <summary>A block was added. Blocks added after each other are sent together.</summary>
    public static void Added(MyCubeGrid grid, MySlimBlock block)
    {
        if (!SharedWorld.IsHost)
            return;

        if (gatheredGrid != grid || gatheredPaint != null)
            SendGathered();
        gatheredGrid = grid;
        GatheredBlocks.Add(block);
    }

    /// <summary>A block was painted. Blocks painted alike after each other are sent together.</summary>
    public static void Painted(MySlimBlock block, Vector3? color, MyStringHash? skin)
    {
        if (!SharedWorld.IsHost)
            return;

        if (gatheredGrid != block.CubeGrid || gatheredPaint == null || !gatheredPaint.IsLike(color, skin, paintedBy.Sequence))
        {
            SendGathered();
            gatheredGrid = block.CubeGrid;
            gatheredPaint = new BlocksPainted(color, skin, paintedBy.Author, paintedBy.Sequence);
        }

        gatheredPaint.Add(block.Min);
    }

    /// <summary>What is painted until <see cref="Flush"/> was painted by the player, who has applied it already.</summary>
    public static void PaintingFor(ulong author, int sequence)
    {
        SendGathered();
        paintedBy = (author, sequence);
    }

    /// <summary>Blocks were moved, from the cells given.</summary>
    public static void Moved(MyCubeGrid grid, IEnumerable<(BoundingBoxI Box, MatrixI Transform)> moves)
    {
        if (SharedWorld.IsHost)
            Send(grid, BlocksMoved.Of(moves, Acting.Current));
    }

    /// <summary>The grid's subassemblies, mirror planes or rotational symmetry changed. Sent with the next <see cref="Flush"/>.</summary>
    public static void SettingsChanged(MyCubeGrid grid)
    {
        if (SharedWorld.IsHost && !grid.IsPreview && grid.InScene)
            ChangedSettings.Add(grid);
    }

    /// <summary>The game changed the grid's blocks: they are compared with the guests' after a while.</summary>
    public static void Touched(MyCubeGrid grid)
    {
        if (SharedWorld.IsHost)
            ChangedAt[grid] = frame;
    }

    /// <summary>Sends what has changed so far. After every edit, so that what the game sends next comes after it.</summary>
    public static void Flush()
    {
        SendGathered();
        paintedBy = default;
        if (ChangedSettings.Count == 0)
            return;

        foreach (var grid in ChangedSettings.Where(grid => !grid.MarkedForClose && !grid.Closed).ToList())
            Send(grid, Multiplayer.SettingsChanged.Of(grid));
        ChangedSettings.Clear();
    }

    private static void SendGathered()
    {
        if (gatheredGrid == null)
            return;

        var grid = gatheredGrid;
        gatheredGrid = null;
        if (gatheredPaint != null)
        {
            Send(grid, gatheredPaint);
            gatheredPaint = null;
            return;
        }

        var change = BlocksAdded.Of(grid, GatheredBlocks);
        GatheredBlocks.Clear();
        if (change.IsEmpty)
            return;

        // The game keeps the blocks' settings alike from here on, once the guests have the blocks
        Send(grid, change);
        Server?.ResendMissingReplicableChildren(grid);
    }

    private static void Send(MyCubeGrid grid, GridChange change)
    {
        if (grid.MarkedForClose)
            return;

        var revision = ++RevisionOf(grid).Value;
        ChangedAt[grid] = frame;
        Channel.SendToOthers(MessageKind.GridChange, writer => change.Write(writer, grid.EntityId, revision));
    }

    private static MyReplicationServer Server => MyMultiplayer.Static?.ReplicationLayer as MyReplicationServer;

    /// <summary>The game is about to send the grid whole: puts the number of its last change in. Undo with <see cref="AfterStreaming"/>.</summary>
    public static void BeforeStreaming(MyCubeGrid grid)
    {
        // A preview of the paint tool isn't the grid's paint
        PaintTool.RestorePreview();
        var revision = RevisionOf(grid).Value;
        if (revision > 0)
            GridStorage.Write(grid, RevisionKey, revision.ToString());
    }

    public static void AfterStreaming(MyCubeGrid grid) => GridStorage.Write(grid, RevisionKey, null);

    private static void SendDigests()
    {
        foreach (var grid in ChangedAt.Where(pair => frame - pair.Value > QuietFrames || pair.Key.MarkedForClose).Select(pair => pair.Key).ToList())
        {
            ChangedAt.Remove(grid);
            if (grid.MarkedForClose || grid.Closed || !grid.InScene)
                continue;

            var revision = RevisionOf(grid).Value;
            var digest = Digest(grid);
            Channel.SendToOthers(MessageKind.GridDigest, writer =>
            {
                writer.Write(grid.EntityId);
                writer.WriteNumber(revision);
                writer.WriteNumber(grid.BlocksCount);
                writer.Write(digest);
            });
        }
    }

    /// <summary>A guest's grid isn't like this one: the game sends it again, to everyone.</summary>
    public static void Resend(long gridId)
    {
        if (!MyEntities.TryGetEntityById(gridId, out MyCubeGrid grid) || grid.MarkedForClose || !Due(gridId))
            return;

        MyLog.Default.WriteLine($"{Plugin.Name}: sending {grid.DisplayName} again");
        var replicable = MyExternalReplicable.FindByObject(grid);
        if (replicable != null)
            Server?.ResetForClients(replicable);
    }

    #endregion

    #region Guest

    /// <summary>The host changed a grid.</summary>
    public static void Receive(BinaryReader reader)
    {
        var change = GridChange.Read(reader);
        if (!Waiting.TryGetValue(change.GridId, out var queue))
        {
            if (TryMake(change))
                return;

            Waiting[change.GridId] = queue = new Queue { Since = frame };
        }

        queue.Changes.Add(change);
    }

    private static void MakeWaiting()
    {
        if (Waiting.Count == 0)
            return;

        foreach (var pair in Waiting.ToList())
        {
            var changes = pair.Value.Changes;
            var made = 0;
            while (made < changes.Count && TryMake(changes[made]))
                made++;
            changes.RemoveRange(0, made);
            if (changes.Count == 0 || frame - pair.Value.Since > KeepFrames)
                Waiting.Remove(pair.Key);
        }
    }

    /// <summary>Makes the change, unless the grid came with it. False when it has to wait.</summary>
    private static bool TryMake(GridChange change)
    {
        if (!MyEntities.TryGetEntityById(change.GridId, out MyCubeGrid grid) || !grid.InScene || grid.MarkedForClose)
            return false;

        var revision = RevisionOf(grid);
        if (change.Revision <= revision.Value)
            return true;

        if (change.MustWait)
            return false;

        var isNext = change.Revision == revision.Value + 1;
        revision.Value = change.Revision;
        PaintTool.RestorePreview();
        var same = false;
        try
        {
            same = change.Apply(grid);
        }
        catch (Exception e)
        {
            MyLog.Default.WriteLine($"{Plugin.Name}: could not follow a change to {grid.DisplayName}: {e}");
        }

        if (!same || !isNext)
            AskAgain(grid, $"change {change.Revision} ({change.GetType().Name}) doesn't fit");
        return true;
    }

    public static void ReceiveDigest(BinaryReader reader)
    {
        var id = reader.ReadInt64();
        var revision = reader.ReadNumber();
        var count = reader.ReadNumber();
        var digest = reader.ReadUInt64();
        if (PaintAhead.Any || Waiting.ContainsKey(id) || !MyEntities.TryGetEntityById(id, out MyCubeGrid grid) || !grid.InScene || grid.MarkedForClose)
            return;

        if (RevisionOf(grid).Value != revision)
            return;

        if (grid.BlocksCount == count && Digest(grid) == digest)
        {
            Unlike.Remove(id);
            return;
        }

        Unlike.TryGetValue(id, out var times);
        Unlike[id] = times + 1;
        if (times < MaxResends)
            AskAgain(grid, $"it has {grid.BlocksCount} blocks here and {count} on the host, or others");
    }

    private static void AskAgain(MyCubeGrid grid, string why)
    {
        if (!Due(grid.EntityId))
            return;

        MyLog.Default.WriteLine($"{Plugin.Name}: asking the host for {grid.DisplayName} again: {why}");
        var id = grid.EntityId;
        Channel.SendToHost(MessageKind.GridResend, writer => writer.Write(id));
    }

    #endregion

    private static bool Due(long gridId)
    {
        if (ResentAt.TryGetValue(gridId, out var last) && frame - last < ResendFrames)
            return false;

        ResentAt[gridId] = frame;
        return true;
    }

    /// <summary>The same for grids with the same blocks at the same cells, turned and painted the same way, whatever their order.</summary>
    private static ulong Digest(MyCubeGrid grid)
    {
        PaintTool.RestorePreview();
        ulong sum = 0;
        foreach (var block in grid.GetBlocks())
        {
            var min = block.Min;
            var x = unchecked((ulong)(uint)(min.X * 73856093) ^ ((ulong)(uint)(min.Y * 19349663) << 16) ^ ((ulong)(uint)(min.Z * 83492791) << 32));
            x ^= unchecked((ulong)(uint)(int)block.BlockDefinition.Id.SubtypeId * 0x9E3779B97F4A7C15UL);
            x += (ulong)block.Orientation.Forward * 7 + (ulong)block.Orientation.Up;
            x = unchecked((x ^ (x >> 30)) * 0xBF58476D1CE4E5B9UL);
            x ^= block.ColorMaskHSV.PackHSVToUint() | ((ulong)(uint)(int)block.SkinSubtypeId << 32);
            x = unchecked((x ^ (x >> 27)) * 0x94D049BB133111EBUL);
            sum = unchecked(sum + (x ^ (x >> 31)));
        }

        return sum;
    }
}
