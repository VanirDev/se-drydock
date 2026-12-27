using System;
using System.Collections.Generic;
using System.Linq;
using Sandbox.Definitions;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Cube;
using VRage.Game;
using VRageMath;

namespace ClientPlugin.Editor.ShipCores;

/// <summary>
/// The block in hand checked against the core limits of the grid it goes on, with its line or plane and its
/// symmetric copies (<see cref="BuilderEdits"/>), worked out again whenever the placement or the group's numbers
/// change. The ghosts of what won't be placed are red. While the limits are off, what goes over them is placed anyway
/// and its ghost is amber.
/// </summary>
public static class HandCheck
{
    private static string shownKey;
    private static readonly HashSet<(Vector3I, Vector3I)> RefusedCopies = new HashSet<(Vector3I, Vector3I)>();
    private static readonly HashSet<(Vector3I, Vector3I)> OverCopies = new HashSet<(Vector3I, Vector3I)>();

    // The cells of the block in hand (or its line or plane) that would be refused, or go over a limit
    private static readonly HashSet<Vector3I> RefusedCells = new HashSet<Vector3I>();
    private static readonly HashSet<Vector3I> OverCells = new HashSet<Vector3I>();
    private static readonly HashSet<Vector3I>[] NoFits = new HashSet<Vector3I>[0];

    /// <summary>The placement under the cursor, checked; null with nothing in hand or without the mod.</summary>
    public static CoreCheck Current { get; private set; }

    /// <summary>Changes whenever <see cref="Current"/> does.</summary>
    public static int Version { get; private set; }

    public static void Clear()
    {
        if (shownKey == null && Current == null)
            return;

        shownKey = null;
        Current = null;
        ClearMarks();
        Version++;
    }

    public static void Update(MyCubeGrid grid, string key, Func<List<SymmetricCopies.Placement>> placements)
    {
        var state = CoreLimits.Of(grid);
        if (state == null)
        {
            Clear();
            return;
        }

        key = $"{grid.EntityId} {key} {Symmetry.StateOf(grid)} {state.Key}";
        if (key == shownKey)
            return;

        shownKey = key;
        Version++;
        ClearMarks();

        var blocks = placements();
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
            attempts.Add(new Attempt
            {
                Definition = placed.Definition,
                Orientation = placed.Orientation,
                Cells = planned.Cells,
                Source = planned.Block,
            });
        }

        Current = CoreCheck.Run(state, grid, attempts);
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
    }

    private static void Mark(Attempt attempt, HashSet<Vector3I> cells, HashSet<(Vector3I, Vector3I)> copies)
    {
        if (attempt.Source < 0)
            cells.UnionWith(CellBox.Cells(attempt.Cells));
        else
            copies.Add((attempt.Cells.Min, attempt.Cells.Max));
    }

    private static void ClearMarks()
    {
        RefusedCopies.Clear();
        OverCopies.Clear();
        RefusedCells.Clear();
        OverCells.Clear();
    }

    /// <summary>The copy fits but the core limits would refuse it.</summary>
    public static bool IsRefused(SymmetricCopies.Planned planned) => RefusedCopies.Contains((planned.Cells.Min, planned.Cells.Max));

    /// <summary>The copy goes over a limit, and is placed anyway because the limits are off.</summary>
    public static bool IsOver(SymmetricCopies.Planned planned) => OverCopies.Contains((planned.Cells.Min, planned.Cells.Max));

    /// <summary>
    /// A ghost over the builder's own, as the copies' ghosts are drawn: red where the block in hand (or the line or
    /// plane of them) would be refused, amber where it goes over a limit while the limits are off.
    /// </summary>
    public static void Draw(ScreenLines lines, MyCubeGrid grid, int maxShellCells) =>
        Overlay.DrawGhosts(lines, grid, NoFits, RefusedCells, OverCells, maxShellCells);
}

/// <summary>
/// Leaves out the blocks the mod would refuse while the editor places them, instead of letting the mod remove and
/// refund them after: the block in hand (a block, or a line or plane of them, which is placed whole or not at all),
/// and its symmetric copies one by one. Says what was left out and why.
/// </summary>
public static class CoreGate
{
    /// <summary>Shows a message in the editor; set while the editor is open.</summary>
    public static Action<string> Notify;

