using System;
using System.Collections.Generic;
using System.Linq;
using Sandbox.Definitions;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Cube;
using VRage.Game;
using VRageMath;

namespace ClientPlugin.Editor;

/// <summary>
/// One symmetric copy of a grid's blocks: mirrored across zero or more of its planes, one after the other like the
/// block builder's combined symmetry spaces (X, Y, Z, XY, YZ, XZ, XYZ), then turned around the grid's axis of
/// rotational symmetry (<see cref="RotationalSymmetry"/>), or not.
/// <para>
/// Cells are mirrored the way the builder mirrors them (MyCubeBuilderGizmo.MirrorBlockByPlane), and blocks are
/// turned and swapped for their mirrored variant by the block's own mirroring settings (MirrorGizmoSpace): the turn
/// from SymmetryX / Y / Z, the swap to MirroringBlock, and the one-cell shifts of the "OffsetX" kinds. Big blocks
/// without mirroring settings keep their cells mirrored as a box, on purpose: they come out centred on the mirrored
/// cells.
/// </para>
/// </summary>
public sealed class SymmetryCopy
{
    public SymmetryCopy(List<(int Axis, int Doubled)> planes, MatrixI turn)
    {
        Planes = planes;
        Turn = turn;
        var matrix = CellTransform.Identity;
        foreach (var plane in planes)
            matrix = CellTransform.Then(matrix, PlaneCells(plane));

        Cells = CellTransform.Then(matrix, turn);
        Inverse = CellTransform.Inverse(Cells);
    }

    /// <summary>The planes, as (axis 0 X / 1 Y / 2 Z, twice the plane's cell coordinate).</summary>
    public List<(int Axis, int Doubled)> Planes { get; }

    /// <summary>The turn after the planes; the identity for a mirrored copy.</summary>
    public MatrixI Turn { get; }

    /// <summary>Where a cell's copy is.</summary>
    public MatrixI Cells { get; }

    /// <summary>Undoes <see cref="Cells"/>.</summary>
    public MatrixI Inverse { get; }

    /// <summary>What the copies of blocks do when the blocks move by <paramref name="transform"/>: the move, mirrored.</summary>
    public MatrixI Conjugate(MatrixI transform) => CellTransform.Then(CellTransform.Then(Inverse, transform), Cells);

    public BoundingBoxI Apply(BoundingBoxI box) => CellTransform.Apply(Cells, box);

    /// <summary>Mirrors cells across one plane: x becomes twice the plane's position minus x.</summary>
    private static MatrixI PlaneCells((int Axis, int Doubled) plane)
    {
        var flip = CellTransform.Identity;
        var translation = Vector3I.Zero;
        switch (plane.Axis)
        {
            case 0:
                flip.Right = Base6Directions.Direction.Left;
                translation.X = plane.Doubled;
                break;
            case 1:
                flip.Up = Base6Directions.Direction.Down;
                translation.Y = plane.Doubled;
                break;
            default:
                flip.Backward = Base6Directions.Direction.Forward;
                translation.Z = plane.Doubled;
                break;
        }

        flip.Translation = translation;
        return flip;
    }

    /// <summary>
    /// The block that is this copy of <paramref name="block"/>, if there is one: the same block, or its mirrored
    /// variant, covering exactly the copy's cells.
    /// </summary>
    public MySlimBlock CopyOf(MySlimBlock block)
    {
        var other = CopyOf(block.CubeGrid, CellBox.Of(block), block.BlockDefinition);
        return other == block ? null : other;
    }

    /// <summary>The same for a block that may be gone already, by its cells and kind.</summary>
    public MySlimBlock CopyOf(MyCubeGrid grid, BoundingBoxI cells, MyCubeBlockDefinition definition)
    {
        var box = Apply(cells);
        var other = grid.GetCubeBlock(box.Min);
        if (other == null || other.Min != box.Min || other.Max != box.Max)
            return null;

        return other.BlockDefinition == definition || other.BlockDefinition == Mirrored(definition) ? other : null;
    }

    /// <summary>A block's object builder for this copy: on the copy's cells, turned and swapped as the builder does. Ids are left as they are.</summary>
    public MyObjectBuilder_CubeBlock Builder(MyObjectBuilder_CubeBlock source, MyCubeBlockDefinition definition)
    {
        var builder = (MyObjectBuilder_CubeBlock)source.Clone();
        var (min, orientation, copied) = Place(source.Min, (MyBlockOrientation)source.BlockOrientation, definition);
        builder.Min = min;
        builder.BlockOrientation = orientation;
        builder.SubtypeName = copied.Id.SubtypeName;
        return builder;
    }

