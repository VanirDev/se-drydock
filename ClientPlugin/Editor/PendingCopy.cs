using System;
using System.Collections.Generic;
using System.Linq;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Cube;
using VRageMath;

namespace ClientPlugin.Editor;

/// <summary>
/// An array of copies of selected blocks of one grid being placed, by a Ctrl + drag of the Move or Rotate gizmo: the
/// blocks stay where they are, and applying adds the copies where the see-through previews are, as one undo step. The
/// gizmo moves and turns the first copy; each further copy (<see cref="Count"/>) is the one before it moved and
/// turned the same way again. In symmetry mode every copy gets its symmetric copies.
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

    /// <summary>The most copies an array makes.</summary>
    public const int MaxCopies = 100;

    // The most blocks all copies together may have, see-through copies included
    private const int MaxArrayBlocks = 20000;

    /// <summary>How many copies the array makes.</summary>
    public int Copies => Repeats;

    /// <summary>The most copies these blocks can have.</summary>
    public int CopyLimit => Math.Max(1, Math.Min(MaxCopies, MaxArrayBlocks / Math.Max(1, Count)));

    /// <summary>Sets how many copies the array makes, up to <see cref="CopyLimit"/>.</summary>
    public void SetCopies(int copies) => SetRepeats(MathHelper.Clamp(copies, 1, CopyLimit));

    public override string Verb => "Copying";

    public override string CancelledMessage => "Copy cancelled";

    protected override string UnchangedStatus => "On top of the original";

    protected override ICollection<MySlimBlock> Leaving => NothingLeaves;

    /// <summary>A copy only adds blocks; it splits off if it doesn't hold on to the grid.</summary>
    protected override MoveOutcome CheckPieces()
    {
        var loose = GridConnectivity.LooseCopyPieces(Grid, Blocks, RepeatTransforms(), out var lost);
        if (loose == 0)
            return MoveOutcome.Free;

        PiecesAfter = piecesBefore + loose;
        LostBlocks = lost;
        return lost > 0 ? MoveOutcome.LosesBlocks : MoveOutcome.Splits;
    }

    /// <summary>Adds every copy and their symmetric copies, with their subassemblies, as one step.</summary>
    protected override List<MySlimBlock> ApplyTo(MyCubeGrid grid, out string message)
    {
        var outcome = Outcome;
        var status = Status;
        UndoHistory.Label("Copy {n}");
        var copied = new List<MySlimBlock>();
        var symmetric = 0;
        var skipped = 0;
        foreach (var transform in RepeatTransforms())
        {
            foreach (var part in Parts)
            {
                var set = new SymmetricCopies.Set { Copy = part.Copy, Builders = part.Builders, Sources = part.Sources };
                var partMins = new Dictionary<Vector3I, Vector3I>();
                var added = SymmetricCopies.Add(grid, set, part.TransformFor(transform), partMins, ref skipped);
                SymmetricCopies.CopySubassemblies(grid, partMins);
                if (part.Copy == null)
                    copied.AddRange(added);
                else
                    symmetric += added.Count;
            }
        }

        UndoHistory.Commit();
        if (copied.Count == 0)
        {
            message = "The copy could not be added";
            return null;
        }

        var times = Repeats > 1 ? $" in {Repeats} copies" : "";
        var done = $"Copied {Counts.Blocks(copied.Count)}{times}{(symmetric > 0 ? $" (+{symmetric} symmetric)" : "")}";
        message = outcome is MoveOutcome.Splits or MoveOutcome.LosesBlocks ? $"{done}. {status}: it splits off when the editor closes" : done;
        return copied;
    }
}
