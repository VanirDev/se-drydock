using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Cube;
using Sandbox.Game.GameSystems;
using VRage.Game;
using VRage.Game.ModAPI;
using VRage.ObjectBuilders;
using VRage.Utils;
using VRageMath;

namespace ClientPlugin.Editor;

/// <summary>
/// Undo and redo of everything done to grids while the editor is open. Instead of each tool recording what it does,
/// the grid's own primitives report every block added, removed or painted and every grid that appears or goes away
/// (<see cref="Patches.UndoHooksPatch"/>), so the game's block builder, its paste, deleting, painting and the
/// editor's tools are all covered alike. Changes that follow each other within a few frames form one step, which
/// keeps the before and after of the blocks it touched. Moves are recorded as moves, so undoing them keeps the very
/// same blocks.
/// </summary>
public static class UndoHistory
{
    /// <summary>Changes this many frames apart still belong to the same step.</summary>
    private const int QuietFrames = 12;

    private const int MaxSteps = 200;

    private static readonly List<Step> UndoSteps = new List<Step>();
    private static readonly List<Step> RedoSteps = new List<Step>();

    private static Capture capture;
    private static int framesSinceChange;
    private static int suppressed;
    private static int mainThread = -1;
    private static string nextLabel;
    private static bool recording;

    /// <summary>A step was added to the history.</summary>
    public static event Action<Step> Committed;

    /// <summary>Set while the editor is open: changes are recorded.</summary>
    public static bool Recording
    {
        get => recording;
        set
        {
            if (value)
                mainThread = Thread.CurrentThread.ManagedThreadId;
            else
                Commit();
            recording = value;
        }
    }

    public static bool CanUndo => UndoSteps.Count > 0 || capture != null;

    public static bool CanRedo => RedoSteps.Count > 0 && capture == null;

    public static string NextUndo => capture != null ? "the last change" : UndoSteps.Count > 0 ? UndoSteps[UndoSteps.Count - 1].Name : null;

    public static string NextRedo => RedoSteps.Count > 0 ? RedoSteps[RedoSteps.Count - 1].Name : null;

    private static bool IsRecording => recording && suppressed == 0 && Thread.CurrentThread.ManagedThreadId == mainThread && !MyEntities.IsClosingAll;

    /// <summary>Changes made inside the scope are not recorded.</summary>
    public static SuppressScope Suppress()
    {
        suppressed++;
        return new SuppressScope();
    }

    public readonly struct SuppressScope : IDisposable
    {
        public void Dispose() => suppressed--;
    }

    /// <summary>Names the step the changes that come next go into. "{n}" stands for the number of blocks it adds.</summary>
    public static void Label(string name)
    {
        Commit();
        nextLabel = name;
    }

    /// <summary>Forgets the history, when the world unloads.</summary>
    public static void Clear()
    {
        capture = null;
        nextLabel = null;
        UndoSteps.Clear();
        RedoSteps.Clear();
    }

    /// <summary>Call once per frame: closes the step being recorded once changes stop coming.</summary>
    public static void Update()
    {
        if (capture == null)
            return;

        if (++framesSinceChange > QuietFrames)
            Commit();
    }

    /// <summary>Closes the step being recorded, so what comes next is a step of its own.</summary>
    public static void Commit()
    {
        var current = capture;
        capture = null;
        var label = nextLabel;
        nextLabel = null;
        if (current == null)
            return;

        var step = current.Finish(label);
        if (step.Records.Count == 0)
            return;

        Push(step);
    }

    private static void Push(Step step)
    {
        UndoSteps.Add(step);
        if (UndoSteps.Count > MaxSteps)
            UndoSteps.RemoveAt(0);
        RedoSteps.Clear();
        Committed?.Invoke(step);
    }

    /// <summary>Undoes the last step. The blocks it brings back or moves are added to <paramref name="affected"/>.</summary>
    public static bool Undo(List<MySlimBlock> affected, out string message) => Apply(UndoSteps, RedoSteps, true, affected, out message);

