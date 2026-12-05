using System.Collections.Generic;
using Sandbox.Game.Entities.Cube;
using VRageMath;

namespace ClientPlugin.Editor;

/// <summary>Boxes of grid cells (min and max inclusive, as the game's block bounds are).</summary>
public static class CellBox
{
    public static BoundingBoxI Of(MySlimBlock block) => new BoundingBoxI(block.Min, block.Max);

    /// <summary>The cells the blocks cover together, the blocks must not be empty.</summary>
    public static BoundingBoxI Of(IEnumerable<MySlimBlock> blocks)
    {
        var result = default(BoundingBoxI);
        var first = true;
        foreach (var block in blocks)
        {
            var box = Of(block);
            if (first)
                result = box;
            else
                result.Include(ref box);
            first = false;
        }

        return result;
    }

    /// <summary>The box in the grid's local space in metres, from the outer faces of its cells, grown by <paramref name="margin"/>.</summary>
    public static BoundingBoxD ToLocal(BoundingBoxI box, float gridSize, double margin = 0)
    {
        var half = gridSize / 2.0 + margin;
        return new BoundingBoxD((Vector3D)box.Min * gridSize - half, (Vector3D)box.Max * gridSize + half);
    }

    /// <summary>The centre of the box in the grid's local space in metres.</summary>
    public static Vector3D LocalCenter(BoundingBoxI box, float gridSize) => ((Vector3D)box.Min + (Vector3D)box.Max) / 2 * gridSize;

    /// <summary>Every cell of the box. <see cref="BoundingBoxI.EnumeratePoints"/> leaves out the max side.</summary>
    public static IEnumerable<Vector3I> Cells(BoundingBoxI box)
    {
        for (var x = box.Min.X; x <= box.Max.X; x++)
        for (var y = box.Min.Y; y <= box.Max.Y; y++)
        for (var z = box.Min.Z; z <= box.Max.Z; z++)
            yield return new Vector3I(x, y, z);
    }

    /// <summary>The cells of the box on its side facing <paramref name="direction"/>.</summary>
    public static IEnumerable<Vector3I> FaceCells(BoundingBoxI box, Vector3I direction)
    {
        var min = box.Min;
        var max = box.Max;
        if (direction.X > 0) min.X = max.X;
        else if (direction.X < 0) max.X = min.X;
        else if (direction.Y > 0) min.Y = max.Y;
        else if (direction.Y < 0) max.Y = min.Y;
        else if (direction.Z > 0) min.Z = max.Z;
        else max.Z = min.Z;
        return Cells(new BoundingBoxI(min, max));
    }
}
