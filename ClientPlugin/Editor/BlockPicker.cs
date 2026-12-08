using System;
using System.Collections.Generic;
using Sandbox.Engine.Physics;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Cube;
using Sandbox.Game.World;
using VRage.Game.Components;
using VRage.Game.Entity;
using VRage.Game.Models;
using VRage.ModAPI;
using VRageMath;

namespace ClientPlugin.Editor;

/// <summary>
/// Finds the grid and block under the mouse cursor: the nearest block whose model the ray from the camera through the
/// cursor passes through. The ray goes on through the open parts of blocks that don't fill their cells, so the block
/// seen behind them is the one picked.
/// </summary>
public sealed class BlockPicker
{
    private const double MaxDistance = 5000;

    private readonly List<MyPhysics.HitInfo> hits = new List<MyPhysics.HitInfo>();
    private readonly List<MyLineSegmentOverlapResult<MyEntity>> overlaps = new List<MyLineSegmentOverlapResult<MyEntity>>();
    private readonly List<Vector3I> cells = new List<Vector3I>();
    private readonly HashSet<MySlimBlock> tested = new HashSet<MySlimBlock>();

    public MyCubeGrid Grid { get; private set; }
    public MySlimBlock Block { get; private set; }
    public Vector3D HitPosition { get; private set; }

    /// <summary>The world normal of the surface the ray hit, turned toward the camera.</summary>
    public Vector3 HitNormal { get; private set; }

    public bool HasBlock => Block != null;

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

        overlaps.Clear();
        MyGamePruningStructure.GetTopmostEntitiesOverlappingRay(ref line, overlaps);
        overlaps.Sort((a, b) => a.Distance.CompareTo(b.Distance));

        var nearest = reach;
        foreach (var overlap in overlaps)
        {
            if (overlap.Distance > nearest || overlap.Element is not MyCubeGrid grid || !IsPickable(grid))
                continue;

            if (!TryHitGrid(grid, ref line, ref nearest, out var block, out var normal))
                continue;

            Grid = grid;
            Block = block;
            HitNormal = Vector3.Dot(normal, line.Direction) > 0 ? -normal : normal;
        }

        if (Block != null)
            HitPosition = line.From + line.Direction * nearest;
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
        var half = grid.GridSize / 2.0;

        grid.RayCastCells(line.From, line.From + line.Direction * nearest, cells);
        tested.Clear();
        foreach (var cell in cells)
        {
            // A block's model stays inside its cells, so a cell the line enters past the nearest hit holds nothing nearer
            var center = (Vector3D)cell * grid.GridSize;
            var entry = new BoundingBoxD(center - half, center + half).Intersects(localRay);
            if (entry > nearest)
                continue;

            if (!grid.TryGetCube(cell, out var cube) || !tested.Add(cube.CubeBlock))
                continue;

            if (!TryHitBlock(grid, cube, ref line, out var distance, out var hitNormal) || distance >= nearest)
                continue;

            nearest = distance;
            block = cube.CubeBlock;
            normal = hitNormal;
        }

        return block != null;
    }

    private static bool TryHitBlock(MyCubeGrid grid, MyCube cube, ref LineD line, out double distance, out Vector3 normal)
    {
        distance = double.MaxValue;
        normal = Vector3.Zero;

        var fatBlock = cube.CubeBlock.FatBlock;
        if (fatBlock != null)
        {
            HitEntity(fatBlock, ref line, ref distance, ref normal);
        }
        else
        {
            // Armour is drawn from the grid's cube parts, not an entity of its own
            var gridWorld = grid.PositionComp.WorldMatrixRef;
            foreach (var part in cube.Parts)
                HitModel(part.Model, grid, part.InstanceData.LocalMatrix * gridWorld, ref line, ref distance, ref normal);
        }

        return distance < double.MaxValue;
    }

    /// <summary>The nearest hit on the model of the entity or its subparts (door panels, turret barrels).</summary>
    private static void HitEntity(MyEntity entity, ref LineD line, ref double distance, ref Vector3 normal)
    {
        HitModel(entity.ModelCollision, entity, entity.PositionComp.WorldMatrixRef, ref line, ref distance, ref normal);

        if (entity.Subparts == null)
            return;

        foreach (var subpart in entity.Subparts.Values)
        {
            if (!subpart.Closed && !subpart.MarkedForClose)
                HitEntity(subpart, ref line, ref distance, ref normal);
        }
    }

    /// <summary>Where the line meets the model placed in the world by <paramref name="world"/>, if nearer than <paramref name="distance"/>.</summary>
    private static void HitModel(MyModel model, IMyEntity entity, MatrixD world, ref LineD line, ref double distance, ref Vector3 normal)
    {
        var triangles = model?.GetTrianglePruningStructure();
        if (triangles == null)
            return;

        var toModel = MatrixD.Invert(world);
        var hit = triangles.GetIntersectionWithLine(entity, ref line, ref toModel, IntersectionFlags.ALL_TRIANGLES);
        if (!hit.HasValue)
            return;

        // Through the matrix rather than the hit's own distance, which is in the model's units
        var hitDistance = Vector3D.Distance(line.From, Vector3D.Transform(hit.Value.IntersectionPointInObjectSpace, world));
        if (hitDistance >= distance)
            return;

        distance = hitDistance;
        normal = Vector3.Normalize((Vector3)Vector3D.TransformNormal(hit.Value.NormalInObjectSpace, world));
    }
}