    /// <summary>Redoes the last undone step.</summary>
    public static bool Redo(List<MySlimBlock> affected, out string message) => Apply(RedoSteps, UndoSteps, false, affected, out message);

    private static bool Apply(List<Step> from, List<Step> to, bool undo, List<MySlimBlock> affected, out string message)
    {
        Commit();
        if (from.Count == 0)
        {
            message = undo ? "Nothing to undo" : "Nothing to redo";
            return false;
        }

        var step = from[from.Count - 1];
        from.RemoveAt(from.Count - 1);

        using (Suppress())
        {
            var records = undo ? Enumerable.Reverse(step.Records).ToList() : step.Records;
            var problem = records.Select(record => record.Check(undo)).FirstOrDefault(text => text != null);
            if (problem != null)
            {
                // The grids no longer are as the history says, applying any of it could make a mess
                Clear();
                message = $"Can't {(undo ? "undo" : "redo")} \"{step.Name}\": {problem}. The history was cleared.";
                return false;
            }

            var failed = 0;
            foreach (var record in records)
            {
                try
                {
                    failed += record.Apply(undo, affected);
                }
                catch (Exception e)
                {
                    MyLog.Default.WriteLine($"{Plugin.Name}: {(undo ? "undo" : "redo")} of {step.Name} failed: {e}");
                    failed++;
                }
            }

            to.Add(step);
            message = (undo ? "Undo: " : "Redo: ") + step.Name + (failed > 0 ? $" ({Counts.Blocks(failed)} could not be restored)" : "");
            return true;
        }
    }

    /// <summary>Moves blocks within their grid (<see cref="BlockMover"/>) as a step of its own.</summary>
    public static void MoveBlocks(MyCubeGrid grid, List<MySlimBlock> blocks, MatrixI transform, string name)
    {
        Commit();
        var before = blocks.Select(block => block.Min).ToList();
        using (Suppress())
            BlockMover.Move(grid, blocks, transform);

        if (!recording)
            return;

        var after = blocks.Select(block => block.Min).ToList();
        Push(new Step(name, new List<Record> { new MoveRecord(grid.EntityId, before, after, transform) }, new List<(long, Vector3I)>()));
    }

    #region Recording, called by the grid hooks

    private static Capture Current
    {
        get
        {
            capture ??= new Capture();
            framesSinceChange = 0;
            return capture;
        }
    }

    private static bool Watched(MyCubeGrid grid) => IsRecording && grid != null && !grid.IsPreview && grid.InScene && !grid.MarkedForClose;

    internal static void OnRemoving(MyCubeGrid grid, MySlimBlock block)
    {
        if (Watched(grid))
            Current.Removing(grid, block);
    }

    internal static void OnAdded(MyCubeGrid grid, MySlimBlock block)
    {
        if (Watched(grid))
            Current.Added(grid, block);
    }

    internal static void OnPainting(MyCubeGrid grid, MySlimBlock block, Vector3? color, MyStringHash? skin)
    {
        if (!Watched(grid))
            return;

        var changesSkin = skin.HasValue && skin.Value != block.SkinSubtypeId;
        var changesColor = color.HasValue && color.Value != block.ColorMaskHSV;
        if (changesSkin || changesColor)
            Current.Painting(grid, block);
    }

    internal static void OnGridAdded(MyCubeGrid grid)
    {
        if (IsRecording && !grid.IsPreview)
            Current.GridAdded(grid);
    }

    internal static void OnGridClosing(MyCubeGrid grid)
    {
        if (Watched(grid))
            Current.GridClosing(grid);
    }

    #endregion

    #region Steps

    /// <summary>One entry of the history.</summary>
    public sealed class Step
    {
        internal Step(string name, List<Record> records, List<(long Grid, Vector3I Min)> added)
        {
            Name = name;
            Records = records;
            Added = added;
        }

        public string Name { get; }

        internal List<Record> Records { get; }

        /// <summary>Blocks the step added, by grid and position.</summary>
        private List<(long Grid, Vector3I Min)> Added { get; }

