using System;
using System.Collections.Generic;
using System.Linq;
using ClientPlugin.Editor.ShipCores;
using ClientPlugin.UI;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Cube;
using VRageMath;

namespace ClientPlugin.Editor;

/// <summary>
/// Moving and turning selected blocks of one grid. The real blocks are faded while the see-through copy shows where
/// they go. Applying moves the very same blocks (<see cref="BlockMover"/>), keeping their state (inventories,
/// settings, names, ids), as one undo step. In symmetry mode their symmetric copies move along, mirrored.
/// <para>
/// On a world with the Ship Core Framework, a move the mod would punish blocks for is refused (<see cref="MoveCoreCheck"/>),
/// and one after which it punishes blocks that break a limit already waits to be confirmed.
/// </para>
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
        move.SyncGhosts();
        move.SetOriginalsFaded(true);
        return move;
    }

    public override string CancelledMessage => "Move cancelled";

    protected override string UnchangedStatus => "Not moved yet";

    protected override ICollection<MySlimBlock> Leaving => moving;

    private MoveCoreCheck core;
    private readonly HashSet<Vector3I> breakingCells = new HashSet<Vector3I>();
    private readonly List<MySlimBlock> punishedRemoved = new List<MySlimBlock>();
    private readonly List<MySlimBlock> punishedOther = new List<MySlimBlock>();

    protected override MoveOutcome CheckCore(MoveOutcome outcome)
    {
        core = null;
        breakingCells.Clear();
        punishedRemoved.Clear();
        punishedOther.Clear();
        var state = CoreLimits.Of(Grid);
        if (state == null)
            return outcome;

        var transform = Transform;
        var moves = Parts.SelectMany(part => part.Blocks.Select(block => (block, part.TransformFor(transform)))).ToList();
        core = MoveCoreCheck.Run(state, Grid, moves);
        var turned = moves.ToDictionary(move => move.block, move => move.Item2);
        foreach (var block in core.Breaking.Where(block => block.CubeGrid == Grid))
        {
            var cells = turned.TryGetValue(block, out var blockTransform) ? CellTransform.Apply(blockTransform, CellBox.Of(block)) : CellBox.Of(block);
            breakingCells.UnionWith(CellBox.Cells(cells));
        }

        if (Warning != null)
        {
            foreach (var hit in core.Already.Where(hit => hit.Changes))
                (hit.Limit.Deletes ? punishedRemoved : punishedOther).Add(hit.Block);
        }

        return core.Refused ? MoveOutcome.Refused : outcome;
    }

    protected override string RefusedStatus => core == null ? string.Empty : core.Refusal.Text(core.State);

    public override string Warning
    {
        get
        {
            var effect = core is { Refused: false } ? core.Effect : string.Empty;
            return effect.Length == 0 ? null : $"{char.ToUpperInvariant(effect[0])}{effect.Substring(1)} over the core limits";
        }
    }

    /// <summary>
    /// The blocks the move makes break a core rule, where they would be: red when that refuses the move, amber while
    /// the limits are off. The blocks the mod punishes afterwards: red when it removes them, amber otherwise.
    /// </summary>
    public override void DrawCore(ScreenLines lines)
    {
        if (core == null || Outcome is MoveOutcome.Unchanged or MoveOutcome.Blocked)
            return;

        var color = core.Refused ? Overlay.RemovalColor : Theme.Warning;
        Overlay.DrawCellShell(lines, Grid, breakingCells, color, color * 0.2f, halo: true);
        if (punishedRemoved.Count > 0)
            Overlay.DrawShell(lines, punishedRemoved, Overlay.RemovalColor, Overlay.RemovalColor * 0.2f, halo: true);
        if (punishedOther.Count > 0)
            Overlay.DrawShell(lines, punishedOther, Theme.Warning, Theme.Warning * 0.2f, halo: true);
    }

    protected override MoveOutcome CheckPieces()
    {
        var piecesAfter = GridConnectivity.CountPieces(Grid, moving, block => partOf[block].TransformFor(Transform), out var lost);
        LostBlocks = Math.Max(0, lost - lostBefore);
        Disconnected = Math.Max(0, piecesAfter - piecesBefore);
        return LostBlocks > 0 ? MoveOutcome.LosesBlocks : Disconnected > 0 ? MoveOutcome.Splits : MoveOutcome.Free;
    }

    protected override List<MySlimBlock> ApplyTo(MyCubeGrid grid, out string message)
    {
        var transform = Transform;
        var moves = Parts.SelectMany(part => part.Blocks.Select(block => (block, part.TransformFor(transform)))).ToList();
        var note = ClosingNote;
        SetOriginalsFaded(false);

        var verb = CellTransform.IsTurn(transform) ? "Turn" : "Move";
        UndoHistory.MoveBlocks(grid, moves, $"{verb} {Counts.Blocks(moves.Count)}");

        var symmetric = SymmetricCount > 0 ? $" (+{SymmetricCount} symmetric)" : "";
        var done = $"{(CellTransform.IsTurn(transform) ? "Turned" : "Moved")} {Counts.Blocks(Blocks.Count)}{symmetric}";
        message = note != null ? $"{done}. {note}" : done;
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
            BlockLook.Set(block, SeeThrough.Moving, dithering);
    }
}
