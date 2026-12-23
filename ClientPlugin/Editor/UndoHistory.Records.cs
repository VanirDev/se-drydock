using System;
using System.Collections.Generic;
using System.Linq;
using ClientPlugin.Multiplayer;
using Sandbox.Definitions;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Cube;
using Sandbox.Game.Multiplayer;
using VRage;
using VRage.Game;
using VRage.Game.ObjectBuilders.ComponentSystem;
using VRage.ObjectBuilders;
using VRage.Utils;
using VRageMath;

namespace ClientPlugin.Editor;

public static partial class UndoHistory
{
    /// <summary>One entry of the history.</summary>
    public sealed class Step
    {
        internal Step(string name, List<Record> records)
        {
            Name = name;
            Records = records;
        }

        public string Name { get; internal set; }

        /// <summary>The step's number in this world, 0 for a change of only the selection.</summary>
        internal long Id { get; set; }

        /// <summary>The step changed grids: in a shared world the host undoes it.</summary>
        internal bool ChangesGrids => Id != 0;

        internal List<Record> Records { get; }

        /// <summary>The selection before the step and after it (UndoHistory.Selection.cs).</summary>
        internal List<(long Grid, Vector3I Min, string Subtype)> SelectionBefore { get; set; }

        internal List<(long Grid, Vector3I Min, string Subtype)> SelectionAfter { get; set; }
    }

    /// <summary>What undoing or redoing a step came to.</summary>
    internal sealed class Outcome
    {
        public readonly List<MySlimBlock> Affected = new List<MySlimBlock>();

        /// <summary>Blocks that stay as they are because another player changed them since.</summary>
        public int Left;

        /// <summary>Blocks that could not be put back.</summary>
        public int Failed;
    }

    /// <summary>
    /// A change a step undoes and redoes. Offline a step is applied whole or not at all, so every record is asked
    /// first (<see cref="Check"/>). In a shared world others may have changed the same blocks since: then a record
    /// applies what is still as the step left it, and leaves the rest alone.
    /// </summary>
    internal abstract class Record
    {
        /// <summary>The grid, by the id it had when the record was made (<see cref="FindGrid"/>).</summary>
        public abstract long GridId { get; }

        /// <summary>Why the record can't be applied whole now, null if it can.</summary>
        public abstract string Check(bool undo);

        /// <summary>
        /// Applies it. Returns what was done, as a record that takes exactly that back when applied the other way: with
        /// the blocks as they were just now, also what others did to them. Null if nothing was done.
        /// </summary>
        public abstract Record Apply(bool undo, Outcome outcome);

        /// <summary>
        /// Another player moved blocks: the record's cells go along (UndoHistory.Follow.cs).
        /// <paramref name="undone"/>: the grid is as before the step now, not as after it.
        /// </summary>
        public virtual void Follow(Trail trail, bool undone)
        {
        }
    }

    /// <summary>
    /// Grids brought back by an undo get the id they had, unless that id is still taken (an entity closes at the end of
    /// the frame). Then they get a new one, and records that name the old id find the grid by it here.
    /// </summary>
    private static readonly Dictionary<long, long> RenumberedGrids = new Dictionary<long, long>();

    private static MyCubeGrid FindGrid(long id)
    {
        while (RenumberedGrids.TryGetValue(id, out var renumbered))
            id = renumbered;

        return MyEntities.TryGetEntityById(id, out MyCubeGrid grid) && !grid.MarkedForClose ? grid : null;
    }

    private static MySlimBlock FindBlock(MyCubeGrid grid, Vector3I min, string subtype)
    {
        var block = grid?.GetCubeBlock(min);
        return block != null && block.Min == min && block.BlockDefinition.Id.SubtypeName == subtype ? block : null;
    }

    private static MySlimBlock FindBlock(MyCubeGrid grid, MyObjectBuilder_CubeBlock builder) => FindBlock(grid, builder.Min, builder.SubtypeName);