    /// <summary>Adds a note after the editor's current message, set while the editor is open.</summary>
    public static Action<string> NotifyAfter;

    public static bool AllowLocations(MyCubeGrid grid, HashSet<MyCubeGrid.MyBlockLocation> locations)
    {
        var state = Gated(grid);
        if (state == null || locations == null || locations.Count == 0)
            return true;

        var budget = new CoreBudget(state);
        var refused = new List<MyCubeGrid.MyBlockLocation>();
        var first = Refusal.None;
        foreach (var location in locations)
        {
            var result = budget.Take(MyDefinitionManager.Static.GetCubeBlockDefinition(location.BlockDefinition), location.Orientation, grid);
            if (!result.Refused)
                continue;

            refused.Add(location);
            if (!first.Refused)
                first = result;
        }

        if (refused.Count == 0)
            return true;

        var total = locations.Count;
        foreach (var location in refused)
            locations.Remove(location);
        Tell(state, refused.Count, total, first);
        return locations.Count > 0;
    }

    public static bool AllowArea(MyCubeGrid grid, MyCubeGrid.MyBlockBuildArea area)
    {
        var state = Gated(grid);
        if (state == null)
            return true;

        var definition = MyDefinitionManager.Static.GetCubeBlockDefinition(area.DefinitionId);
        var orientation = new MyBlockOrientation(area.OrientationForward, area.OrientationUp);
        var count = area.BuildAreaSize.X * area.BuildAreaSize.Y * area.BuildAreaSize.Z;
        var budget = new CoreBudget(state);
        for (var i = 0; i < count; i++)
        {
            var result = budget.Take(definition, orientation, grid);
            if (result.Refused)
            {
                Tell(state, count, count, result);
                return false;
            }
        }

        return true;
    }

    /// <summary>Takes the copies the mod would refuse out of the sets, in the order they are added.</summary>
    public static void FilterCopies(MyCubeGrid grid, List<SymmetricCopies.Set> sets, int originals)
    {
        var state = Gated(grid);
        if (state == null)
            return;

        var budget = new CoreBudget(state);
        var total = originals;
        var refused = 0;
        var first = Refusal.None;
        foreach (var set in sets)
        {
            for (var i = 0; i < set.Builders.Count; i++)
            {
                total++;
                var builder = set.Builders[i];
                var result = budget.Take(MyDefinitionManager.Static.GetCubeBlockDefinition(builder.GetId()), (MyBlockOrientation)builder.BlockOrientation, grid);
                if (!result.Refused)
                    continue;

                refused++;
                if (!first.Refused)
                    first = result;
                set.Builders.RemoveAt(i);
                set.Sources.RemoveAt(i);
                i--;
            }
        }

        if (refused > 0)
            Tell(state, refused, total, first);
    }

    /// <summary>
    /// Why the mod would refuse blocks an undo or redo puts back on <paramref name="grid"/> after taking
    /// <paramref name="removed"/> off it, null if it wouldn't.
    /// </summary>
    public static string RestoreRefusal(MyCubeGrid grid, IEnumerable<MyObjectBuilder_CubeBlock> removed, IEnumerable<MyObjectBuilder_CubeBlock> added)
    {
        var state = Gated(grid);
        if (state == null)
            return null;

        var budget = new CoreBudget(state);
        foreach (var builder in removed)
            budget.Release(MyDefinitionManager.Static.GetCubeBlockDefinition(builder.GetId()), (MyBlockOrientation)builder.BlockOrientation, grid);
        foreach (var builder in added)
        {
            var result = budget.Take(MyDefinitionManager.Static.GetCubeBlockDefinition(builder.GetId()), (MyBlockOrientation)builder.BlockOrientation, grid);
            if (result.Refused)
                return result.Text(state);
        }

        return null;
    }

    /// <summary>
    /// The group's state while the editor places blocks on a world with the mod, else null. While the limits are off
    /// only the core rules apply (<see cref="CoreBudget.Take"/>).
    /// </summary>
    private static CoreState Gated(MyCubeGrid grid) => DrydockController.IsOpen && ScfApi.IsLoaded ? CoreLimits.Fresh(grid) : null;

    private static void Tell(CoreState state, int refused, int total, Refusal reason)
    {
        var head = refused == total ? "Not placed." : $"{refused} of {total} not placed.";
        Notify?.Invoke($"{head} {reason.Text(state)}");
    }
}
