using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Cube;
using VRage;
using VRage.Game.Components;
using VRage.Game.Entity;
using VRage.Game.Models;
using VRage.ModAPI;
using VRage.Utils;
using VRageMath;
using VRageRender.Import;

namespace ClientPlugin.Editor;

/// <summary>
/// Where a line meets a block: its model and its parts' models, glass included, or its cells when none of them has
/// triangles to search (some modded models).
/// </summary>
public static class BlockModelHit
{
    // The glass of each model, in the model's space
    private static readonly ConditionalWeakTable<MyModel, MyTriangle_Vertices[]> Glass = new ConditionalWeakTable<MyModel, MyTriangle_Vertices[]>();
    private static readonly ConditionalWeakTable<MyModel, MyTriangle_Vertices[]>.CreateValueCallback FindGlass = GlassOf;

    /// <summary>
    /// Where the line meets the block's model, or its cells when none of its models has triangles to search.
    /// <paramref name="cube"/> is a cell of the block, for armour, which has no entity of its own.
    /// </summary>
    public static bool TryHit(MyCubeGrid grid, MySlimBlock block, MyCube cube, ref LineD line, out double distance, out Vector3 normal)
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

    /// <summary>
    /// Where the line meets the model's glass, if nearer than <paramref name="distance"/>. Most models have their glass
    /// among the triangles <see cref="HitModel"/> searches, but some leave it out.
    /// </summary>
    private static void HitGlass(MyModel model, MatrixD world, ref LineD line, ref double distance, ref Vector3 normal)
    {
        var glass = model == null ? null : Glass.GetValue(model, FindGlass);
        if (glass == null || glass.Length == 0)
            return;

        // In the model's space, where the model is small enough for floats
        var toModel = MatrixD.Invert(world);
        var to = line.From + line.Direction * Math.Min(distance, line.Length);
        var modelLine = new Line((Vector3)Vector3D.Transform(line.From, toModel), (Vector3)Vector3D.Transform(to, toModel), false);
        for (var i = 0; i < glass.Length; i++)
        {
            var along = MyUtils.GetLineTriangleIntersection(ref modelLine, ref glass[i]);
            if (!along.HasValue)
                continue;

            var hitDistance = Vector3D.Distance(line.From, Vector3D.Transform((Vector3D)(modelLine.From + modelLine.Direction * along.Value), world));
            if (hitDistance >= distance)
                continue;

            distance = hitDistance;
            var triangle = glass[i];
            normal = Vector3.Normalize((Vector3)Vector3D.TransformNormal(Vector3.Cross(triangle.Vertex1 - triangle.Vertex0, triangle.Vertex2 - triangle.Vertex0), world));
        }
    }

    private static MyTriangle_Vertices[] GlassOf(MyModel model)
    {
        var meshes = model.GetMeshList();
        var triangles = model.Triangles;
        if (meshes == null || triangles == null)
            return Array.Empty<MyTriangle_Vertices>();

        var glass = new List<MyTriangle_Vertices>();
        foreach (var mesh in meshes)
        {
            if (mesh.Material?.DrawTechnique != MyMeshDrawTechnique.GLASS)
                continue;

            for (var i = mesh.TriStart; i < mesh.TriStart + mesh.TriCount && i < triangles.Length; i++)
            {
                model.GetVertex(triangles[i].I0, triangles[i].I1, triangles[i].I2, out var a, out var b, out var c);
                glass.Add(new MyTriangle_Vertices { Vertex0 = a, Vertex1 = b, Vertex2 = c });
            }
        }

        return glass.ToArray();
    }
}