    /// <summary>The cells a block's object builder covers.</summary>
    private static BoundingBoxI CellsOf(MyObjectBuilder_CubeBlock builder)
    {
        Vector3I min = builder.Min;
        var definition = MyDefinitionManager.Static.GetCubeBlockDefinition(builder.GetId());
        MySlimBlock.ComputeMax(definition, builder.BlockOrientation, ref min, out var max);
        return new BoundingBoxI(min, max);
    }

    /// <summary>Moves and turns the block a builder makes.</summary>
    private static void Transform(MyObjectBuilder_CubeBlock builder, MatrixI transform)
    {
        var min = CellTransform.Apply(transform, CellsOf(builder)).Min;
        var orientation = (MyBlockOrientation)builder.BlockOrientation;
        builder.BlockOrientation = MatrixI.Transform(ref orientation, ref transform);
        builder.Min = min;
    }

    /// <summary>Blocks added, removed and painted on one grid that was there before and after.</summary>
    private sealed class BlockRecord : Record
    {
        public BlockRecord(long gridId) => GridId = gridId;

        public override long GridId { get; }

        public readonly List<SavedBlock> Before = new List<SavedBlock>();
        public readonly List<SavedBlock> After = new List<SavedBlock>();
        public readonly List<Paint> Paints = new List<Paint>();

        public override string Check(bool undo)
        {
            var grid = FindGrid(GridId);
            if (grid == null)
                return "its grid is gone";

            var remove = undo ? After : Before;
            var add = undo ? Before : After;
            var removing = new HashSet<MySlimBlock>();
            foreach (var saved in remove)
            {
                var block = FindBlock(grid, saved.Builder);
                if (block == null)
                    return $"a block of {grid.DisplayName} changed";
                removing.Add(block);
            }

            // What comes back needs its cells free, apart from what goes
            if (BlockMover.InTheWay(grid, add.Select(saved => CellsOf(saved.Builder)), removing).Count > 0)
                return $"something is in the way of {grid.DisplayName}'s blocks";

            return null;
        }

        public override Record Apply(bool undo, Outcome outcome)
        {
            var remove = undo ? After : Before;
            var add = undo ? Before : After;
            var grid = FindGrid(GridId);
            if (grid == null)
            {
                outcome.Left += remove.Count + add.Count + Paints.Count;
                return null;
            }

            var shared = SharedWorld.IsShared;
            var removing = remove.Select(saved => FindBlock(grid, saved.Builder)).Where(block => block != null).ToList();
            outcome.Left += remove.Count - removing.Count;

            // Others removed the rest of the grid: it goes and comes back whole
            if (shared && add.Count == 0 && removing.Count > 0 && removing.Count == grid.BlocksCount)
                return new GridRecord((MyObjectBuilder_CubeGrid)grid.GetObjectBuilder(copy: true), appeared: undo).Apply(undo, outcome);

            var done = new BlockRecord(GridId);
            foreach (var block in removing)
            {
                if (shared)
                    (undo ? done.After : done.Before).Add(SavedBlock.Of(grid, block));

                // Removed without the block builder's side effects (it drops inventories into space)
                GridWrites.Remove(block);
            }

            foreach (var saved in add)
            {
                var isFree = !shared || BlockMover.InTheWay(grid, new[] { CellsOf(saved.Builder) }, Array.Empty<MySlimBlock>()).Count == 0;
                var block = isFree ? saved.AddTo(grid) : null;
                if (block == null)
                {
                    outcome.Failed++;
                    continue;
                }

                (undo ? done.Before : done.After).Add(saved);
                outcome.Affected.Add(block);
            }

            foreach (var paint in Paints)
            {
                var block = grid.GetCubeBlock(paint.Min);
                var applied = block == null || block.Min != paint.Min ? default : shared ? paint.StillOn(block, undo) : paint;
                if (applied.IsEmpty)
                {
                    outcome.Left++;
                    continue;
                }

                GridWrites.Paint(block, undo ? applied.OldColor : applied.NewColor, undo ? applied.OldSkin : applied.NewSkin);
                done.Paints.Add(applied);
                outcome.Affected.Add(block);
            }

            return done.Before.Count + done.After.Count + done.Paints.Count == 0 ? null : done;
        }

