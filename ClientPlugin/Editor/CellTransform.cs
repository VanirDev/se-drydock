using System;
using VRageMath;

namespace ClientPlugin.Editor;

/// <summary>
/// Whole-cell moves and quarter-turn rotations in a grid's own coordinates, as the game's <see cref="MatrixI"/>
/// (the transform grid merges apply to blocks).
/// </summary>
public static class CellTransform
{
    public static readonly MatrixI Identity = new MatrixI(Base6Directions.Direction.Forward, Base6Directions.Direction.Up);

    public static MatrixI Translation(Vector3I cells)
    {
        var result = Identity;
        result.Translation = cells;
        return result;
    }

    /// <summary><paramref name="first"/>, then <paramref name="second"/>.</summary>
    public static MatrixI Then(MatrixI first, MatrixI second)
    {
        MatrixI.Multiply(ref first, ref second, out var result);
        return result;
    }

    public static bool Equals(MatrixI a, MatrixI b)
    {
        return a.Translation == b.Translation && a.Right == b.Right && a.Up == b.Up && a.Backward == b.Backward;
    }

    public static bool IsIdentity(MatrixI transform) => Equals(transform, Identity);

    /// <summary>The transform turns cells, not only moves them.</summary>
    public static bool IsTurn(MatrixI transform) => transform.Forward != Base6Directions.Direction.Forward || transform.Up != Base6Directions.Direction.Up;

    /// <summary>The transform that undoes <paramref name="transform"/>.</summary>
    public static MatrixI Inverse(MatrixI transform)
    {
        MatrixI.Invert(ref transform, out var result);
        return result;
    }

    /// <summary>
    /// Quarter turns around one of the grid's axes (0 X, 1 Y, 2 Z), turning the cells of <paramref name="box"/> into
    /// cells around its centre. Where the box has an odd size on one turned axis and an even size on the other, its
    /// centre is between cells and the result is shifted by half a cell.
    /// </summary>
    public static MatrixI Rotation(int axis, int quarterTurns, BoundingBoxI box)
    {
        quarterTurns = ((quarterTurns % 4) + 4) % 4;
        if (quarterTurns == 0)
            return Identity;

        var axisVector = axis == 0 ? Vector3.Right : axis == 1 ? Vector3.Up : Vector3.Backward;
        var rotation = Matrix.CreateFromAxisAngle(axisVector, quarterTurns * MathHelper.PiOver2);
        var forward = Base6Directions.GetDirection(Vector3.TransformNormal(Vector3.Forward, rotation));
        var up = Base6Directions.GetDirection(Vector3.TransformNormal(Vector3.Up, rotation));
        var result = new MatrixI(forward, up);

        // Keep the centre in place: twice the centre is a whole number, t = (c2 - R c2) / 2, rounded down
        var doubleCenter = box.Min + box.Max;
        Vector3I.TransformNormal(ref doubleCenter, ref result, out var turned);
        var difference = doubleCenter - turned;
        result.Translation = new Vector3I(FloorHalf(difference.X), FloorHalf(difference.Y), FloorHalf(difference.Z));
        return result;
    }

    private static int FloorHalf(int value) => (int)Math.Floor(value / 2.0);

    public static BoundingBoxI Apply(MatrixI transform, BoundingBoxI box)
    {
        var a = Vector3I.Transform(box.Min, transform);
        var b = Vector3I.Transform(box.Max, transform);
        return new BoundingBoxI(Vector3I.Min(a, b), Vector3I.Max(a, b));
    }

    /// <summary>The transform as a float matrix in the grid's local space (metres).</summary>
    public static Matrix ToLocalMatrix(MatrixI transform, float gridSize)
    {
        var matrix = transform.GetFloatMatrix();
        matrix.Translation *= gridSize;
        return matrix;
    }
}