    /// <summary>The cells this copy of a block would cover.</summary>
    public BoundingBoxI CellsOf(Vector3I sourceMin, MyBlockOrientation orientation, MyCubeBlockDefinition definition)
    {
        var (min, copiedOrientation, copied) = Place(sourceMin, orientation, definition);
        MySlimBlock.ComputeMax(copied, copiedOrientation, ref min, out var max);
        return new BoundingBoxI(min, max);
    }

    /// <summary>Where this copy of a block goes: its min, orientation and kind (the mirrored variant, or the same).</summary>
    public (Vector3I Min, MyBlockOrientation Orientation, MyCubeBlockDefinition Definition) Place(Vector3I sourceMin, MyBlockOrientation orientation, MyCubeBlockDefinition definition)
    {
        orientation.GetMatrix(out Matrix matrix);
        MySlimBlock.ComputeMax(definition, orientation, ref sourceMin, out var max);
        var box = new BoundingBoxI(sourceMin, max);

        // Plane after plane; the builder turns the block by the first block's settings every time
        var original = definition;
        foreach (var plane in Planes)
        {
            var normal = plane.Axis == 0 ? Vector3.Right : plane.Axis == 1 ? Vector3.Up : Vector3.Forward;
            matrix = MirrorOrientation(original, matrix, normal, out var offset);
            definition = Mirrored(definition);
            box = CellTransform.Apply(PlaneCells(plane), box);
            box = new BoundingBoxI(box.Min + offset, box.Max + offset);
        }

        var mirrored = new MyBlockOrientation(Base6Directions.GetForward(ref matrix), Base6Directions.GetUp(ref matrix));

        // The mirrored block covers the mirrored cells; a block whose turned size differs is centred on them
        var min = box.Min;
        MySlimBlock.ComputeMax(definition, mirrored, ref min, out var newMax);
        var size = newMax - min;
        if (size != box.Max - box.Min)
        {
            var doubledCenter = box.Min + box.Max;
            min = new Vector3I(FloorHalf(doubledCenter.X - size.X), FloorHalf(doubledCenter.Y - size.Y), FloorHalf(doubledCenter.Z - size.Z));
        }

        // Then turned: the same block, on turned cells
        var turn = Turn;
        var turned = MatrixI.Transform(ref mirrored, ref turn);
        MySlimBlock.ComputeMax(definition, mirrored, ref min, out var turnedMax);
        return (CellTransform.Apply(turn, new BoundingBoxI(min, turnedMax)).Min, turned, definition);
    }

    private static int FloorHalf(int value) => (int)Math.Floor(value / 2.0);

    /// <summary>The block's mirrored variant (left and right parts), or the block itself.</summary>
    public static MyCubeBlockDefinition Mirrored(MyCubeBlockDefinition definition)
    {
        if (string.IsNullOrEmpty(definition.MirroringBlock))
            return definition;

        return MyDefinitionManager.Static.TryGetCubeBlockDefinition(new MyDefinitionId(definition.Id.TypeId, definition.MirroringBlock), out var mirrored)
            ? mirrored
            : definition;
    }