        public override void Follow(Trail trail, bool undone)
        {
            if (!trail.IsOn(GridId))
                return;

            for (var i = 0; i < Paints.Count; i++)
                Paints[i] = Paints[i].At(trail.Place(Paints[i].Min));

            // Blocks the step placed were not there before it, and those it replaced were in their place
            var placed = new Dictionary<Vector3I, MatrixI>();
            foreach (var saved in undone ? Before : After)
            {
                Vector3I min = saved.Builder.Min;
                if (!trail.TryTake(min, out var transform))
                    continue;

                placed[min] = transform;
                Transform(saved.Builder, transform);
            }

            var absent = new List<SavedBlock>();
            foreach (var saved in undone ? After : Before)
            {
                Vector3I min = saved.Builder.Min;
                trail.TryTake(min, out _);
                if (!placed.TryGetValue(min, out var transform) && !trail.TryFindAbsent(min, out transform))
                {
                    absent.Add(saved);
                    continue;
                }

                trail.Add(CellsOf(saved.Builder), transform);
                Transform(saved.Builder, transform);
            }

            // Blocks that aren't there now go along with what is around them
            var boxes = absent.Select(saved => CellsOf(saved.Builder)).ToList();
            if (trail.Around(boxes) is not { } around)
                return;

            for (var i = 0; i < absent.Count; i++)
            {
                trail.TakeAlong(boxes[i], around, absent[i].Builder.SubtypeName);
                Transform(absent[i].Builder, around);
            }
        }
    }

    /// <summary>A grid that appeared (undo removes it) or went away (undo brings it back).</summary>
    private sealed class GridRecord : Record
    {
        private readonly MyObjectBuilder_CubeGrid builder;
        private readonly bool appeared;

        public GridRecord(MyObjectBuilder_CubeGrid builder, bool appeared)
        {
            this.builder = builder;
            this.appeared = appeared;
        }

        public override long GridId => builder.EntityId;

        public override string Check(bool undo)
        {
            var shouldExist = undo == appeared;
            var exists = FindGrid(GridId) != null;
            if (shouldExist && !exists)
                return $"the grid {builder.DisplayName} is gone";
            if (!shouldExist && exists)
                return $"the grid {builder.DisplayName} is still there";
            return null;
        }

        public override Record Apply(bool undo, Outcome outcome) => undo == appeared ? Remove(undo, outcome) : BringBack(outcome);

        private Record Remove(bool undo, Outcome outcome)
        {
            var grid = FindGrid(GridId);
            if (grid == null)
            {
                outcome.Left += builder.CubeBlocks.Count;
                return null;
            }

            var removed = this;
            if (SharedWorld.IsShared)
            {
                // What others built on it stays
                var own = builder.CubeBlocks.Select(block => FindBlock(grid, block)).Where(block => block != null).ToList();
                if (own.Count < grid.BlocksCount)
                {
                    outcome.Left += builder.CubeBlocks.Count - own.Count;
                    var part = new BlockRecord(GridId);
                    (undo ? part.After : part.Before).AddRange(own.Select(block => SavedBlock.Of(grid, block)));
                    return part.Apply(undo, outcome);
                }

                removed = new GridRecord((MyObjectBuilder_CubeGrid)grid.GetObjectBuilder(copy: true), appeared);
                EndHeldWith(grid);
            }

            grid.Close();
            return removed;
        }

