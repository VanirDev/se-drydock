using System;
using System.Collections.Generic;
using Sandbox.Engine.Physics;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Cube;
using Sandbox.Game.World;
using VRage.Game.Entity;
using VRageMath;

namespace ClientPlugin.Editor;

/// <summary>
/// Finds the grid and block under the mouse cursor: the nearest block whose model the ray from the camera through the
/// cursor passes through, glass included. The ray goes on through the open parts of blocks that don't fill their
/// cells, so the block seen behind them is the one picked. A block with no model triangles to aim at (some modded
/// models) is picked by its cells.
/// </summary>
public sealed class BlockPicker
{
    private const double MaxDistance = 5000;

    // How far out of its grid's cells a part of a block (a long barrel) is looked for
    private const double MaxOverhang = 50;

    // The ray is searched for grids a stretch at a time, so a ray into the open doesn't ask for everything in a box
    // thousands of metres wide
    private const double Stretch = 200;

    private readonly List<MyPhysics.HitInfo> hits = new List<MyPhysics.HitInfo>();
    private readonly List<MyEntity> nearby = new List<MyEntity>();
    private readonly HashSet<MyCubeGrid> considered = new HashSet<MyCubeGrid>();
    private readonly List<(double Entry, MyCubeGrid Grid)> entering = new List<(double Entry, MyCubeGrid Grid)>();
    private readonly List<Vector3I> cells = new List<Vector3I>();
    private readonly HashSet<MySlimBlock> tested = new HashSet<MySlimBlock>();

    public MyCubeGrid Grid { get; private set; }
    public MySlimBlock Block { get; private set; }
    public Vector3D HitPosition { get; private set; }

    /// <summary>The world normal of the surface the ray hit, turned toward the camera.</summary>
    public Vector3 HitNormal { get; private set; }

    public bool HasBlock => Block != null;

    /// <summary>Blocks the ray goes through as if they weren't there.</summary>
    public Predicate<MySlimBlock> PassesThrough { get; set; }

    public void Clear()
    {
        Grid = null;
        Block = null;
        HitPosition = Vector3D.Zero;
        HitNormal = Vector3.Zero;
    }

    public void Update(Vector2 cursorPixels)
    {
        Clear();

        if (!TryGetRay(cursorPixels, out var from, out var to))
            return;

        var reach = DistanceToNonGrid(from, to);
        var line = new LineD(from, from + Vector3D.Normalize(to - from) * reach);

        // The grids near each stretch of the ray, by where the ray enters the box their blocks reach to, tested in that
        // order. A grid the ray enters within a stretch is near it, so once the grids found so far are tested up to its
        // end, nothing nearer is left; and none entered past the nearest hit can hold a nearer one.
        var nearest = reach;
        considered.Clear();
        entering.Clear();
        for (var start = 0.0; start < nearest; start += Stretch)
        {
            var end = Math.Min(start + Stretch, nearest);
            var a = line.From + line.Direction * start;
            var b = line.From + line.Direction * end;
            var box = new BoundingBoxD(Vector3D.Min(a, b), Vector3D.Max(a, b)).Inflate(MaxOverhang);
            nearby.Clear();
            MyGamePruningStructure.GetTopMostEntitiesInBox(ref box, nearby);
            foreach (var entity in nearby)
            {
                if (entity is MyCubeGrid grid && considered.Add(grid) && IsPickable(grid) && Entry(grid, ref line) is { } entry && entry <= nearest)
                    entering.Add((entry, grid));
            }

            entering.Sort((x, y) => x.Entry.CompareTo(y.Entry));
            var done = 0;
            while (done < entering.Count && entering[done].Entry <= Math.Min(end, nearest))
                Hit(entering[done++].Grid, ref line, ref nearest);
            entering.RemoveRange(0, done);
        }

        if (Block != null)
            HitPosition = line.From + line.Direction * nearest;
    }

    /// <summary>How far along the line it enters the box the grid's blocks reach to, if it does.</summary>
    private static double? Entry(MyCubeGrid grid, ref LineD line)
    {
        var toLocal = grid.PositionComp.WorldMatrixNormalizedInv;
        return GridReach.Of(grid).Box.Intersects(new RayD(Vector3D.Transform(line.From, toLocal), Vector3D.TransformNormal(line.Direction, toLocal)));
    }

