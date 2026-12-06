using System.Collections.Generic;
using System.Linq;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Cube;
using VRageMath;

namespace ClientPlugin.Editor;

/// <summary>
/// A copy of selected blocks of one grid being placed: the blocks stay where they are, and applying adds a copy where
/// the see-through preview is, as one undo step. It starts on top of the blocks, so it has to be moved somewhere
/// free first. In symmetry mode the copy gets its symmetric copies.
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

        // Every part adds builders: the leading blocks' own, and those of their symmetric copies
        var lead = SymmetricCopies.Of(grid, blocks);
        Parts[0].Builders = lead.Builders;
        Parts[0].Sources = lead.Sources;
        foreach (var set in SymmetricCopies.Symmetric(grid, blocks))
            Parts.Add(new Part { Copy = set.Copy, Builders = set.Builders, Sources = set.Sources });
    }

    /// <summary>Starts placing a copy of the selection's leading blocks, which must be on one grid, on top of them. Null if they aren't.</summary>
    public static PendingCopy Start(SymmetrySplit split)
    {
        var blocks = split.Leads;
        if (blocks.Count == 0)
            return null;

        var grid = blocks[0].CubeGrid;
        if (grid == null || grid.Physics == null || blocks.Any(block => block.CubeGrid != grid))
            return null;

        var copy = new PendingCopy(grid, blocks);
        copy.CreateGhosts();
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

    /// <summary>Adds the copy and its symmetric copies, with their subassemblies, as one step.</summary>
    protected override List<MySlimBlock> ApplyTo(MyCubeGrid grid, out string message)
    {
        var outcome = Outcome;
        var status = Status;
        UndoHistory.Label("Copy {n}");
        var copied = new List<MySlimBlock>();
        var symmetric = 0;
        var skipped = 0;
        var newMins = new Dictionary<Vector3I, Vector3I>();
        foreach (var part in Parts)
        {
            var set = new SymmetricCopies.Set { Copy = part.Copy, Builders = part.Builders, Sources = part.Sources };
            var partMins = new Dictionary<Vector3I, Vector3I>();
            var added = SymmetricCopies.Add(grid, set, part.TransformFor(Transform), partMins, ref skipped);
            SymmetricCopies.CopySubassemblies(grid, partMins);
            if (part.Copy == null)
                copied.AddRange(added);
            else
                symmetric += added.Count;
        }

        UndoHistory.Commit();
        if (copied.Count == 0)
        {
            message = "The copy could not be added";
            return null;
        }

        var done = $"Copied {Counts.Blocks(copied.Count)}{(symmetric > 0 ? $" (+{symmetric} symmetric)" : "")}";
        message = outcome is MoveOutcome.Splits or MoveOutcome.LosesBlocks ? $"{done}. {status}: it splits off when the editor closes" : done;
        return copied;
    }
}
