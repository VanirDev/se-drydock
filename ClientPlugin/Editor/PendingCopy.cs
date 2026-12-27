using System;
using System.Collections.Generic;
using System.Linq;
using ClientPlugin.Editor.ShipCores;
using ClientPlugin.UI;
using Sandbox.Definitions;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Cube;
using VRage.Game;
using VRageMath;

namespace ClientPlugin.Editor;

/// <summary>
/// An array of copies of selected blocks of one grid being placed, by a Ctrl + drag of the Move or Rotate gizmo: the
/// blocks stay where they are, and applying adds the copies where the see-through previews are, as one undo step. The
/// gizmo moves and turns the first copy; each further copy (<see cref="Count"/>) is the one before it moved and
/// turned the same way again. In symmetry mode every copy gets its symmetric copies.
/// <para>
/// On a world with the Ship Core Framework, the blocks it would refuse are left out one by one, in the order they are
/// added, as the symmetric copies of a placement are (<see cref="CoreBudget"/>). Their ghosts are red; while the limits
/// are off, those that go over a limit are added anyway and their ghosts are amber.
/// </para>
/// </summary>
public sealed class PendingCopy : PendingTransform
{
    private static readonly HashSet<MySlimBlock> NothingLeaves = new HashSet<MySlimBlock>();

    private PendingCopy(MyCubeGrid grid, List<MySlimBlock> blocks)
        : base(grid, blocks)
    {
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
        copy.SyncGhosts();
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

    public override string CancelledMessage => "Array cancelled";

    protected override string UnchangedStatus => "Move or Rotate to create an array";

    protected override ICollection<MySlimBlock> Leaving => NothingLeaves;

    // What the core rules say about each block added, by repeat, part and builder; null without the mod
    private Refusal[][][] refusals;
    private int refusedCount;
    private int addedCount;
    private Refusal firstRefusal;
    private readonly HashSet<Vector3I> refusedCells = new HashSet<Vector3I>();
    private readonly HashSet<Vector3I> overCells = new HashSet<Vector3I>();

    protected override MoveOutcome CheckCore(MoveOutcome outcome)
    {
        refusedCells.Clear();
        overCells.Clear();
        var state = CoreLimits.Of(Grid);
        refusals = state == null ? null : CheckCopies(state, refusedCells, overCells);
        if (refusals == null || refusedCount == 0)
            return outcome;
        return refusedCount == addedCount ? MoveOutcome.Refused : outcome;
    }

    /// <summary>
    /// Runs every block the copies add through the core rules in the order they are added, filling in the cells of
    /// those refused and, while the limits are off, of those that go over a limit.
    /// </summary>
    private Refusal[][][] CheckCopies(CoreState state, HashSet<Vector3I> refused, HashSet<Vector3I> over)
    {
        var budget = new CoreBudget(state);
        var anyway = state.Enforced ? null : new CoreBudget(state);
        var result = new Refusal[RepeatTransforms.Count][][];
        refusedCount = 0;
        addedCount = 0;
        firstRefusal = Refusal.None;
        for (var repeat = 0; repeat < RepeatTransforms.Count; repeat++)
        {
            result[repeat] = new Refusal[Parts.Count][];
            for (var index = 0; index < Parts.Count; index++)
            {
                var part = Parts[index];
                var transform = part.TransformFor(RepeatTransforms[repeat]);
                result[repeat][index] = new Refusal[part.Builders.Count];
                for (var i = 0; i < part.Builders.Count; i++)
                {
                    var builder = part.Builders[i];
                    var definition = MyDefinitionManager.Static.GetCubeBlockDefinition(builder.GetId());
                    var orientation = (MyBlockOrientation)builder.BlockOrientation;
                    orientation = MatrixI.Transform(ref orientation, ref transform);
                    var cells = CellTransform.Apply(transform, BlockCells(builder));
                    var refusal = budget.Take(definition, orientation, Grid);
                    result[repeat][index][i] = refusal;
                    addedCount++;
                    if (refusal.Refused)
                    {
                        refusedCount++;
                        if (!firstRefusal.Refused)
                            firstRefusal = refusal;
                        refused?.UnionWith(CellBox.Cells(cells));
                    }
                    else if (anyway != null && anyway.TakeAnyway(definition, orientation, Grid).Refused)
                    {
                        over?.UnionWith(CellBox.Cells(cells));
                    }
                }
            }
        }

        return result;
    }

    protected override string RefusedStatus => CoreLimits.Of(Grid) is { } state ? firstRefusal.Text(state) : string.Empty;

    /// <summary>The blocks the core rules leave out, while others are added.</summary>
    public override string Warning =>
        refusals != null && refusedCount > 0 && refusedCount < addedCount && CoreLimits.Of(Grid) is { } state
            ? $"{refusedCount} of {addedCount} won't be added. {firstRefusal.Text(state)}"
            : null;

    public override void DrawCore(ScreenLines lines)
    {
        if (Outcome is MoveOutcome.Unchanged or MoveOutcome.Blocked)
            return;

        Overlay.DrawCellShell(lines, Grid, refusedCells, Overlay.RemovalColor, Overlay.RemovalColor * 0.2f, halo: true);
        Overlay.DrawCellShell(lines, Grid, overCells, Theme.Warning, Theme.Warning * 0.2f, halo: true);
    }

    /// <summary>A copy only adds blocks; it splits off if it doesn't hold on to the grid.</summary>
    protected override MoveOutcome CheckPieces()
    {
        var loose = GridConnectivity.LooseCopyPieces(Grid, Blocks, RepeatTransforms, out var lost);
        if (loose == 0)
            return MoveOutcome.Free;

        Disconnected = loose;
        LostBlocks = lost;
        return lost > 0 ? MoveOutcome.LosesBlocks : MoveOutcome.Splits;
    }

    /// <summary>
    /// Adds every copy and their symmetric copies, with their subassemblies, as one step; without the blocks the core
    /// rules refuse.
    /// </summary>
    protected override List<MySlimBlock> ApplyTo(MyCubeGrid grid, out string message)
    {
        var note = ClosingNote;
        var state = CoreLimits.Fresh(grid);
        var checks = state == null ? null : CheckCopies(state, null, null);
        var leftOut = checks == null ? 0 : refusedCount;
        var reason = leftOut > 0 ? firstRefusal.Text(state) : null;
        UndoHistory.Label("Copy {n}");
        var copied = new List<MySlimBlock>();
        var symmetric = 0;
        var skipped = 0;
        for (var repeat = 0; repeat < RepeatTransforms.Count; repeat++)
        {
            var transform = RepeatTransforms[repeat];
            for (var index = 0; index < Parts.Count; index++)
            {
                var part = Parts[index];
                var set = new SymmetricCopies.Set { Copy = part.Copy };
                for (var i = 0; i < part.Builders.Count; i++)
                {
                    if (checks != null && checks[repeat][index][i].Refused)
                        continue;
                    set.Builders.Add(part.Builders[i]);
                    set.Sources.Add(part.Sources[i]);
                }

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
            message = reason != null ? $"Not added. {reason}" : "The copy could not be added";
            return null;
        }

        var copies = Repeats == 1 ? "1 copy" : $"{Repeats} copies";
        var symmetricNote = symmetric > 0 ? $", +{symmetric} symmetric" : "";
        var done = reason == null
            ? $"Added {copies} ({Counts.Blocks(copied.Count)}{symmetricNote})"
            : $"Added {Counts.Blocks(copied.Count)}{symmetricNote} of {copies}. {Counts.Blocks(leftOut)} left out: {reason}";
        message = note != null ? $"{done}. {note}" : done;
        return copied;
    }
}