        private Record BringBack(Outcome outcome)
        {
            if (FindGrid(GridId) != null)
            {
                outcome.Left += builder.CubeBlocks.Count;
                return null;
            }

            // Blocks keep their ids unless one is still taken: a block of the grid this one merged into, removed by
            // this undo, is only gone at the end of the frame. That block gets a new id.
            var copy = (MyObjectBuilder_CubeGrid)builder.Clone();
            foreach (var block in copy.CubeBlocks)
            {
                if (block.EntityId != 0 && MyEntities.EntityExists(block.EntityId))
                    block.EntityId = 0;
            }

            if (MyEntities.EntityExists(copy.EntityId))
                copy.EntityId = MyEntityIdentifier.AllocateId();

            if (MyEntities.CreateFromObjectBuilderAndAdd(copy, fadeIn: false) is not MyCubeGrid grid)
            {
                outcome.Failed += copy.CubeBlocks.Count;
                return null;
            }

            if (grid.EntityId != GridId)
                RenumberedGrids[GridId] = grid.EntityId;
            else
                RenumberedGrids.Remove(GridId);

            foreach (var block in grid.GetBlocks())
                SlimBlocks.ForgetDefaultName(block);
            outcome.Affected.AddRange(grid.GetBlocks());
            return this;
        }

        public override void Follow(Trail trail, bool undone)
        {
            if (!trail.IsOn(GridId))
                return;

            foreach (var block in builder.CubeBlocks)
            {
                if (trail.TryTake(block.Min, out var transform))
                    Transform(block, transform);
            }

            // Before it appeared there were no blocks on it
            trail.Clear();
        }
    }

    /// <summary>A block a step moved: the cells it had before, and how it moved.</summary>
    internal sealed class MovedBlock
    {
        public BoundingBoxI Before;
        public MatrixI Transform;
        public string Subtype;

        /// <summary>Another player removed it (or has not brought it back), it moves along once it is there again.</summary>
        public bool IsAbsent;

        public BoundingBoxI Cells(bool moved) => moved ? CellTransform.Apply(Transform, Before) : Before;

        public MatrixI Way(bool undo) => undo ? CellTransform.Inverse(Transform) : Transform;
    }

    /// <summary>Blocks moved or turned within their grid.</summary>
    internal sealed class MoveRecord : Record
    {
        private static long lastNumber;

        private readonly long number = ++lastNumber;
        private readonly List<MovedBlock> blocks;

        // Later moves by others that took all of these blocks along, so that this one is now undone in their direction
        private readonly HashSet<long> turnedBy = new HashSet<long>();

        public MoveRecord(long gridId, List<MovedBlock> blocks)
        {
            GridId = gridId;
            this.blocks = blocks;
        }

        public override long GridId { get; }

        private List<(MovedBlock Moved, MySlimBlock Block)> Find(MyCubeGrid grid, bool undo) =>
            blocks.Select(moved => (moved, FindBlock(grid, moved.Cells(moved: undo).Min, moved.Subtype))).ToList();

        private static bool AreFree(MyCubeGrid grid, List<(MovedBlock Moved, MySlimBlock Block)> found, bool undo) =>
            BlockMover.InTheWay(grid, found.Select(item => item.Moved.Cells(moved: !undo)), new HashSet<MySlimBlock>(found.Select(item => item.Block))).Count == 0;

        public override string Check(bool undo)
        {
            var grid = FindGrid(GridId);
            if (grid == null)
                return "its grid is gone";

            var found = Find(grid, undo);
            if (found.Any(item => item.Block == null))
                return $"a moved block of {grid.DisplayName} is gone";

            return AreFree(grid, found, undo) ? null : $"something is in the way of {grid.DisplayName}'s blocks";
        }

        public override Record Apply(bool undo, Outcome outcome)
        {
            var grid = FindGrid(GridId);
            if (grid == null)
            {
                outcome.Left += blocks.Count;
                return null;
            }

            var all = Find(grid, undo);
            var found = all.Where(item => item.Block != null).GroupBy(item => item.Block).Select(group => group.First()).ToList();
            var absent = all.Where(item => item.Block == null).Select(item => item.Moved).ToList();
            outcome.Left += absent.Count(moved => !moved.IsAbsent);
            if (found.Count == 0)
                return null;

            // Blocks that moved together stay together: they all go, or none does
            var cells = new HashSet<Vector3I>();
            if (SharedWorld.IsShared && (!found.SelectMany(item => CellBox.Cells(item.Moved.Cells(moved: !undo))).All(cells.Add) || !AreFree(grid, found, undo)))
            {
                outcome.Failed += found.Count;
                return null;
            }

            GridWrites.Move(grid, found.Select(item => (item.Block, item.Moved.Way(undo))).ToList());
            outcome.Affected.AddRange(found.Select(item => item.Block));
            absent.ForEach(moved => moved.IsAbsent = true);
            found.ForEach(item => item.Moved.IsAbsent = false);
            UndoHistory.Follow(grid, found.Select(item => (item.Moved.Cells(moved: undo), item.Moved.Way(undo))).ToList(), Acting.Current, this,
                absent.Select(moved => (moved.Cells(moved: undo), moved.Way(undo))).ToList());
            return this;
        }

