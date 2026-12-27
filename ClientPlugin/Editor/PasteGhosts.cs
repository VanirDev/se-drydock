using System.Collections.Generic;
using System.Linq;
using ClientPlugin.Editor.ShipCores;
using ClientPlugin.UI;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Cube;
using VRageMath;

namespace ClientPlugin.Editor;

/// <summary>
/// While the paste preview sits on a grid that has symmetric copies (mirror mode, rotational symmetry), see-through
/// ghosts show where the paste's copies will go, red where one won't fit and will be left out (<see cref="CopyGhosts"/>).
/// <para>
/// On a world with the Ship Core Framework, the paste is checked against the grid's core limits as one placement: it
/// lands whole or not at all, and its symmetric copies are left out one by one. What won't land has red ghosts; while
/// the limits are off, what goes over them lands anyway and has amber ghosts. A paste merges into the grid, after
/// which the mod checks the whole group (<see cref="CorePass"/>): the blocks it would punish then are outlined, and
/// <see cref="Status"/> says so.
/// </para>
/// </summary>
public static class PasteGhosts
{
    private const int MaxShellCells = 6000;

    private static readonly CopyGhosts Ghosts = new CopyGhosts(MaxShellCells);
    private static readonly HashSet<Vector3I>[] NoFits = new HashSet<Vector3I>[0];

    private static string checkedKey;
    private static MyCubeGrid checkedGrid;
    private static readonly HashSet<Vector3I> RefusedCells = new HashSet<Vector3I>();
    private static readonly HashSet<Vector3I> OverCells = new HashSet<Vector3I>();
    private static readonly HashSet<(Vector3I, Vector3I)> RefusedCopies = new HashSet<(Vector3I, Vector3I)>();
    private static readonly HashSet<(Vector3I, Vector3I)> OverCopies = new HashSet<(Vector3I, Vector3I)>();
    private static readonly List<MySlimBlock> PunishedRemoved = new List<MySlimBlock>();
    private static readonly List<MySlimBlock> PunishedOther = new List<MySlimBlock>();

    /// <summary>Why a click won't paste here, null when it will.</summary>
    public static string Refused { get; private set; }

    /// <summary>A line about what pasting here does under the core limits, null when there is nothing to say.</summary>
    public static (string Text, Color Color)? Status { get; private set; }

    /// <summary>Lets go of the ghosts and the grid they were on, when the editor closes.</summary>
    public static void Reset()
    {
        Ghosts.Reset();
        ClearCheck();
    }

    /// <summary>Once per frame: the ghosts while pasting.</summary>
    public static void Draw(ScreenLines lines)
    {
        var grid = CopyPaste.IsPasting ? CopyPaste.Target : null;
        var previews = CopyPaste.PreviewGrids;

        // Copies are added only when the whole paste lands on the one grid
        if (grid == null || grid.MarkedForClose || previews.Count != 1 || !TryCellMapping(previews[0], grid, out var mapping))
        {
            Ghosts.Reset();
            ClearCheck();
            return;
        }

        var preview = previews[0];
        var key = $"{mapping.Translation} {mapping.Forward} {mapping.Up} {preview.BlocksCount}";
        Check(grid, key, () => Landed(preview, mapping));
        Ghosts.Draw(lines, grid, $"{key} {checkedKey}", () => Landed(preview, mapping),
            planned => RefusedCopies.Contains((planned.Cells.Min, planned.Cells.Max)), planned => OverCopies.Contains((planned.Cells.Min, planned.Cells.Max)));

        if (checkedGrid != grid)
            return;

        Overlay.DrawGhosts(lines, grid, NoFits, RefusedCells, OverCells, MaxShellCells);
        if (PunishedRemoved.Count > 0)
            Overlay.DrawShell(lines, PunishedRemoved, Overlay.RemovalColor, Overlay.RemovalColor * 0.2f, halo: true);
        if (PunishedOther.Count > 0)
            Overlay.DrawShell(lines, PunishedOther, Theme.Warning, Theme.Warning * 0.2f, halo: true);
    }

    private static void ClearCheck()
    {
        checkedKey = null;
        checkedGrid = null;
        RefusedCells.Clear();
        OverCells.Clear();
        RefusedCopies.Clear();
        OverCopies.Clear();
        PunishedRemoved.Clear();
        PunishedOther.Clear();
        Refused = null;
        Status = null;
    }

