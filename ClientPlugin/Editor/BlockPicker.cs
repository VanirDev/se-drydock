using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Sandbox.Engine.Physics;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Blocks;
using Sandbox.Game.Entities.Cube;
using Sandbox.Game.World;
using VRage.Game.Components;
using VRage.Game.Entity;
using VRage.Game.Models;
using VRage.ModAPI;
using VRageMath;
using VRageRender.Import;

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
        return Reach.Of(grid).Box.Intersects(new RayD(Vector3D.Transform(line.From, toLocal), Vector3D.TransformNormal(line.Direction, toLocal)));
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
        var reach = Reach.Of(grid);
        var half = grid.GridSize / 2.0;
        grid.RayCastCells(line.From, line.From + line.Direction * nearest, cells);
        tested.Clear();
        foreach (var cell in cells)
        {
            // Other than the overhangs below, a block's model stays inside its cells, so a cell the line enters past the
            // nearest hit holds nothing nearer
            var center = (Vector3D)cell * grid.GridSize;
            var entry = new BoundingBoxD(center - half, center + half).Intersects(localRay);
            if (entry > nearest)
                continue;

            if (!grid.TryGetCube(cell, out var cube) || !tested.Add(cube.CubeBlock))
                continue;

            if (!TryHitBlock(grid, cube.CubeBlock, cube, ref line, out var distance, out var hitNormal) || distance >= nearest)
                continue;

            nearest = distance;
            block = cube.CubeBlock;
            normal = hitNormal;
        }

        // The blocks with parts out of their cells, which may be in cells the line passes or out of the grid's
        foreach (var (fatBlock, sphere) in reach.Overhangs)
        {
            if (fatBlock.Closed || tested.Contains(fatBlock.SlimBlock))
                continue;

            var entry = sphere.Intersects(localRay);
            if (!entry.HasValue || entry.Value > nearest)
                continue;

            tested.Add(fatBlock.SlimBlock);
            if (!TryHitBlock(grid, fatBlock.SlimBlock, null, ref line, out var distance, out var hitNormal) || distance >= nearest)
                continue;

            nearest = distance;
            block = fatBlock.SlimBlock;
            normal = hitNormal;
        }

        return block != null;
    }

    /// <summary>
    /// Where the line meets the block's model, or its cells when none of its models has triangles to search.
    /// <paramref name="cube"/> is a cell of the block, for armour, which has no entity of its own.
    /// </summary>
    private static bool TryHitBlock(MyCubeGrid grid, MySlimBlock block, MyCube cube, ref LineD line, out double distance, out Vector3 normal)
    {
        distance = double.MaxValue;
        normal = Vector3.Zero;

        var modelled = false;
        if (block.FatBlock != null)
        {
            HitEntity(block.FatBlock, ref line, ref distance, ref normal, ref modelled);
        }
        else if (cube != null)
        {
            // Armour is drawn from the grid's cube parts
            var gridWorld = grid.PositionComp.WorldMatrixRef;
            foreach (var part in cube.Parts)
                modelled |= HitModel(part.Model, grid, part.InstanceData.LocalMatrix * gridWorld, ref line, ref distance, ref normal);
        }

        if (!modelled)
            HitCells(grid, block, ref line, ref distance, ref normal);

        return distance < double.MaxValue;
    }

    /// <summary>
    /// The nearest hit on the model of the entity or its subparts (door panels, turret barrels). <paramref name="modelled"/>
    /// is set when one of the models has triangles to search.
    /// </summary>
    private static void HitEntity(MyEntity entity, ref LineD line, ref double distance, ref Vector3 normal, ref bool modelled)
    {
        modelled |= HitModel(entity.ModelCollision, entity, entity.PositionComp.WorldMatrixRef, ref line, ref distance, ref normal);
        HitGlass(entity.Model, entity.PositionComp.WorldMatrixRef, ref line, ref distance, ref normal);

        if (entity.Subparts == null)
            return;

        foreach (var subpart in entity.Subparts.Values)
        {
            if (!subpart.Closed && !subpart.MarkedForClose)
                HitEntity(subpart, ref line, ref distance, ref normal, ref modelled);
        }
    }

    /// <summary>
    /// Where the line meets the model placed in the world by <paramref name="world"/>, if nearer than
    /// <paramref name="distance"/>. False when the model has no triangles to search (no ModelBvh).
    /// </summary>
    private static bool HitModel(MyModel model, IMyEntity entity, MatrixD world, ref LineD line, ref double distance, ref Vector3 normal)
    {
        var triangles = model?.GetTrianglePruningStructure();
        if (triangles == null)
            return false;

        var toModel = MatrixD.Invert(world);
        var hit = triangles.GetIntersectionWithLine(entity, ref line, ref toModel, IntersectionFlags.ALL_TRIANGLES);
        if (!hit.HasValue)
            return true;

        // Through the matrix rather than the hit's own distance, which is in the model's units
        var hitDistance = Vector3D.Distance(line.From, Vector3D.Transform(hit.Value.IntersectionPointInObjectSpace, world));
        if (hitDistance < distance)
        {
            distance = hitDistance;
            normal = Vector3.Normalize((Vector3)Vector3D.TransformNormal(hit.Value.NormalInObjectSpace, world));
        }

        return true;
    }

    /// <summary>Where the line enters the block's cells, if nearer than <paramref name="distance"/>, with the normal of the face it enters by.</summary>
    private static void HitCells(MyCubeGrid grid, MySlimBlock block, ref LineD line, ref double distance, ref Vector3 normal)
    {
        var box = CellBox.ToLocal(CellBox.Of(block), grid.GridSize);
        var toLocal = grid.PositionComp.WorldMatrixNormalizedInv;
        var from = Vector3D.Transform(line.From, toLocal);
        var direction = Vector3D.TransformNormal(line.Direction, toLocal);
        var entry = box.Intersects(new RayD(from, direction));
        if (!entry.HasValue || entry.Value >= distance)
            return;

        distance = entry.Value;
        var point = from + direction * entry.Value;
        var face = Vector3D.Zero;
        var nearestFace = double.MaxValue;
        for (var axis = 0; axis < 3; axis++)
        {
            for (var side = -1; side <= 1; side += 2)
            {
                var off = Math.Abs(point.GetDim(axis) - (side < 0 ? box.Min.GetDim(axis) : box.Max.GetDim(axis)));
                if (off >= nearestFace)
                    continue;

                nearestFace = off;
                face = Vector3D.Zero;
                face.SetDim(axis, side);
            }
        }

        normal = Vector3.Normalize((Vector3)Vector3D.TransformNormal(face, grid.PositionComp.WorldMatrixRef));
    }

    // The glass of each model, three corners per triangle in the model's space
    private static readonly ConditionalWeakTable<MyModel, Vector3[]> Glass = new ConditionalWeakTable<MyModel, Vector3[]>();

    /// <summary>
    /// Where the line meets the model's glass, if nearer than <paramref name="distance"/>. Most models have their glass
    /// among the triangles <see cref="HitModel"/> searches, but some leave it out.
    /// </summary>
    private static void HitGlass(MyModel model, MatrixD world, ref LineD line, ref double distance, ref Vector3 normal)
    {
        var corners = model == null ? null : Glass.GetValue(model, GlassOf);
        if (corners == null || corners.Length == 0)
            return;

        var toModel = MatrixD.Invert(world);
        var from = Vector3D.Transform(line.From, toModel);
        var direction = Vector3D.TransformNormal(line.Direction, toModel);
        for (var i = 0; i < corners.Length; i += 3)
        {
            Vector3D a = corners[i], b = corners[i + 1], c = corners[i + 2];
            if (!TryCross(from, direction, a, b, c, out var along))
                continue;

            var hitDistance = Vector3D.Distance(line.From, Vector3D.Transform(from + direction * along, world));
            if (hitDistance >= distance)
                continue;

            distance = hitDistance;
            normal = Vector3.Normalize((Vector3)Vector3D.TransformNormal(Vector3D.Cross(b - a, c - a), world));
        }
    }

    private static Vector3[] GlassOf(MyModel model)
    {
        var meshes = model.GetMeshList();
        var triangles = model.Triangles;
        if (meshes == null || triangles == null)
            return Array.Empty<Vector3>();

        var corners = new List<Vector3>();
        foreach (var mesh in meshes)
        {
            if (mesh.Material?.DrawTechnique != MyMeshDrawTechnique.GLASS)
                continue;

            for (var i = mesh.TriStart; i < mesh.TriStart + mesh.TriCount && i < triangles.Length; i++)
            {
                model.GetVertex(triangles[i].I0, triangles[i].I1, triangles[i].I2, out var a, out var b, out var c);
                corners.Add(a);
                corners.Add(b);
                corners.Add(c);
            }
        }

        return corners.ToArray();
    }

    /// <summary>The ray from <paramref name="from"/> passes through the triangle (from either side), <paramref name="along"/> directions on.</summary>
    private static bool TryCross(Vector3D from, Vector3D direction, Vector3D a, Vector3D b, Vector3D c, out double along)
    {
        along = 0;
        var ab = b - a;
        var ac = c - a;
        var p = Vector3D.Cross(direction, ac);
        var determinant = Vector3D.Dot(ab, p);
        if (Math.Abs(determinant) < 1e-12)
            return false;

        var s = from - a;
        var u = Vector3D.Dot(s, p) / determinant;
        if (u < 0 || u > 1)
            return false;

        var q = Vector3D.Cross(s, ab);
        var v = Vector3D.Dot(direction, q) / determinant;
        if (v < 0 || u + v > 1)
            return false;

        along = Vector3D.Dot(ac, q) / determinant;
        return along >= 0;
    }

    /// <summary>
    /// How far a grid's blocks reach, in the grid's space: the blocks whose models reach out of their cells or that have
    /// parts that move (barrels, doors, piston rods), each with a sphere its parts stay in wherever they move, and a box
    /// around the cells and the spheres. Made again when a block is added, removed or changes its model
    /// (<see cref="GridRevisions.ModelsOf"/>).
    /// </summary>
    private sealed class Reach
    {
        private static readonly GridCache<Reach> Kept = new GridCache<Reach>(grid => new Reach(grid), GridRevisions.ModelsOf);

        public BoundingBoxD Box { get; }

        public (MyCubeBlock Block, BoundingSphereD Sphere)[] Overhangs { get; }

        public static Reach Of(MyCubeGrid grid) => Kept.Of(grid);

        private Reach(MyCubeGrid grid)
        {
            var size = grid.GridSize;
            var box = new BoundingBoxD((Vector3D)grid.Min * size - size / 2.0, (Vector3D)grid.Max * size + size / 2.0);
            var overhangs = new List<(MyCubeBlock Block, BoundingSphereD Sphere)>();
            foreach (var block in grid.GetFatBlocks())
            {
                // Models often stick out of their cells a little, too little to be aimed at in the next cell
                var cells = CellBox.ToLocal(CellBox.Of(block.SlimBlock), size, size * 0.04);
                var center = cells.Center;
                var farthest = 0.0;
                var outside = false;
                var toGrid = block.PositionComp.LocalMatrixRef;
                foreach (var corner in CornersOf(block))
                {
                    var point = Vector3D.Transform((Vector3D)corner, toGrid);
                    farthest = Math.Max(farthest, Vector3D.Distance(point, center));
                    outside |= cells.Contains(point) == ContainmentType.Disjoint;
                }

                // A part turns about its origin, which keeps its place on what it hangs on. Parts that slide get the
                // cells' half diagonal more (door panels), or the piston's travel (piston rods).
                if (block.Subparts?.Count > 0)
                {
                    foreach (var subpart in block.Subparts.Values)
                        farthest = Math.Max(farthest, Vector3D.Distance(Vector3D.Transform((Vector3D)subpart.PositionComp.LocalMatrixRef.Translation, toGrid), center) + Radius(subpart));
                    farthest += cells.HalfExtents.Length() + (block is MyPistonBase piston ? piston.BlockDefinition.Maximum : 0);
                    outside = true;
                }

                if (!outside)
                    continue;

                overhangs.Add((block, new BoundingSphereD(center, farthest)));
                box.Include(center - farthest);
                box.Include(center + farthest);
            }

            Box = box;
            Overhangs = overhangs.ToArray();
        }

        /// <summary>How far the entity's model and its subparts reach from its origin, however the subparts are turned.</summary>
        private static double Radius(MyEntity entity)
        {
            var radius = 0.0;
            foreach (var corner in CornersOf(entity))
                radius = Math.Max(radius, corner.Length());

            if (entity.Subparts == null)
                return radius;

            foreach (var subpart in entity.Subparts.Values)
                radius = Math.Max(radius, subpart.PositionComp.LocalMatrixRef.Translation.Length() + Radius(subpart));
            return radius;
        }

        /// <summary>The corners of the box around the entity's model, in its space.</summary>
        private static Vector3[] CornersOf(MyEntity entity)
        {
            var model = entity.PositionComp.LocalAABB;
            return model.Min.IsValid() && model.Max.IsValid() && model.Min.X <= model.Max.X ? model.GetCorners() : Array.Empty<Vector3>();
        }
    }
}
