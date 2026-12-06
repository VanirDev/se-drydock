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
/// from SymmetryX / Y / Z, the swap to MirroringBlock, and the one-cell shift of the "OffsetX" kinds. Not ported: the
/// conditional shifts of the "...OffsetXOdd" kinds, which few blocks use. Big blocks without mirroring settings keep
/// their cells mirrored as a box, on purpose: they come out centred on the mirrored cells.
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
        var orientation = (MyBlockOrientation)source.BlockOrientation;
        orientation.GetMatrix(out Matrix matrix);
        Vector3I sourceMin = source.Min;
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
        builder.BlockOrientation = mirrored;
        builder.SubtypeName = definition.Id.SubtypeName;

        // The mirrored block covers the mirrored cells; a block whose turned size differs is centred on them
        var min = box.Min;
        MySlimBlock.ComputeMax(definition, mirrored, ref min, out var newMax);
        var size = newMax - min;
        if (size != box.Max - box.Min)
        {
            var doubledCenter = box.Min + box.Max;
            min = new Vector3I(FloorHalf(doubledCenter.X - size.X), FloorHalf(doubledCenter.Y - size.Y), FloorHalf(doubledCenter.Z - size.Z));
        }

        builder.Min = min;

        // Then turned: the same block, on turned cells
        orientation = builder.BlockOrientation;
        var turn = Turn;
        builder.BlockOrientation = MatrixI.Transform(ref orientation, ref turn);
        min = builder.Min;
        MySlimBlock.ComputeMax(definition, orientation, ref min, out var turnedMax);
        builder.Min = CellTransform.Apply(turn, new BoundingBoxI(min, turnedMax)).Min;
        return builder;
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
        if (Math.Abs(Math.Abs(Vector3.Dot(source.Right, normal)) - 1f) < 0.01f)
            option = definition.SymmetryX;
        else if (Math.Abs(Math.Abs(Vector3.Dot(source.Up, normal)) - 1f) < 0.01f)
            option = definition.SymmetryY;
        else if (Math.Abs(Math.Abs(Vector3.Dot(source.Forward, normal)) - 1f) < 0.01f)
            option = definition.SymmetryZ;
        else
            option = MySymmetryAxisEnum.None;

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

        // The kinds that shift by one cell sideways, as the builder does
        if (option is MySymmetryAxisEnum.OffsetX or MySymmetryAxisEnum.YThenOffsetX or MySymmetryAxisEnum.ZThenOffsetX)
            offset = Vector3I.Round(result.Left);

        return result;
    }
}