        /// <summary>The blocks the step added, as far as they are still there.</summary>
        public List<MySlimBlock> AddedBlocks()
        {
            var result = new List<MySlimBlock>();
            foreach (var (gridId, min) in Added)
            {
                var block = FindBlock(gridId, min);
                if (block != null)
                    result.Add(block);
            }

            return result;
        }
    }

    internal abstract class Record
    {
        /// <summary>Why the record can't be applied now, null if it can.</summary>
        public abstract string Check(bool undo);

        /// <summary>Applies it, returns how many blocks failed.</summary>
        public abstract int Apply(bool undo, List<MySlimBlock> affected);
    }

    private static MyCubeGrid FindGrid(long id) =>
        MyEntities.TryGetEntityById(id, out MyCubeGrid grid) && !grid.MarkedForClose ? grid : null;

    private static MySlimBlock FindBlock(long gridId, Vector3I min)
    {
        var block = FindGrid(gridId)?.GetCubeBlock(min);
        return block != null && block.Min == min ? block : null;
    }

    private static MySlimBlock FindBlock(MyCubeGrid grid, MyObjectBuilder_CubeBlock builder)
    {
        var block = grid.GetCubeBlock(builder.Min);
        return block != null && block.Min == (Vector3I)builder.Min && block.BlockDefinition.Id.SubtypeName == builder.SubtypeName ? block : null;
    }

    private static string GridName(long id) => FindGrid(id)?.DisplayName ?? "a grid";

    /// <summary>Blocks added, removed and painted on one grid that was there before and after.</summary>
    private sealed class BlockRecord : Record
    {
        public long GridId;
        public List<SavedBlock> Before = new List<SavedBlock>();
        public List<SavedBlock> After = new List<SavedBlock>();
        public List<Paint> Paints = new List<Paint>();

        public override string Check(bool undo)
        {
            var grid = FindGrid(GridId);
            if (grid == null)
                return "its grid is gone";

            foreach (var saved in undo ? After : Before)
            {
                if (FindBlock(grid, saved.Builder) == null)
                    return $"a block of {grid.DisplayName} changed";
            }

            return null;
        }

        public override int Apply(bool undo, List<MySlimBlock> affected)
        {
            var grid = FindGrid(GridId);
            var remove = undo ? After : Before;
            var add = undo ? Before : After;

            // Removed without the block builder's side effects (it drops inventories into space)
            foreach (var saved in remove)
            {
                var block = FindBlock(grid, saved.Builder);
                if (block != null)
                    grid.RemoveBlock(block, updatePhysics: true);
            }

            var failed = 0;
            foreach (var saved in add)
            {
                var block = saved.AddTo(grid);
                if (block == null)
                    failed++;
                else
                    affected.Add(block);
            }

            foreach (var paint in Paints)
            {
                var block = FindBlock(GridId, paint.Min);
                if (block == null)
                    continue;

                grid.ChangeColorAndSkin(block, undo ? paint.OldColor : paint.NewColor, undo ? paint.OldSkin : paint.NewSkin);
                affected.Add(block);
            }

            return failed;
        }
    }

    /// <summary>A grid that appeared (undo removes it) or went away (undo brings it back).</summary>
    private sealed class GridRecord : Record
    {
        public MyObjectBuilder_CubeGrid Builder;
        public bool Appeared;

        public override string Check(bool undo)
        {
            var shouldExist = undo == Appeared;
            var exists = FindGrid(Builder.EntityId) != null;
            if (shouldExist && !exists)
                return $"the grid {Builder.DisplayName} is gone";
            if (!shouldExist && exists)
                return $"the grid {Builder.DisplayName} is still there";
            return null;
        }