    /// <summary>The paste and its symmetric copies against the grid's core limits, again when it moves or the numbers change.</summary>
    private static void Check(MyCubeGrid grid, string key, System.Func<List<SymmetricCopies.Placement>> landed)
    {
        var state = CoreLimits.Of(grid);
        if (state == null)
        {
            ClearCheck();
            return;
        }

        key = $"{grid.EntityId} {key} {Symmetry.StateOf(grid)} {state.Key}";
        if (key == checkedKey)
            return;

        ClearCheck();
        checkedKey = key;
        checkedGrid = grid;
        var blocks = landed();
        var attempts = blocks.Select(block =>
        {
            var min = block.Min;
            MySlimBlock.ComputeMax(block.Definition, block.Orientation, ref min, out var max);
            return new Attempt { Definition = block.Definition, Orientation = block.Orientation, Cells = new BoundingBoxI(block.Min, max) };
        }).ToList();

        foreach (var planned in SymmetricCopies.Plan(grid, blocks))
        {
            if (!planned.Fits)
                continue;

            var source = blocks[planned.Block];
            var placed = planned.Copy.Place(source.Min, source.Orientation, source.Definition);
            attempts.Add(new Attempt { Definition = placed.Definition, Orientation = placed.Orientation, Cells = planned.Cells, Source = planned.Block });
        }

        var check = CoreCheck.Run(state, grid, attempts);
        foreach (var attempt in attempts.Where(attempt => attempt.Result.Refused))
            Mark(attempt, RefusedCells, RefusedCopies);

        if (!state.Enforced)
        {
            var budget = new CoreBudget(state);
            foreach (var attempt in attempts.Where(attempt => !attempt.Result.Refused))
            {
                if (budget.TakeAnyway(attempt.Definition, attempt.Orientation, grid).Refused)
                    Mark(attempt, OverCells, OverCopies);
            }
        }

        var refusal = attempts.FirstOrDefault(attempt => attempt.Source < 0 && attempt.Result.Refused)?.Result ?? Refusal.None;
        if (refusal.Refused)
        {
            Refused = refusal.Text(state);
            Status = ($"Won't be pasted. {Refused}", Theme.Bad);
            return;
        }

        var copiesLeftOut = check.Failed;
        if (state.Punishes)
        {
            var hits = CorePass.Run(state).Where(hit => hit.Changes).ToList();
            foreach (var hit in hits)
                (hit.Limit.Deletes ? PunishedRemoved : PunishedOther).Add(hit.Block);

            var effect = CorePass.Effect(hits);
            if (effect.Length > 0)
            {
                Status = ($"Pasting here {effect} over the core limits", Theme.Warning);
                return;
            }
        }

        if (copiesLeftOut > 0)
            Status = ($"{copiesLeftOut} of {attempts.Count} won't be pasted. {check.Attempts.First(attempt => attempt.Result.Refused).Result.Text(state)}", Theme.Warning);
    }

    private static void Mark(Attempt attempt, HashSet<Vector3I> cells, HashSet<(Vector3I, Vector3I)> copies)
    {
        if (attempt.Source < 0)
            cells.UnionWith(CellBox.Cells(attempt.Cells));
        else
            copies.Add((attempt.Cells.Min, attempt.Cells.Max));
    }

    /// <summary>The preview's blocks as they will land on the grid.</summary>
    private static List<SymmetricCopies.Placement> Landed(MyCubeGrid preview, MatrixI mapping)
    {
        var result = new List<SymmetricCopies.Placement>();
        foreach (var block in preview.GetBlocks())
        {
            var orientation = block.Orientation;
            var min = CellTransform.Apply(mapping, CellBox.Of(block)).Min;
            result.Add(new SymmetricCopies.Placement(min, MatrixI.Transform(ref orientation, ref mapping), block.BlockDefinition));
        }

        return result;
    }

    /// <summary>
    /// The preview's cells in the grid's cells, when they line up: the same grid size, turned by whole quarter turns,
    /// and shifted by whole cells. The game only pastes onto a grid then.
    /// </summary>
    private static bool TryCellMapping(MyCubeGrid from, MyCubeGrid to, out MatrixI mapping)
    {
        mapping = default;
        if (from.GridSizeEnum != to.GridSizeEnum)
            return false;

        var relative = from.WorldMatrix * to.PositionComp.WorldMatrixNormalizedInv;
        var forward = Base6Directions.GetClosestDirection((Vector3)relative.Forward);
        var up = Base6Directions.GetClosestDirection((Vector3)relative.Up);
        if (Vector3.Dot((Vector3)relative.Forward, Base6Directions.GetVector(forward)) < 0.999f
            || Vector3.Dot((Vector3)relative.Up, Base6Directions.GetVector(up)) < 0.999f)
            return false;

        var offset = relative.Translation / to.GridSize;
        var cells = new Vector3I((int)System.Math.Round(offset.X), (int)System.Math.Round(offset.Y), (int)System.Math.Round(offset.Z));
        if ((offset - (Vector3D)cells).AbsMax() > 0.05)
            return false;

        mapping = new MatrixI(ref cells, forward, up);
        return true;
    }
}
