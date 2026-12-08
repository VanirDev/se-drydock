using System.Collections.Generic;
using System.Linq;
using Sandbox.Definitions;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Cube;
using VRage.Game;
using VRage.Game.ModAPI;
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

    /// <summary>
    /// The symmetric copies of the blocks, one set per symmetric copy of the grid. A copy whose cells are those of
    /// one of the blocks, or of a copy planned already, is left out: a block on a plane is its own copy, and a
    /// symmetric selection has its copies already.
    /// </summary>
    public static List<Set> Symmetric(MyCubeGrid grid, List<MySlimBlock> blocks)
    {
        var sets = new List<Set>();
        var taken = new HashSet<(Vector3I, Vector3I)>(blocks.Select(block => (block.Min, block.Max)));
        foreach (var copy in Symmetry.Of(grid))
        {
            var set = new Set { Copy = copy };
            foreach (var block in blocks)
            {
                var box = copy.Apply(CellBox.Of(block));
                if (!taken.Add((box.Min, box.Max)))
                    continue;

                set.Builders.Add(copy.Builder(block.GetObjectBuilder(copy: true), block.BlockDefinition));
                set.Sources.Add(block.Min);
            }

            if (set.Builders.Count > 0)
                sets.Add(set);
        }

        return sets;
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
            if (CellBox.Cells(cells).Any(grid.CubeExists) || ((IMyCubeGrid)grid).AddBlock(builder, false) is not MySlimBlock block)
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
