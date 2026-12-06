using System;
using System.Collections.Generic;
using System.Linq;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Cube;
using VRage.Game.Entity;

namespace ClientPlugin.Editor;

/// <summary>
/// Moving and turning selected blocks of one grid. The real blocks are faded while the see-through copy shows where
/// they go. Applying moves the very same blocks (<see cref="BlockMover"/>), keeping their state (inventories,
/// settings, names, ids), as one undo step. In symmetry mode their symmetric copies move along, mirrored.
/// </summary>
public sealed class PendingMove : PendingTransform
{
    private const float OriginalDithering = 0.6f;

    private readonly HashSet<MySlimBlock> moving;
    private readonly Dictionary<MySlimBlock, Part> partOf = new Dictionary<MySlimBlock, Part>();
    private readonly int piecesBefore;
    private readonly int lostBefore;

    private PendingMove(MyCubeGrid grid, SymmetrySplit split)
        : base(grid, split.Leads)
    {
        foreach (var (copy, blocks) in split.Copies)
            Parts.Add(new Part { Copy = copy, Blocks = blocks });

        foreach (var part in Parts)
        {
            foreach (var block in part.Blocks)
                partOf[block] = part;
        }

        moving = new HashSet<MySlimBlock>(partOf.Keys);
        piecesBefore = GridConnectivity.CountPieces(grid, moving, CellTransform.Identity, out lostBefore);
    }

    /// <summary>Starts moving the selection's blocks with their symmetric copies, which must be on one grid; null if they aren't.</summary>
    public static PendingMove Start(SymmetrySplit split)
    {
        var blocks = split.All.ToList();
        if (blocks.Count == 0)
            return null;

        var grid = blocks[0].CubeGrid;
        if (grid == null || grid.Physics == null || blocks.Any(block => block.CubeGrid != grid))
            return null;

        var move = new PendingMove(grid, split);
        move.CreateGhosts();
        move.SetOriginalsFaded(true);
        return move;
    }

    public override string Verb => CellTransform.IsTurn(Transform) ? "Turning" : "Moving";

    public override string CancelledMessage => "Move cancelled";

    public override bool DropWhenUnchanged => true;

    protected override string UnchangedStatus => "Not moved yet";

    protected override ICollection<MySlimBlock> Leaving => moving;

    protected override MoveOutcome CheckPieces()
    {
        PiecesAfter = GridConnectivity.CountPieces(Grid, moving, block => partOf[block].TransformFor(Transform), out var lost);
        LostBlocks = Math.Max(0, lost - lostBefore);
        return LostBlocks > 0 ? MoveOutcome.LosesBlocks : PiecesAfter > piecesBefore ? MoveOutcome.Splits : MoveOutcome.Free;
    }

    protected override List<MySlimBlock> ApplyTo(MyCubeGrid grid, out string message)
    {
        var transform = Transform;
        var moves = Parts.SelectMany(part => part.Blocks.Select(block => (block, part.TransformFor(transform)))).ToList();
        var outcome = Outcome;
        var status = Status;
        SetOriginalsFaded(false);

        var verb = CellTransform.IsTurn(transform) ? "Turn" : "Move";
        UndoHistory.MoveBlocks(grid, moves, $"{verb} {Counts.Blocks(moves.Count)}");

        var symmetric = SymmetricCount > 0 ? $" (+{SymmetricCount} symmetric)" : "";
        var done = $"{(CellTransform.IsTurn(transform) ? "Turned" : "Moved")} {Counts.Blocks(Blocks.Count)}{symmetric}";
        message = outcome is MoveOutcome.Splits or MoveOutcome.LosesBlocks ? $"{done}. {status}: it splits when the editor closes" : done;
        return Blocks;
    }

    public override void Dispose()
    {
        base.Dispose();
        SetOriginalsFaded(false);
    }

    /// <summary>Fades the blocks that are being moved, so the see-through copy reads as where they go.</summary>
    private void SetOriginalsFaded(bool faded)
    {
        var dithering = faded ? OriginalDithering : 0f;
        foreach (var block in moving)
        {
            if (block.CubeGrid == null || block.CubeGrid.Closed || block.Dithering == dithering)
                continue;

            block.Dithering = dithering;
            block.UpdateVisual(updatePhysics: false);
            if (block.FatBlock != null)
                SetSubpartTransparency(block.FatBlock, dithering);
        }
    }

    private static void SetSubpartTransparency(MyEntity entity, float transparency)
    {
        if (entity.Subparts == null)
            return;

        foreach (var subpart in entity.Subparts.Values)
        {
            subpart.Render.Transparency = transparency;
            subpart.Render.RemoveRenderObjects();
            subpart.Render.AddRenderObjects();
            SetSubpartTransparency(subpart, transparency);
        }
    }
}