        public override int Apply(bool undo, List<MySlimBlock> affected)
        {
            if (undo == Appeared)
            {
                FindGrid(Builder.EntityId)?.Close();
                return 0;
            }

            var builder = (MyObjectBuilder_CubeGrid)Builder.Clone();
            if (MyEntities.EntityExists(builder.EntityId) || builder.CubeBlocks.Any(block => block.EntityId != 0 && MyEntities.EntityExists(block.EntityId)))
                MyEntities.RemapObjectBuilder(builder);

            if (MyEntities.CreateFromObjectBuilderAndAdd(builder, fadeIn: false) is not MyCubeGrid grid)
                return builder.CubeBlocks.Count;

            // Later records find the grid by its id
            Builder.EntityId = grid.EntityId;
            foreach (var block in grid.GetBlocks())
                ForgetDefaultName(block);
            affected.AddRange(grid.GetBlocks());
            return 0;
        }
    }

    /// <summary>Blocks moved or turned within their grid.</summary>
    private sealed class MoveRecord : Record
    {
        private readonly long gridId;
        private readonly List<Vector3I> before;
        private readonly List<Vector3I> after;
        private readonly MatrixI transform;

        public MoveRecord(long gridId, List<Vector3I> before, List<Vector3I> after, MatrixI transform)
        {
            this.gridId = gridId;
            this.before = before;
            this.after = after;
            this.transform = transform;
        }

        public override string Check(bool undo)
        {
            var grid = FindGrid(gridId);
            if (grid == null)
                return "its grid is gone";

            return (undo ? after : before).All(min => FindBlock(gridId, min) != null) ? null : $"a moved block of {grid.DisplayName} is gone";
        }

        public override int Apply(bool undo, List<MySlimBlock> affected)
        {
            var grid = FindGrid(gridId);
            var blocks = (undo ? after : before).Select(min => FindBlock(gridId, min)).ToList();
            var moving = new HashSet<MySlimBlock>(blocks);

            // Where the blocks go must be free or their own
            var move = undo ? BlockMover.Inverse(transform) : transform;
            foreach (var block in blocks)
            {
                foreach (var cell in CellBox.Cells(CellTransform.Apply(move, CellBox.Of(block))))
                {
                    var other = grid.GetCubeBlock(cell);
                    if (other != null && !moving.Contains(other))
                        return blocks.Count;
                }
            }

            BlockMover.Move(grid, blocks, move);
            affected.AddRange(blocks);
            return 0;
        }
    }

    private static readonly HarmonyLib.AccessTools.FieldRef<MyTerminalBlock, StringBuilder> DefaultCustomName =
        HarmonyLib.AccessTools.FieldRefAccess<MyTerminalBlock, StringBuilder>("m_defaultCustomName");

    /// <summary>
    /// A block brought back gets a new number while it is set up, and its default name ("Thruster 20") is made from
    /// that before its own number is restored. Cleared, the name is made again from the restored number.
    /// </summary>
    private static void ForgetDefaultName(MySlimBlock block)
    {
        if (block.FatBlock is MyTerminalBlock terminal)
            DefaultCustomName(terminal)?.Clear();
    }

    /// <summary>A block as it was, with the terminal groups it was in.</summary>
    private sealed class SavedBlock
    {
        public MyObjectBuilder_CubeBlock Builder;
        public List<string> Groups;

        public static SavedBlock Of(MyCubeGrid grid, MySlimBlock block)
        {
            List<string> groups = null;
            if (block.FatBlock is MyTerminalBlock terminal)
            {
                foreach (var group in BlockMover.BlockGroups(grid))
                {
                    if (BlockMover.GroupBlocks(group).Contains(terminal))
                        (groups ??= new List<string>()).Add(group.Name.ToString());
                }
            }

            return new SavedBlock { Builder = block.GetObjectBuilder(copy: true), Groups = groups };
        }

        public MySlimBlock AddTo(MyCubeGrid grid)
        {
            var builder = (MyObjectBuilder_CubeBlock)Builder.Clone();
            if (builder.EntityId != 0 && MyEntities.EntityExists(builder.EntityId))
                builder.EntityId = 0;

            var block = ((IMyCubeGrid)grid).AddBlock(builder, false) as MySlimBlock;
            if (block == null)
                return null;

            ForgetDefaultName(block);

            if (Groups != null && block.FatBlock is MyTerminalBlock terminal)
            {
                foreach (var name in Groups)
                {
                    var group = BlockMover.BlockGroups(grid).FirstOrDefault(existing => existing.Name.ToString() == name);
                    if (group == null)
                    {
                        group = (MyBlockGroup)Activator.CreateInstance(typeof(MyBlockGroup), true);
                        group.Name.Append(name);
                    }

                    BlockMover.GroupBlocks(group).Add(terminal);
                    BlockMover.AddGroup(grid, group, true);
                }
            }

            return block;
        }
    }

