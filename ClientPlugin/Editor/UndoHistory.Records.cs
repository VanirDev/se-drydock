using System.Collections.Generic;
using System.Linq;
using System.Text;
using Sandbox.Definitions;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Cube;
using VRage;
using VRage.Game;
using VRage.Game.ModAPI;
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

        internal List<Record> Records { get; }

        /// <summary>The selection before the step and after it (UndoHistory.Selection.cs).</summary>
        internal List<(long Grid, Vector3I Min, string Subtype)> SelectionBefore { get; set; }

        internal List<(long Grid, Vector3I Min, string Subtype)> SelectionAfter { get; set; }
    }

    /// <summary>A change a step undoes and redoes.</summary>
    internal abstract class Record
    {
        /// <summary>Why the record can't be applied now, null if it can.</summary>
        public abstract string Check(bool undo);

        /// <summary>Applies it, returns how many blocks failed.</summary>
        public abstract int Apply(bool undo, List<MySlimBlock> affected);

        /// <summary>Why the ship core mod would refuse blocks applying it puts back on a grid that stays, null if it wouldn't.</summary>
        public virtual string CoreRefusal(bool undo) => null;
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

    /// <summary>Blocks added, removed and painted on one grid that was there before and after.</summary>
    private sealed class BlockRecord : Record
    {
        public long GridId;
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

        public override string CoreRefusal(bool undo)
        {
            var add = undo ? Before : After;
            if (add.Count == 0)
                return null;

            var remove = undo ? After : Before;
            return ShipCores.CoreGate.RestoreRefusal(FindGrid(GridId), remove.Select(saved => saved.Builder), add.Select(saved => saved.Builder));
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
                    grid.RemoveBlock(block, updatePhysics: grid.Physics != null);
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
                var block = grid.GetCubeBlock(paint.Min);
                if (block == null || block.Min != paint.Min)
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

            // Blocks keep their ids unless one is still taken: a block of the grid this one merged into, removed by
            // this undo, is only gone at the end of the frame. That block gets a new id.
            var builder = (MyObjectBuilder_CubeGrid)Builder.Clone();
            foreach (var block in builder.CubeBlocks)
            {
                if (block.EntityId != 0 && MyEntities.EntityExists(block.EntityId))
                    block.EntityId = 0;
            }

            var originalId = Builder.EntityId;
            if (MyEntities.EntityExists(builder.EntityId))
                builder.EntityId = MyEntityIdentifier.AllocateId();

            if (MyEntities.CreateFromObjectBuilderAndAdd(builder, fadeIn: false) is not MyCubeGrid grid)
                return builder.CubeBlocks.Count;

            if (grid.EntityId != originalId)
                RenumberedGrids[originalId] = grid.EntityId;
            else
                RenumberedGrids.Remove(originalId);

            foreach (var block in grid.GetBlocks())
                SavedBlock.ForgetDefaultName(block);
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
        private readonly List<MatrixI> transforms;
        private readonly List<string> subtypes;

        public MoveRecord(long gridId, List<Vector3I> before, List<Vector3I> after, List<MatrixI> transforms, List<string> subtypes)
        {
            this.gridId = gridId;
            this.before = before;
            this.after = after;
            this.transforms = transforms;
            this.subtypes = subtypes;
        }

        private List<MySlimBlock> Blocks(MyCubeGrid grid, bool undo) =>
            (undo ? after : before).Select((min, i) => FindBlock(grid, min, subtypes[i])).ToList();

        private List<(MySlimBlock Block, MatrixI Transform)> Moves(List<MySlimBlock> blocks, bool undo) =>
            blocks.Select((block, i) => (block, undo ? CellTransform.Inverse(transforms[i]) : transforms[i])).ToList();

        public override string Check(bool undo)
        {
            var grid = FindGrid(gridId);
            if (grid == null)
                return "its grid is gone";

            var blocks = Blocks(grid, undo);
            if (blocks.Any(block => block == null))
                return $"a moved block of {grid.DisplayName} is gone";

            var moves = Moves(blocks, undo);
            if (BlockMover.InTheWay(grid, moves.Select(move => CellTransform.Apply(move.Transform, CellBox.Of(move.Block))), new HashSet<MySlimBlock>(blocks)).Count > 0)
                return $"something is in the way of {grid.DisplayName}'s blocks";

            return null;
        }

        public override int Apply(bool undo, List<MySlimBlock> affected)
        {
            var grid = FindGrid(gridId);
            var blocks = Blocks(grid, undo);
            BlockMover.Move(grid, Moves(blocks, undo));
            affected.AddRange(blocks);
            return 0;
        }
    }

    /// <summary>A change to a grid's settings with its own undo and redo.</summary>
    private sealed class DelegateRecord : Record
    {
        private readonly long gridId;
        private readonly string gridName;
        private readonly System.Action<MyCubeGrid> undo;
        private readonly System.Action<MyCubeGrid> redo;

        public DelegateRecord(MyCubeGrid grid, System.Action<MyCubeGrid> undo, System.Action<MyCubeGrid> redo)
        {
            gridId = grid.EntityId;
            gridName = grid.DisplayName;
            this.undo = undo;
            this.redo = redo;
        }

        public override string Check(bool undoing) => FindGrid(gridId) == null ? $"the grid {gridName} is gone" : null;

        public override int Apply(bool undoing, List<MySlimBlock> affected)
        {
            (undoing ? undo : redo)(FindGrid(gridId));
            return 0;
        }
    }

    /// <summary>A grid's subassemblies before and after the step.</summary>
    private sealed class SubassemblyRecord : Record
    {
        private readonly long gridId;
        private readonly string before;
        private readonly string after;

        public SubassemblyRecord(long gridId, string before, string after)
        {
            this.gridId = gridId;
            this.before = before;
            this.after = after;
        }

        public override string Check(bool undo) => FindGrid(gridId) == null ? "its grid is gone" : null;

        public override int Apply(bool undo, List<MySlimBlock> affected)
        {
            Subassemblies.Restore(FindGrid(gridId), undo ? before : after);
            return 0;
        }
    }

    /// <summary>A block as it was, with the terminal groups it was in.</summary>
    private sealed class SavedBlock
    {
        public MyObjectBuilder_CubeBlock Builder;
        public List<string> Groups;

        private static readonly HarmonyLib.AccessTools.FieldRef<MyTerminalBlock, StringBuilder> DefaultCustomName =
            HarmonyLib.AccessTools.FieldRefAccess<MyTerminalBlock, StringBuilder>("m_defaultCustomName");

        /// <summary>
        /// A block brought back gets a new number while it is set up, and its default name ("Thruster 20") is made
        /// from that before its own number is restored. Cleared, the name is made again from the restored number.
        /// </summary>
        public static void ForgetDefaultName(MySlimBlock block)
        {
            if (block.FatBlock is MyTerminalBlock terminal)
                DefaultCustomName(terminal)?.Clear();
        }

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

            var block = ((IMyCubeGrid)grid).AddBlock(builder, false) as MySlimBlock;
            if (block == null)
                return null;

            ForgetDefaultName(block);
            TerminalGroups.Add(grid, block, Groups);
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
}