    /// <summary>
    /// The orientation of the block mirrored across a plane with the normal, as MyCubeBuilderGizmo.MirrorGizmoSpace
    /// works it out from the block's SymmetryX, SymmetryY and SymmetryZ. <paramref name="offset"/> is the shift some
    /// blocks get (the "OffsetX" kinds), in cells, before the cells are mirrored.
    /// </summary>
    private static Matrix MirrorOrientation(MyCubeBlockDefinition definition, Matrix source, Vector3 normal, out Vector3I offset)
    {
        offset = Vector3I.Zero;
        MySymmetryAxisEnum option;

        // The block's own direction along the normal decides the option, and the direction the "Odd test" kind checks
        Vector3 oddTest;
        if (Math.Abs(Math.Abs(Vector3.Dot(source.Right, normal)) - 1f) < 0.01f)
        {
            option = definition.SymmetryX;
            oddTest = Vector3.Forward;
        }
        else if (Math.Abs(Math.Abs(Vector3.Dot(source.Up, normal)) - 1f) < 0.01f)
        {
            option = definition.SymmetryY;
            oddTest = Vector3.Up;
        }
        else if (Math.Abs(Math.Abs(Vector3.Dot(source.Forward, normal)) - 1f) < 0.01f)
        {
            option = definition.SymmetryZ;
            oddTest = Vector3.Left;
        }
        else
        {
            option = MySymmetryAxisEnum.None;
            oddTest = Vector3.Left;
        }

        const float pi = MathHelper.Pi;
        const float half = MathHelper.PiOver2;
        var turn = option switch
        {
            MySymmetryAxisEnum.X => Matrix.CreateRotationX(pi),
            MySymmetryAxisEnum.Y or MySymmetryAxisEnum.YThenOffsetX or MySymmetryAxisEnum.YThenOffsetXOdd => Matrix.CreateRotationY(pi),
            MySymmetryAxisEnum.Z or MySymmetryAxisEnum.ZThenOffsetX or MySymmetryAxisEnum.ZThenOffsetXOdd => Matrix.CreateRotationZ(pi),
            MySymmetryAxisEnum.HalfX => Matrix.CreateRotationX(-half),
            MySymmetryAxisEnum.HalfY => Matrix.CreateRotationY(-half),
            MySymmetryAxisEnum.HalfZ => Matrix.CreateRotationZ(-half),
            MySymmetryAxisEnum.XHalfY => Matrix.CreateRotationY(half) * Matrix.CreateRotationX(pi),
            MySymmetryAxisEnum.YHalfY => Matrix.CreateRotationY(half) * Matrix.CreateRotationY(pi),
            MySymmetryAxisEnum.ZHalfY => Matrix.CreateRotationY(half) * Matrix.CreateRotationZ(pi),
            MySymmetryAxisEnum.XHalfX => Matrix.CreateRotationX(-half) * Matrix.CreateRotationX(pi),
            MySymmetryAxisEnum.YHalfX => Matrix.CreateRotationX(-half) * Matrix.CreateRotationY(pi),
            MySymmetryAxisEnum.ZHalfX => Matrix.CreateRotationX(-half) * Matrix.CreateRotationZ(pi),
            MySymmetryAxisEnum.XHalfZ => Matrix.CreateRotationZ(-half) * Matrix.CreateRotationX(pi),
            MySymmetryAxisEnum.YHalfZ => Matrix.CreateRotationZ(-half) * Matrix.CreateRotationY(pi),
            MySymmetryAxisEnum.ZHalfZ => Matrix.CreateRotationZ(-half) * Matrix.CreateRotationZ(pi),
            MySymmetryAxisEnum.XMinusHalfZ => Matrix.CreateRotationZ(half) * Matrix.CreateRotationX(pi),
            MySymmetryAxisEnum.YMinusHalfZ => Matrix.CreateRotationZ(half) * Matrix.CreateRotationY(pi),
            MySymmetryAxisEnum.ZMinusHalfZ => Matrix.CreateRotationZ(half) * Matrix.CreateRotationZ(pi),
            MySymmetryAxisEnum.XMinusHalfX => Matrix.CreateRotationX(half) * Matrix.CreateRotationX(pi),
            MySymmetryAxisEnum.YMinusHalfX => Matrix.CreateRotationX(half) * Matrix.CreateRotationY(pi),
            MySymmetryAxisEnum.ZMinusHalfX => Matrix.CreateRotationX(half) * Matrix.CreateRotationZ(pi),
            MySymmetryAxisEnum.MinusHalfX => Matrix.CreateRotationX(half),
            MySymmetryAxisEnum.MinusHalfY => Matrix.CreateRotationY(half),
            MySymmetryAxisEnum.MinusHalfZ => Matrix.CreateRotationZ(half),
            _ => Matrix.Identity,
        };

        // Turned in the block's own space, then placed like the block
        var result = turn * source;
        result.Translation = Vector3.Zero;

        // The kinds that shift by one cell sideways, as the builder does; the "Odd" kinds only when the turned block's
        // left is along a direction the plane (or for the test kind, the block's own axis) decides
        var planeOdd = normal == Vector3.Right ? Vector3.Up : normal == Vector3.Up ? Vector3.Forward : Vector3.Left;
        var shifts = option switch
        {
            MySymmetryAxisEnum.OffsetX or MySymmetryAxisEnum.YThenOffsetX or MySymmetryAxisEnum.ZThenOffsetX => true,
            MySymmetryAxisEnum.YThenOffsetXOdd or MySymmetryAxisEnum.ZThenOffsetXOdd => Math.Abs(Vector3.Dot(result.Left, planeOdd)) > 0.9f,
            MySymmetryAxisEnum.OffsetXOddTest => Math.Abs(Vector3.Dot(result.Left, oddTest)) > 0.9f,
            _ => false,
        };
        if (shifts)
            offset = Vector3I.Round(result.Left);

        return result;
    }
}