    private struct Paint
    {
        public Vector3I Min;
        public Vector3 OldColor;
        public MyStringHash OldSkin;
        public Vector3 NewColor;
        public MyStringHash NewSkin;
    }

    #endregion

    #region Capture

    /// <summary>What happened to one grid during the step being recorded.</summary>
    private sealed class GridLog
    {
        public MyCubeGrid Grid;

        /// <summary>Each touched position (block min) as it was before the step: the block, or null when empty.</summary>
        public readonly Dictionary<Vector3I, SavedBlock> Start = new Dictionary<Vector3I, SavedBlock>();

        /// <summary>The colour and skin painted blocks had before the step.</summary>
        public readonly Dictionary<Vector3I, (Vector3 Color, MyStringHash Skin)> Painted = new Dictionary<Vector3I, (Vector3, MyStringHash)>();

        /// <summary>The grid as it was when it closed, if it did.</summary>
        public MyObjectBuilder_CubeGrid Closed;
    }

    /// <summary>The changes of the step being recorded.</summary>
    private sealed class Capture
    {
        private readonly Dictionary<long, GridLog> grids = new Dictionary<long, GridLog>();
        private readonly Dictionary<long, MyCubeGrid> created = new Dictionary<long, MyCubeGrid>();
        private readonly List<long> order = new List<long>();

        private GridLog Log(MyCubeGrid grid)
        {
            if (!grids.TryGetValue(grid.EntityId, out var log))
            {
                grids[grid.EntityId] = log = new GridLog { Grid = grid };
                order.Add(grid.EntityId);
            }

            return log;
        }

        public void Removing(MyCubeGrid grid, MySlimBlock block)
        {
            if (created.ContainsKey(grid.EntityId))
                return;

            var log = Log(grid);
            if (log.Start.ContainsKey(block.Min))
                return;

            var saved = SavedBlock.Of(grid, block);
            if (log.Painted.TryGetValue(block.Min, out var original))
            {
                saved.Builder.ColorMaskHSV = original.Color;
                saved.Builder.SkinSubtypeId = original.Skin.String;
            }

            log.Start[block.Min] = saved;
        }

        public void Added(MyCubeGrid grid, MySlimBlock block)
        {
            if (created.ContainsKey(grid.EntityId))
                return;

            var log = Log(grid);
            if (!log.Start.ContainsKey(block.Min))
                log.Start[block.Min] = null;
        }

        public void Painting(MyCubeGrid grid, MySlimBlock block)
        {
            if (created.ContainsKey(grid.EntityId))
                return;

            var log = Log(grid);
            if (!log.Painted.ContainsKey(block.Min) && !log.Start.ContainsKey(block.Min))
                log.Painted[block.Min] = (block.ColorMaskHSV, block.SkinSubtypeId);
        }

        public void GridAdded(MyCubeGrid grid)
        {
            created[grid.EntityId] = grid;
            if (!order.Contains(grid.EntityId))
                order.Add(grid.EntityId);
        }

        public void GridClosing(MyCubeGrid grid)
        {
            if (created.ContainsKey(grid.EntityId))
                return;

            Log(grid).Closed = (MyObjectBuilder_CubeGrid)grid.GetObjectBuilder(copy: true);
        }

