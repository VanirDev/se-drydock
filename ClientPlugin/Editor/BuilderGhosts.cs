using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Cube;
using VRageMath;

namespace ClientPlugin.Editor;

/// <summary>
/// See-through ghosts of the copies of what the block builder is about to do on a grid with symmetric copies
/// (<see cref="BuilderSymmetry"/>): the block in hand, or the line or plane of them being dragged, in the symmetric
/// colour, red where a copy won't fit; and the copies of an area being removed (Ctrl + right drag), in red.
/// </summary>
public static class BuilderGhosts
{
    // Above this many blocks in a drag, each copy is shown as a box around it
    private const int MaxShellBlocks = 400;

    private static readonly AccessTools.FieldRef<MyCubeBuilder, MyCubeBuilderGizmo> Gizmo =
        AccessTools.FieldRefAccess<MyCubeBuilder, MyCubeBuilderGizmo>("m_gizmo");

    private static readonly Func<MyBlockBuilderBase, MyCubeGrid> CurrentGrid =
        AccessTools.MethodDelegate<Func<MyBlockBuilderBase, MyCubeGrid>>(AccessTools.PropertyGetter(typeof(MyBlockBuilderBase), "CurrentGrid"));

    private static string shown;
    private static MyCubeGrid target;
    private static readonly List<HashSet<Vector3I>> Fits = new List<HashSet<Vector3I>>();
    private static readonly HashSet<Vector3I> Blocked = new HashSet<Vector3I>();
    private static readonly List<BoundingBoxI> Removals = new List<BoundingBoxI>();

    /// <summary>The copies the builder's next placement gets, and those that won't fit.</summary>
    public static int Copies { get; private set; }

    public static int Skipped { get; private set; }

    public static void Reset()
    {
        shown = null;
        target = null;
        Fits.Clear();
        Blocked.Clear();
        Removals.Clear();
        Copies = Skipped = 0;
    }

    /// <summary>Once per frame while a block is in hand: works the ghosts out again when the builder's target changed, and draws them.</summary>
    public static void Draw(MyCubeBuilder builder)
    {
        var grid = builder == null ? null : CurrentGrid(builder);
        var definition = builder?.CurrentBlockDefinition;
        var space = builder == null ? null : Gizmo(builder)?.SpaceDefault;
        if (grid == null || grid.MarkedForClose || definition == null || space == null || !space.Enabled)
        {
            Reset();
            return;
        }

        var orientation = new MyBlockOrientation(Base6Directions.GetForward(ref space.m_localMatrixAdd), Base6Directions.GetUp(ref space.m_localMatrixAdd));
        var key = $"{grid.EntityId} {definition.Id} {space.m_min} {orientation.Forward} {orientation.Up} {space.m_startBuild} {space.m_continueBuild} {space.m_startRemove} {Symmetry.StateOf(grid)} {grid.BlocksCount}";
        if (key != shown)
        {
            shown = key;
            Work(grid, definition, space, orientation);
        }

        if (target == null)
            return;

        foreach (var box in Removals)
            Overlay.DrawGhostBox(target, box, Overlay.RemovalColor);

        if (Copies + Skipped > MaxShellBlocks)
        {
            foreach (var cells in Fits)
                Overlay.DrawGhostBox(target, cells, Overlay.GhostColor);
            Overlay.DrawGhostBox(target, Blocked, Overlay.RemovalColor);
            return;
        }

        foreach (var cells in Fits)
            Overlay.DrawGhost(target, cells, Overlay.GhostColor);
        Overlay.DrawGhost(target, Blocked, Overlay.RemovalColor);
    }

    private static void Work(MyCubeGrid grid, Sandbox.Definitions.MyCubeBlockDefinition definition, MyCubeBuilderGizmo.MyGizmoSpaceProperties space, MyBlockOrientation orientation)
    {
        Fits.Clear();
        Blocked.Clear();
        Removals.Clear();
        Copies = Skipped = 0;
        target = null;

        var copies = Symmetry.Of(grid);
        if (copies.Count == 0)
            return;

        target = grid;

        // An area being removed: the same area of each copy
        if (space.m_startRemove.HasValue && space.m_continueBuild.HasValue)
        {
            var area = new BoundingBoxI(Vector3I.Min(space.m_startRemove.Value, space.m_continueBuild.Value), Vector3I.Max(space.m_startRemove.Value, space.m_continueBuild.Value));
            Removals.AddRange(copies.Select(copy => copy.Apply(area)));
            return;
        }

        // The block in hand, or the line or plane of them a drag places
        var mins = new List<Vector3I> { space.m_min };
        if (space.m_startBuild.HasValue && space.m_continueBuild.HasValue)
        {
            Vector3I.TransformNormal(ref definition.Size, ref space.m_localMatrixAdd, out var turned);
            var size = Vector3I.Abs(turned);
            MyBlockBuilderBase.ComputeSteps(space.m_startBuild.Value, space.m_continueBuild.Value, size, out var step, out var counter, out _);
            mins.Clear();
            for (var x = 0; x < counter.X; x++)
            for (var y = 0; y < counter.Y; y++)
            for (var z = 0; z < counter.Z; z++)
                mins.Add(space.m_min + new Vector3I(x, y, z) * step);
        }

        var placed = mins.Select(min =>
        {
            var at = min;
            MySlimBlock.ComputeMax(definition, orientation, ref at, out var max);
            return new BoundingBoxI(min, max);
        }).ToList();

        // As the copies are added after the placement, in the same order (BuilderSymmetry)
        var used = new HashSet<Vector3I>(placed.SelectMany(CellBox.Cells));
        foreach (var copy in copies)
        {
            var fit = new HashSet<Vector3I>();
            foreach (var box in placed)
            {
                var cells = CellBox.Cells(copy.CellsOf(box.Min, orientation, definition)).ToList();
                if (cells.Any(cell => used.Contains(cell) || grid.CubeExists(cell)))
                {
                    if (!cells.All(used.Contains))
                    {
                        Blocked.UnionWith(cells);
                        Skipped++;
                    }

                    continue;
                }

                used.UnionWith(cells);
                fit.UnionWith(cells);
                Copies++;
            }

            if (fit.Count > 0)
                Fits.Add(fit);
        }
    }
}
