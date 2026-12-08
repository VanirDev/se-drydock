using System;
using System.Collections.Generic;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Blocks;
using VRage.Game.Entity;
using VRageMath;

namespace ClientPlugin.Editor;

/// <summary>
/// How far a grid's blocks reach, in the grid's space: the blocks whose models reach out of their cells or that have
/// parts that move (barrels, doors, piston rods), each with a sphere its parts stay in wherever they move, and a box
/// around the cells and the spheres. Made again when a block is added, removed or changes its model
/// (<see cref="GridRevisions.ModelsOf"/>).
/// </summary>
public sealed class GridReach
{
    private static readonly GridCache<GridReach> Kept = new GridCache<GridReach>(grid => new GridReach(grid), GridRevisions.ModelsOf);

    public BoundingBoxD Box { get; }

    public (MyCubeBlock Block, BoundingSphereD Sphere)[] Overhangs { get; }

    public static GridReach Of(MyCubeGrid grid) => Kept.Of(grid);

    private GridReach(MyCubeGrid grid)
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