    private void Hit(MyCubeGrid grid, ref LineD line, ref double nearest)
    {
        if (!TryHitGrid(grid, ref line, ref nearest, out var block, out var normal))
            return;

        Grid = grid;
        Block = block;
        HitNormal = Vector3.Dot(normal, line.Direction) > 0 ? -normal : normal;
    }

    /// <summary>World space ray through a screen pixel, clamped to a sane length.</summary>
    public static bool TryGetRay(Vector2 cursorPixels, out Vector3D from, out Vector3D to)
    {
        var camera = MySector.MainCamera;
        if (camera == null)
        {
            from = to = Vector3D.Zero;
            return false;
        }

        var line = camera.WorldLineFromScreen(cursorPixels);
        from = line.From;
        to = from + line.Direction * MaxDistance;
        return line.Direction.IsValid() && line.Length > 0;
    }

    private static bool IsPickable(MyCubeGrid grid) =>
        grid.Physics != null && grid.InScene && !grid.IsPreview && !grid.MarkedForClose && grid.Projector == null;

    /// <summary>How far the ray reaches before something that is not a grid (an asteroid, a planet) hides the rest.</summary>
    private double DistanceToNonGrid(Vector3D from, Vector3D to)
    {
        hits.Clear();
        MyPhysics.CastRay(from, to, hits, MyPhysics.CollisionLayers.CollisionLayerWithoutCharacter);

        var reach = MaxDistance;
        foreach (var hit in hits)
        {
            var entity = hit.HkHitInfo.GetHitEntity() as MyEntity;
            if (entity?.GetTopMostParent() is not MyCubeGrid)
                reach = Math.Min(reach, Vector3D.Distance(from, hit.Position));
        }

        return reach;
    }

    /// <summary>The nearest block of the grid the line passes through the model of, if it is nearer than <paramref name="nearest"/>.</summary>
    private bool TryHitGrid(MyCubeGrid grid, ref LineD line, ref double nearest, out MySlimBlock block, out Vector3 normal)
    {
        block = null;
        normal = Vector3.Zero;

        var toLocal = grid.PositionComp.WorldMatrixNormalizedInv;
        var localRay = new RayD(Vector3D.Transform(line.From, toLocal), Vector3D.TransformNormal(line.Direction, toLocal));
        var reach = GridReach.Of(grid);
        var half = grid.GridSize / 2.0;
        grid.RayCastCells(line.From, line.From + line.Direction * nearest, cells);
        tested.Clear();
        foreach (var cell in cells)
        {
            // Other than the overhangs below, a block's model stays inside its cells, and the cells come in the order the
            // line enters them, so none from the first past the nearest hit holds anything nearer
            var center = (Vector3D)cell * grid.GridSize;
            var entry = new BoundingBoxD(center - half, center + half).Intersects(localRay);
            if (entry > nearest)
                break;

            if (!grid.TryGetCube(cell, out var cube) || !tested.Add(cube.CubeBlock) || PassesThrough?.Invoke(cube.CubeBlock) == true)
                continue;

            if (!BlockModelHit.TryHit(grid, cube.CubeBlock, cube, ref line, out var distance, out var hitNormal) || distance >= nearest)
                continue;

            nearest = distance;
            block = cube.CubeBlock;
            normal = hitNormal;
        }

        // The blocks with parts out of their cells, which may be in cells the line passes or out of the grid's
        foreach (var (fatBlock, sphere) in reach.Overhangs)
        {
            if (fatBlock.Closed || tested.Contains(fatBlock.SlimBlock) || PassesThrough?.Invoke(fatBlock.SlimBlock) == true)
                continue;

            var entry = sphere.Intersects(localRay);
            if (!entry.HasValue || entry.Value > nearest)
                continue;

            tested.Add(fatBlock.SlimBlock);
            if (!BlockModelHit.TryHit(grid, fatBlock.SlimBlock, null, ref line, out var distance, out var hitNormal) || distance >= nearest)
                continue;

            nearest = distance;
            block = fatBlock.SlimBlock;
            normal = hitNormal;
        }

        return block != null;
    }
}