        public override void Follow(Trail trail, bool undone)
        {
            if (!trail.IsOn(GridId))
                return;

            var left = blocks.Select(block => block.Cells(moved: undone).Min).ToList();
            var followed = new List<(MovedBlock Block, MatrixI Transform)>();
            foreach (var block in blocks)
            {
                if (trail.TryTake(block.Cells(moved: !undone).Min, out var transform))
                    followed.Add((block, transform));
            }

            // What is in the cells the blocks left came there later
            left.ForEach(min => trail.TryTake(min, out _));

            var turns = Turns(trail, followed);
            foreach (var (block, transform) in followed)
            {
                var beyond = block.Cells(moved: undone);
                var here = CellTransform.Apply(transform, block.Cells(moved: !undone));
                if (turns)
                    block.Transform = CellTransform.Then(CellTransform.Then(CellTransform.Inverse(transform), block.Transform), transform);
                block.Before = undone ? here : CellTransform.Apply(block.Way(undo: true), here);
                trail.Add(beyond, turns ? transform : CellTransform.Then(CellTransform.Then(block.Way(undo: undone), transform), block.Way(undo: !undone)));
            }
        }

        /// <summary>
        /// Whether this move turns along with the other one, or keeps its direction. Turns don't commute: of two moves one
        /// has to change for them to be undone in either order. It is the earlier one if the later took all of its blocks
        /// along, so that they are undone from where they are now. Otherwise the earlier one goes back as one piece, with
        /// the blocks moved since where they are in it, and it is the later one that changes.
        /// </summary>
        private bool Turns(Trail trail, List<(MovedBlock Block, MatrixI Transform)> followed)
        {
            if (followed.Count == 0)
                return false;

            if (!trail.IsNew)
                return trail.Move.number > number ? turnedBy.Contains(trail.Move.number) : !trail.Move.turnedBy.Contains(number);

            var turns = followed.Count >= blocks.Count(block => !block.IsAbsent) && followed.All(item => CellTransform.Equals(item.Transform, followed[0].Transform));
            if (turns && trail.Move != null)
                turnedBy.Add(trail.Move.number);
            return turns;
        }

        /// <summary>For the player's own steps beyond this one, when it could not be undone (or redone): its blocks stay where they are.</summary>
        public Trail Stuck(MyCubeGrid grid, bool undo) =>
            new Trail(grid, blocks.Select(block => (block.Cells(moved: !undo), block.Way(!undo))).ToList(), null, null, null);
    }

    /// <summary>A change to a grid's settings with its own undo and redo.</summary>
    private sealed class DelegateRecord : Record
    {
        private readonly string gridName;
        private readonly Func<MyCubeGrid, bool> undo;
        private readonly Func<MyCubeGrid, bool> redo;

        public DelegateRecord(MyCubeGrid grid, Func<MyCubeGrid, bool> undo, Func<MyCubeGrid, bool> redo)
        {
            GridId = grid.EntityId;
            gridName = grid.DisplayName;
            this.undo = undo;
            this.redo = redo;
        }

        public override long GridId { get; }

        public override string Check(bool undoing) => FindGrid(GridId) == null ? $"the grid {gridName} is gone" : null;

        public override Record Apply(bool undoing, Outcome outcome) => FindGrid(GridId) is { } grid && (undoing ? undo : redo)(grid) ? this : null;
    }

