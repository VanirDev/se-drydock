using System.Collections.Generic;
using System.Linq;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Cube;
using VRage.Game.ModAPI;
using VRageMath;

namespace ClientPlugin.Editor;

/// <summary>
/// A copy of selected blocks of one grid being placed: the blocks stay where they are, and applying adds a copy where
/// the see-through preview is, as one undo step. It starts on top of the blocks, so it has to be moved somewhere
/// free first.
/// </summary>
public sealed class PendingCopy : PendingTransform
{
    private static readonly HashSet<MySlimBlock> NothingLeaves = new HashSet<MySlimBlock>();

    // The pieces the grid is in without the copy
    private readonly int piecesBefore;

    private PendingCopy(MyCubeGrid grid, List<MySlimBlock> blocks)
        : base(grid, blocks)
    {
        piecesBefore = GridConnectivity.Pieces(grid).Count;
    }

    /// <summary>Starts placing a copy of blocks that are all on one grid, on top of them. Null if they aren't on one grid.</summary>
    public static PendingCopy Start(IEnumerable<MySlimBlock> selected)
    {
        var blocks = selected.ToList();
        if (blocks.Count == 0)
            return null;

        var grid = blocks[0].CubeGrid;
        if (grid == null || grid.Physics == null || blocks.Any(block => block.CubeGrid != grid))
            return null;

        var copy = new PendingCopy(grid, blocks);
        copy.CreateGhost();
        return copy;
    }

    public override string Verb => "Copying";

    public override string CancelledMessage => "Copy cancelled";

    public override bool DropWhenUnchanged => false;

    protected override string UnchangedStatus => "On top of the original, move it somewhere free";

    protected override ICollection<MySlimBlock> Leaving => NothingLeaves;

    /// <summary>A copy only adds blocks; it splits off if it doesn't hold on to the grid.</summary>
    protected override MoveOutcome CheckPieces()
    {
        var loose = GridConnectivity.LooseCopyPieces(Grid, Blocks, Transform, out var lost);
        if (loose == 0)
            return MoveOutcome.Free;

        PiecesAfter = piecesBefore + loose;
        LostBlocks = lost;
        return lost > 0 ? MoveOutcome.LosesBlocks : MoveOutcome.Splits;
    }

    /// <summary>Adds the copy: the blocks' object builders with new ids (as a paste gets them), moved and turned.</summary>
    protected override List<MySlimBlock> ApplyTo(MyCubeGrid grid, out string message)
    {
        var transform = Transform;
        var outcome = Outcome;
        var status = Status;
        var part = CopyPaste.BuildPart(grid, Blocks);
        MyEntities.RemapObjectBuilder(part);

        UndoHistory.Label("Copy {n}");
        var copied = new List<MySlimBlock>();
        var newMins = new Dictionary<Vector3I, Vector3I>();
        foreach (var builder in part.CubeBlocks)
        {
            var source = grid.GetCubeBlock(builder.Min);
            if (source == null)
                continue;

            var orientation = source.Orientation;
            builder.BlockOrientation = MatrixI.Transform(ref orientation, ref transform);
            builder.Min = CellTransform.Apply(transform, CellBox.Of(source)).Min;
            if (((IMyCubeGrid)grid).AddBlock(builder, false) is MySlimBlock added)
            {
                copied.Add(added);
                newMins[source.Min] = added.Min;
            }
        }

        // The copy gets its own subassemblies, of the subassemblies' members that were copied
        var copies = Subassemblies.CopiesWithin(grid, newMins.Keys);
        foreach (var copy in copies)
            copy.Members = new HashSet<Vector3I>(copy.Members.Select(min => newMins[min]));
        Subassemblies.AddCopies(grid, copies);

        UndoHistory.Commit();
        if (copied.Count == 0)
        {
            message = "The copy could not be added";
            return null;
        }

        var done = $"Copied {Counts.Blocks(copied.Count)}";
        message = outcome is MoveOutcome.Splits or MoveOutcome.LosesBlocks ? $"{done}. {status}: it splits off when the editor closes" : done;
        return copied;
    }
}
