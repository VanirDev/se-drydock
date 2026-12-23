using System.Collections.Generic;
using System.Linq;
using Sandbox.Common.ObjectBuilders;
using Sandbox.Definitions;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Cube;
using VRage.Game;
using VRage.ObjectBuilders;
using VRageMath;

namespace ClientPlugin.Editor;

/// <summary>
/// Adding copies of blocks: a copy in place (<see cref="PendingCopy"/>) and, in symmetry mode, the symmetric copies
/// of a copy or a paste. Each set of copies gets new entity ids the way a paste does, so references between the
/// copied blocks are kept, and copies of subassemblies.
/// </summary>
public static class SymmetricCopies
{
    /// <summary>Blocks to add: object builders at the cells they start on, and the min of the block each copies.</summary>
    public sealed class Set
    {
        public SymmetryCopy Copy;
        public List<MyObjectBuilder_CubeBlock> Builders = new List<MyObjectBuilder_CubeBlock>();
        public List<Vector3I> Sources = new List<Vector3I>();
    }

    /// <summary>The blocks themselves, as a set of copies of them in place.</summary>
    public static Set Of(MyCubeGrid grid, List<MySlimBlock> blocks)
    {
        var set = new Set();
        foreach (var builder in CopyPaste.BuildPart(grid, blocks).CubeBlocks)
        {
            set.Builders.Add(builder);
            set.Sources.Add(builder.Min);
        }

        return set;
    }

    /// <summary>A block to copy: where it is or will be on the grid, turned how, and its kind.</summary>
    public readonly record struct Placement(Vector3I Min, MyBlockOrientation Orientation, MyCubeBlockDefinition Definition)
    {
        public static Placement Of(MySlimBlock block) => new Placement(block.Min, block.Orientation, block.BlockDefinition);

        public BoundingBoxI Cells
        {
            get
            {
                var min = Min;
                MySlimBlock.ComputeMax(Definition, Orientation, ref min, out var max);
                return new BoundingBoxI(min, max);
            }
        }
    }

    /// <summary>One symmetric copy of one of the blocks <see cref="Plan"/> was given (by its index), and whether it fits.</summary>
    public readonly record struct Planned(SymmetryCopy Copy, int Block, BoundingBoxI Cells, bool Fits);

    /// <summary>
    /// Where the symmetric copies of the blocks go on the grid (<see cref="SymmetryCopy.CellsOf"/>), in the order they
    /// are added: each symmetric copy of the grid in turn, block by block. A copy on exactly the cells of one of the
    /// blocks or of a copy before it is left out: a block on a plane is its own copy, and a symmetric selection has
    /// its copies already. A copy that overlaps the blocks, a copy before it or a block of the grid won't fit.
    /// </summary>
    public static List<Planned> Plan(MyCubeGrid grid, IReadOnlyList<Placement> blocks)
    {
        var result = new List<Planned>();
        var boxes = blocks.Select(block => block.Cells).ToList();
        var taken = new HashSet<(Vector3I, Vector3I)>(boxes.Select(box => (box.Min, box.Max)));
        var used = new HashSet<Vector3I>(boxes.SelectMany(CellBox.Cells));
        foreach (var copy in Symmetry.Of(grid))
        {
            for (var i = 0; i < blocks.Count; i++)
            {
                var box = copy.CellsOf(blocks[i].Min, blocks[i].Orientation, blocks[i].Definition);
                if (!taken.Add((box.Min, box.Max)))
                    continue;

                var cells = CellBox.Cells(box).ToList();
                var fits = !cells.Any(cell => used.Contains(cell) || grid.CubeExists(cell));
                if (fits)
                    used.UnionWith(cells);
                result.Add(new Planned(copy, i, box, fits));
            }
        }

        return result;
    }

    /// <summary>The symmetric copies of the blocks, one set per symmetric copy of the grid, as <see cref="Plan"/> plans them.</summary>
    public static List<Set> Symmetric(MyCubeGrid grid, List<MySlimBlock> blocks)
    {
        var sets = new Dictionary<SymmetryCopy, Set>();
        foreach (var planned in Plan(grid, blocks.Select(Placement.Of).ToList()))
        {
            if (!sets.TryGetValue(planned.Copy, out var set))
                sets[planned.Copy] = set = new Set { Copy = planned.Copy };

            var block = blocks[planned.Block];
            set.Builders.Add(planned.Copy.Builder(block.GetObjectBuilder(copy: true), block.BlockDefinition));
            set.Sources.Add(block.Min);
        }

        return sets.Values.ToList();
    }

    /// <summary>The cells a block's object builder covers.</summary>
    public static BoundingBoxI Cells(MyObjectBuilder_CubeBlock builder)
    {
        Vector3I min = builder.Min;
        var definition = MyDefinitionManager.Static.GetCubeBlockDefinition(builder.GetId());
        MySlimBlock.ComputeMax(definition, builder.BlockOrientation, ref min, out var max);
        return new BoundingBoxI(min, max);
    }

    /// <summary>
    /// Adds the set moved by the transform, with new ids. Blocks whose cells are taken are left out and counted in
    /// <paramref name="skipped"/>. <paramref name="newMins"/> gets where each copied block's copy went.
    /// </summary>
    public static List<MySlimBlock> Add(MyCubeGrid grid, Set set, MatrixI transform, Dictionary<Vector3I, Vector3I> newMins, ref int skipped)
    {
        // New ids for the set together, keeping references between its blocks
        var holder = MyObjectBuilderSerializer.CreateNewObject<MyObjectBuilder_CubeGrid>();
        holder.CubeBlocks = set.Builders.Select(builder => (MyObjectBuilder_CubeBlock)builder.Clone()).ToList();
        MyEntities.RemapObjectBuilder(holder);

        var added = new List<MySlimBlock>();
        for (var i = 0; i < holder.CubeBlocks.Count; i++)
        {
            var builder = holder.CubeBlocks[i];
            var cells = CellTransform.Apply(transform, Cells(builder));
            var orientation = (MyBlockOrientation)builder.BlockOrientation;
            builder.BlockOrientation = MatrixI.Transform(ref orientation, ref transform);
            builder.Min = cells.Min;

            // A number of its own, which its default name is made from
            if (builder is MyObjectBuilder_TerminalBlock terminal)
                terminal.NumberInGrid = 0;

            if (CellBox.Cells(cells).Any(grid.CubeExists) || GridWrites.Add(grid, builder) is not { } block)
            {
                skipped++;
                continue;
            }

            added.Add(block);
            newMins[set.Sources[i]] = block.Min;
        }

        return added;
    }

    /// <summary>The copies of the subassemblies among the copied blocks, at the copies' cells.</summary>
    public static void CopySubassemblies(MyCubeGrid grid, Dictionary<Vector3I, Vector3I> newMins)
    {
        var inside = SubassemblyScope.OpenIn(grid);
        var copies = Subassemblies.CopiesWithin(grid, newMins.Keys, inside);
        foreach (var copy in copies)
            copy.Members = new HashSet<Vector3I>(copy.Members.Select(min => newMins[min]));
        Subassemblies.AddCopies(grid, copies, inside);
    }
}