    /// <summary>
    /// A grid's subassemblies before and after the step. In a shared world only what differs between the two is undone,
    /// after the step's blocks (<see cref="ApplyAmongOthers"/>).
    /// </summary>
    private sealed class SubassemblyRecord : Record
    {
        private string before;
        private string after;

        public SubassemblyRecord(long gridId, string before, string after)
        {
            GridId = gridId;
            this.before = before;
            this.after = after;
        }

        public override long GridId { get; }

        public override string Check(bool undo) => FindGrid(GridId) == null ? "its grid is gone" : null;

        public override Record Apply(bool undo, Outcome outcome)
        {
            if (FindGrid(GridId) is not { } grid)
                return null;

            if (SharedWorld.IsShared)
                Subassemblies.Merge(grid, undo ? after : before, undo ? before : after);
            else
                Subassemblies.Restore(grid, undo ? before : after);
            return this;
        }

        /// <summary>One side only: the blocks may be at other cells on the other.</summary>
        public void Follow(Trail trail, bool undone, bool here)
        {
            if (!trail.IsOn(GridId))
                return;

            if (undone == here)
                before = Subassemblies.Follow(before, trail.Place);
            else
                after = Subassemblies.Follow(after, trail.Place);
        }
    }

    /// <summary>A block as it was, with the terminal groups it was in.</summary>
    private sealed class SavedBlock
    {
        public MyObjectBuilder_CubeBlock Builder;
        public List<string> Groups;

        /// <summary>
        /// The block as it is now. <paramref name="emptied"/>: its inventories are left out, because the block builder
        /// drops them into space when it removes the block, and they must not come back twice.
        /// </summary>
        public static SavedBlock Of(MyCubeGrid grid, MySlimBlock block, bool emptied = false)
        {
            var builder = block.GetObjectBuilder(copy: true);
            if (emptied)
                EmptyInventories(builder);

            return new SavedBlock { Builder = builder, Groups = TerminalGroups.Of(grid, block) };
        }

        private static void EmptyInventories(MyObjectBuilder_CubeBlock builder)
        {
            var components = builder.ComponentContainer?.Components;
            if (components == null)
                return;

            foreach (var data in components)
            {
                if (data.Component is MyObjectBuilder_Inventory inventory)
                    inventory.Items.Clear();
                else if (data.Component is MyObjectBuilder_InventoryAggregate aggregate)
                {
                    foreach (var inner in aggregate.Inventories.OfType<MyObjectBuilder_Inventory>())
                        inner.Items.Clear();
                }
            }
        }

        public MySlimBlock AddTo(MyCubeGrid grid)
        {
            var builder = (MyObjectBuilder_CubeBlock)Builder.Clone();
            if (builder.EntityId != 0 && MyEntities.EntityExists(builder.EntityId))
                builder.EntityId = 0;

            var block = GridWrites.Add(grid, builder);
            if (block == null)
                return null;

            TerminalGroups.Add(grid, block, Groups);
            return block;
        }
    }

    /// <summary>A block's colour and skin before and after, null for what the step didn't change.</summary>
    private struct Paint
    {
        public Vector3I Min;
        public Vector3? OldColor;
        public MyStringHash? OldSkin;
        public Vector3? NewColor;
        public MyStringHash? NewSkin;

        public bool IsEmpty => OldColor == null && OldSkin == null;

        public Paint At(Vector3I min)
        {
            var moved = this;
            moved.Min = min;
            return moved;
        }

        /// <summary>The part of it that is on the block as the step (or its undo) left it: nobody painted over it.</summary>
        public Paint StillOn(MySlimBlock block, bool undo)
        {
            var part = new Paint { Min = Min };
            if ((undo ? NewColor : OldColor) is { } color && Painter.SameColor(block.ColorMaskHSV, color))
                (part.OldColor, part.NewColor) = (OldColor, NewColor);
            if ((undo ? NewSkin : OldSkin) is { } skin && block.SkinSubtypeId == skin)
                (part.OldSkin, part.NewSkin) = (OldSkin, NewSkin);
            return part;
        }
    }
}