        public Step Finish(string label)
        {
            var records = new List<Record>();
            var added = new List<(long, Vector3I)>();
            int placed = 0, removed = 0, painted = 0, gridsAdded = 0, gridsRemoved = 0;

            foreach (var id in order)
            {
                if (created.TryGetValue(id, out var newGrid))
                {
                    if (newGrid.MarkedForClose || newGrid.Closed || newGrid.BlocksCount == 0)
                        continue;

                    var builder = (MyObjectBuilder_CubeGrid)newGrid.GetObjectBuilder(copy: true);
                    records.Add(new GridRecord { Builder = builder, Appeared = true });
                    added.AddRange(newGrid.GetBlocks().Select(block => (id, block.Min)));
                    placed += newGrid.BlocksCount;
                    gridsAdded++;
                    continue;
                }

                var log = grids[id];
                if (log.Closed != null)
                {
                    records.Add(new GridRecord { Builder = StartOf(log), Appeared = false });
                    gridsRemoved++;
                    removed += log.Closed.CubeBlocks.Count + log.Start.Values.Count(saved => saved != null);
                    continue;
                }

                var grid = log.Grid;
                var record = new BlockRecord { GridId = id };
                foreach (var pair in log.Start)
                {
                    if (pair.Value != null)
                        record.Before.Add(pair.Value);

                    var now = grid.GetCubeBlock(pair.Key);
                    if (now != null && now.Min == pair.Key)
                    {
                        record.After.Add(SavedBlock.Of(grid, now));
                        added.Add((id, pair.Key));
                    }
                }

                foreach (var pair in log.Painted)
                {
                    var now = grid.GetCubeBlock(pair.Key);
                    if (now == null || now.Min != pair.Key)
                        continue;
                    if (now.ColorMaskHSV == pair.Value.Color && now.SkinSubtypeId == pair.Value.Skin)
                        continue;

                    record.Paints.Add(new Paint
                    {
                        Min = pair.Key, OldColor = pair.Value.Color, OldSkin = pair.Value.Skin, NewColor = now.ColorMaskHSV, NewSkin = now.SkinSubtypeId,
                    });
                }

                if (record.Before.Count == 0 && record.After.Count == 0 && record.Paints.Count == 0)
                    continue;

                records.Add(record);
                placed += record.After.Count;
                removed += record.Before.Count;
                painted += record.Paints.Count;
            }

            var name = label?.Replace("{n}", Counts.Blocks(placed)) ?? Describe(placed, removed, painted, gridsAdded, gridsRemoved);
            return new Step(name, records, added);
        }

        /// <summary>The grid as it was before the step, from how it was when it closed and the blocks touched before.</summary>
        private static MyObjectBuilder_CubeGrid StartOf(GridLog log)
        {
            var builder = log.Closed;
            var blocks = builder.CubeBlocks.ToDictionary(block => (Vector3I)block.Min);
            foreach (var pair in log.Start)
            {
                if (pair.Value == null)
                    blocks.Remove(pair.Key);
                else
                    blocks[pair.Key] = pair.Value.Builder;
            }

            foreach (var pair in log.Painted)
            {
                if (blocks.TryGetValue(pair.Key, out var block))
                {
                    block.ColorMaskHSV = pair.Value.Color;
                    block.SkinSubtypeId = pair.Value.Skin.String;
                }
            }

            builder.CubeBlocks = blocks.Values.ToList();
            return builder;
        }

        private static string Describe(int placed, int removed, int painted, int gridsAdded, int gridsRemoved)
        {
            var parts = new List<string>();
            if (gridsAdded > 0 && removed == 0)
                parts.Add(gridsAdded == 1 ? $"New grid, {Counts.Blocks(placed)}" : $"{gridsAdded} new grids, {Counts.Blocks(placed)}");
            else if (placed > 0 && removed > 0)
                parts.Add($"Replace {Counts.Blocks(Math.Max(placed, removed))}");
            else if (placed > 0)
                parts.Add($"Place {Counts.Blocks(placed)}");
            else if (removed > 0)
                parts.Add(gridsRemoved > 0 ? $"Remove {Counts.Blocks(removed)} and the grid" : $"Remove {Counts.Blocks(removed)}");

            if (painted > 0)
                parts.Add($"Paint {Counts.Blocks(painted)}");

            var text = new StringBuilder(string.Join(", ", parts));
            return text.Length > 0 ? text.ToString() : "Change";
        }
    }

    #endregion
}
