using System;
using System.Collections.Generic;
using System.Linq;
using Sandbox.Game.Entities.Cube;
using Sandbox.Game.World;
using VRage.Game;
using VRage.Utils;
using VRageMath;
using VRageRender;

namespace ClientPlugin.Editor;

/// <summary>
/// 3D overlays drawn into the world with billboards. Call these from the editor screen's draw,
/// the game submits the billboards after all screens have drawn.
/// </summary>
public static class Overlay
{
    private static readonly MyStringId LineMaterial = MyStringId.GetOrCompute("Square");

    // Same look as the welder's target highlight (MyWelder, MyRenderComponentEngineerTool.DrawHighlight)
    private static readonly MyStringId HoverMaterial = MyStringId.GetOrCompute("GizmoDrawLine");
    private static readonly Color HoverColor = Color.Green * 0.75f;
    // The welder's line texture is green, the selection uses the white one so it can be tinted
    private static readonly MyStringId SelectionMaterial = MyStringId.GetOrCompute("GizmoDrawLineWhite");
    private static readonly Color SelectionColor = new Color(80, 190, 255) * 0.9f;

    /// <summary>
    /// Selections bigger than this get one box around the selected blocks of each grid instead of an outline per
    /// block, which costs about 10 microseconds each per frame.
    /// </summary>
    private const int MaxSelectionOutlines = 1000;

    /// <summary>
    /// Wireframe around the block exactly like the one shown when aiming a hand welder at it.
    /// </summary>
    public static void DrawHoverHighlight(MySlimBlock block) => DrawBlockOutline(block, HoverColor, HoverMaterial, null);

    private static readonly Color ObstructionColor = new Color(255, 60, 50);

    private static readonly Color FindColor = new Color(255, 240, 120);

    /// <summary>
    /// A block to find among others (a colour in use in the paint panel, the eyedropper's block): a pale yellow
    /// outline twice as thick as a hover, pulsing, so it reads on any paint without covering it.
    /// </summary>
    public static void DrawFindHighlight(MySlimBlock block) => DrawBlockOutline(block, FindColor * FindPulse, SelectionMaterial, null, 2f);

    private static float FindPulse => 0.7f + 0.3f * (float)Math.Sin(Sandbox.MySandboxGame.TotalGamePlayTimeInMilliseconds * 0.008);

    /// <summary>Red wireframe around a block that is in the way of a move.</summary>
    public static void DrawObstruction(MySlimBlock block) => DrawBlockOutline(block, ObstructionColor, SelectionMaterial, null);

    /// <summary>
    /// The selection: one box around each grid selected as a whole, and the hover wireframe in the selection colour
    /// around every other selected block.
    /// </summary>
    public static void DrawSelection(Editor.Selection selection)
    {
        var wholeGrids = selection.WholeGrids();
        foreach (var grid in wholeGrids)
            DrawGridBox(grid, hovered: false);

        DrawSelection(wholeGrids.Count == 0 ? selection.Blocks : selection.Blocks.Where(block => !wholeGrids.Contains(block.CubeGrid)).ToList());

        // The rest of a subassembly a single block of which is selected goes along too
        var split = selection.Symmetric();
        var along = split.Leads.Where(block => !selection.Contains(block)).ToList();
        if (along.Count > 0)
            DrawSelection(along);
        DrawSymmetric(split.Followers);
    }

    private static readonly Color GridHoverColor = new Color(90, 220, 110) * 0.8f;

    /// <summary>A box around a whole grid: in the selection colour, or the hover colour.</summary>
    public static void DrawGridBox(Sandbox.Game.Entities.MyCubeGrid grid, bool hovered)
    {
        var world = grid.PositionComp.WorldMatrixRef;
        var size = grid.GridSize;
        var box = new BoundingBoxD((Vector3D)grid.Min * size - size / 2 - 0.1, (Vector3D)grid.Max * size + size / 2 + 0.1);
        var color = hovered ? GridHoverColor : SelectionColor;
        var lineWidth = grid.GridSizeEnum == MyCubeSize.Large ? 0.1f : 0.05f;
        var camera = MySector.MainCamera;
        if (camera != null)
            lineWidth = Math.Max(lineWidth, (float)Vector3D.Distance(camera.Position, world.Translation) * 0.002f);

        MySimpleObjectDraw.DrawTransparentBox(ref world, ref box, ref color, MySimpleObjectRasterizer.Wireframe, 1, lineWidth, null, SelectionMaterial);
    }

    private static readonly Color SymmetricColor = new Color(60, 255, 215);

    /// <summary>Outlines, in their own colour, of the symmetric copies that go along with the selection.</summary>
    public static void DrawSymmetric(IEnumerable<MySlimBlock> blocks)
    {
        GridFrame frame = null;
        var shown = 0;
        foreach (var block in blocks)
        {
            if (frame == null || frame.Grid != block.CubeGrid)
                frame = new GridFrame(block.CubeGrid);

            DrawBlockOutline(block, SymmetricColor, SelectionMaterial, frame);
            if (++shown >= MaxSelectionOutlines)
                break;
        }
    }

    // A large target (a big subassembly, a wide paint brush) is shown by its first blocks and its boxes
    private const int MaxTargetOutlines = 400;

    /// <summary>
    /// What an action on the hovered blocks acts on (<see cref="Targets"/>), drawn the same in every tool: the blocks
    /// in the hover colour, their symmetric copies in the symmetric colour, and a box around each subassembly.
    /// </summary>
    public static void DrawTarget(SymmetrySplit split)
    {
        var shown = 0;
        GridFrame frame = null;
        foreach (var block in split.Leads)
        {
            if (frame == null || frame.Grid != block.CubeGrid)
                frame = new GridFrame(block.CubeGrid);

            DrawBlockOutline(block, HoverColor, HoverMaterial, frame);
            if (++shown >= MaxTargetOutlines)
                break;
        }

        DrawSymmetric(split.Followers.Take(MaxTargetOutlines));

        // The subassemblies among them, each with the members it has there
        var boxes = new Dictionary<Subassembly, (Sandbox.Game.Entities.MyCubeGrid Grid, BoundingBoxI Box)>();
        foreach (var block in split.All)
        {
            var subassembly = Subassemblies.Find(block);
            if (subassembly == null)
                continue;

            var box = CellBox.Of(block);
            boxes[subassembly] = boxes.TryGetValue(subassembly, out var existing) ? (existing.Grid, existing.Box.Include(ref box)) : (block.CubeGrid, box);
        }

        foreach (var (grid, box) in boxes.Values)
            DrawCellBox(grid, box);
    }

    /// <summary>A mirror plane of the grid: a faint slab across the grid in the axis' colour.</summary>
    public static void DrawMirrorPlane(Sandbox.Game.Entities.MyCubeGrid grid, int axis, int doubled)
    {
        var world = grid.PositionComp.WorldMatrixRef;
        var size = grid.GridSize;
        var margin = 2 * size;
        var min = (Vector3D)grid.Min * size - size / 2 - margin;
        var max = (Vector3D)grid.Max * size + size / 2 + margin;
        var at = doubled / 2.0 * size;
        var thickness = size * 0.02;
        min.SetDim(axis, at - thickness);
        max.SetDim(axis, at + thickness);

        var box = new BoundingBoxD(min, max);
        var axisColor = ClientPlugin.UI.Theme.AxisColors[axis];
        var fill = axisColor * 0.12f;
        MySimpleObjectDraw.DrawTransparentBox(ref world, ref box, ref fill, MySimpleObjectRasterizer.Solid, 1, 0.01f, LineMaterial, null);
        var edge = axisColor * 0.8f;
        var lineWidth = Math.Max(size * 0.03f, MySector.MainCamera != null ? (float)Vector3D.Distance(MySector.MainCamera.Position, world.Translation) * 0.001f : 0f);
        MySimpleObjectDraw.DrawTransparentBox(ref world, ref box, ref edge, MySimpleObjectRasterizer.Wireframe, 1, lineWidth, null, SelectionMaterial);
    }

    /// <summary>
    /// The axis of rotational symmetry: a line through the grid, and at the grid's middle a spoke towards each copy
    /// (the spokes sit inside a hull built around the axis; "Axis to selection" moves them out).
    /// </summary>
    public static void DrawRotationAxis(Sandbox.Game.Entities.MyCubeGrid grid, int axis, Vector3I centerDoubled, int order)
    {
        var world = grid.PositionComp.WorldMatrixRef;
        var size = grid.GridSize;
        var center = (Vector3D)centerDoubled / 2.0 * size;
        var direction = axis == 0 ? Vector3D.Right : axis == 1 ? Vector3D.Up : Vector3D.Backward;
        var min = (Vector3D)grid.Min * size - size * 2;
        var max = (Vector3D)grid.Max * size + size * 2;
        var from = center;
        var to = center;
        from.SetDim(axis, min.GetDim(axis));
        to.SetDim(axis, max.GetDim(axis));

        var a = Vector3D.Transform(from, world);
        var b = Vector3D.Transform(to, world);
        var color = new Color(230, 90, 230);
        var thickness = Math.Max(size * 0.06f, MySector.MainCamera != null ? (float)Vector3D.Distance(MySector.MainCamera.Position, (a + b) / 2) * 0.0015f : 0f);
        MyTransparentGeometry.AddLineBillboard(LineMaterial, color.ToVector4(), a, (Vector3)(b - a), 1f, thickness, MyBillboard.BlendTypeEnum.Standard);

        // Dots around the axis where the copies of a point next to it go
        var worldDirection = Vector3D.TransformNormal(direction, world);
        var side = Vector3D.CalculatePerpendicularVector(worldDirection);
        var middle = Vector3D.Transform(center, world);
        for (var i = 0; i < order; i++)
        {
            var angle = MathHelper.TwoPi * i / order;
            var spoke = Vector3D.Transform(side, QuaternionD.CreateFromAxisAngle(worldDirection, angle)) * size * 2;
            MyTransparentGeometry.AddLineBillboard(LineMaterial, (color * 0.7f).ToVector4(), middle, (Vector3)spoke, 1f, thickness * 0.7f, MyBillboard.BlendTypeEnum.Standard);
        }
    }

    /// <summary>A box around cells of a grid in the subassembly colour.</summary>
    public static void DrawCellBox(Sandbox.Game.Entities.MyCubeGrid grid, BoundingBoxI cells)
    {
        var world = grid.PositionComp.WorldMatrixRef;
        var size = grid.GridSize;
        var margin = size * 0.12;
        var box = new BoundingBoxD((Vector3D)cells.Min * size - size / 2 - margin, (Vector3D)cells.Max * size + size / 2 + margin);
        var color = ClientPlugin.UI.Theme.Subassembly * 0.9f;
        var lineWidth = grid.GridSizeEnum == MyCubeSize.Large ? 0.08f : 0.04f;
        var camera = MySector.MainCamera;
        if (camera != null)
            lineWidth = Math.Max(lineWidth, (float)Vector3D.Distance(camera.Position, Vector3D.Transform(box.Center, world)) * 0.002f);

        MySimpleObjectDraw.DrawTransparentBox(ref world, ref box, ref color, MySimpleObjectRasterizer.Wireframe, 1, lineWidth, null, SelectionMaterial);
    }

    /// <summary>The same wireframe in the selection colour around every block.</summary>
    private static void DrawSelection(IReadOnlyCollection<MySlimBlock> blocks)
    {
        if (blocks.Count > MaxSelectionOutlines)
        {
            DrawSelectionBounds(blocks);
            return;
        }

        GridFrame frame = null;
        foreach (var block in blocks)
        {
            // The grid's matrices are worked out once per grid, not per block
            if (frame == null || frame.Grid != block.CubeGrid)
                frame = new GridFrame(block.CubeGrid);

            DrawBlockOutline(block, SelectionColor, SelectionMaterial, frame);
        }
    }

    /// <summary>One box per grid around its selected blocks, in grid space.</summary>
    private static void DrawSelectionBounds(IEnumerable<MySlimBlock> blocks)
    {
        var bounds = new Dictionary<Sandbox.Game.Entities.MyCubeGrid, BoundingBoxI>();
        foreach (var block in blocks)
        {
            var box = new BoundingBoxI(block.Min, block.Max);
            bounds[block.CubeGrid] = bounds.TryGetValue(block.CubeGrid, out var existing) ? existing.Include(ref box) : box;
        }

        foreach (var pair in bounds)
        {
            var grid = pair.Key;
            var frame = new GridFrame(grid);
            var world = MatrixD.CreateScale(grid.GridSize) * frame.World;
            var half = new Vector3D(0.5);
            var box = new BoundingBoxD((Vector3D)pair.Value.Min - half, (Vector3D)pair.Value.Max + half);
            var color = SelectionColor;
            var lineWidth = grid.GridSizeEnum == MyCubeSize.Large ? 0.1f : 0.05f;
            var camera = MySector.MainCamera;
            if (camera != null)
                lineWidth = Math.Max(lineWidth, (float)Vector3D.Distance(camera.Position, world.Translation) * 0.0015f);

            MySimpleObjectDraw.DrawTransparentBox(ref world, ref box, ref color, MySimpleObjectRasterizer.Wireframe, 1, lineWidth, null,
                SelectionMaterial);
        }
    }

    private sealed class GridFrame
    {
        public readonly Sandbox.Game.Entities.MyCubeGrid Grid;
        public readonly MatrixD World;
        public readonly MatrixD WorldToLocal;
        public readonly uint RenderObjectId;

        public GridFrame(Sandbox.Game.Entities.MyCubeGrid grid)
        {
            Grid = grid;
            World = grid.Physics?.GetWorldMatrix() ?? grid.WorldMatrix;
            WorldToLocal = MatrixD.Invert(grid.PositionComp.WorldMatrixRef);
            RenderObjectId = grid.Render.GetRenderObjectID();
        }
    }

    private static void DrawBlockOutline(MySlimBlock block, Color color, MyStringId material, GridFrame frame, float widthScale = 1f)
    {
        frame ??= new GridFrame(block.CubeGrid);
        var grid = block.CubeGrid;
        var definition = block.BlockDefinition;

        block.Orientation.GetMatrix(out Matrix orientation);
        MatrixD blockWorld = orientation;
        blockWorld = blockWorld * Matrix.CreateTranslation(block.Position) * Matrix.CreateScale(grid.GridSize) * frame.World;

        // The welder's widths, but never thinner than about two pixels, as the editor camera is often far away
        var lineWidth = grid.GridSizeEnum == MyCubeSize.Large ? 0.06f : 0.03f;
        var camera = MySector.MainCamera;
        if (camera != null)
        {
            var distance = (float)Vector3D.Distance(camera.Position, blockWorld.Translation);
            lineWidth = Math.Max(lineWidth, distance * 0.0025f);
        }

        lineWidth *= widthScale;
        var half = new Vector3(0.5f);
        var margin = new Vector3(0.05f);
        var box = new BoundingBoxD(-definition.Center - half - margin, definition.Size - definition.Center - half + margin);

        var renderObjectId = frame.RenderObjectId;
        if (renderObjectId == uint.MaxValue)
        {
            MySimpleObjectDraw.DrawTransparentBox(ref blockWorld, ref box, ref color, MySimpleObjectRasterizer.Wireframe, 1,
                lineWidth, null, material);
            return;
        }

        // Attached to the grid's render object, so the outline does not lag behind a moving grid
        var worldToLocal = frame.WorldToLocal;
        MySimpleObjectDraw.DrawAttachedTransparentBox(ref blockWorld, ref box, ref color, renderObjectId, ref worldToLocal,
            MySimpleObjectRasterizer.Wireframe, Vector3I.One, lineWidth, null, material, onlyFrontFaces: false,
            MyBillboard.BlendTypeEnum.Standard, gridSizedLineWidth: false);
    }

    /// <summary>Axis triad at the orbit pivot: red = right (X), green = up (Y), blue = backward (Z).</summary>
    public static void DrawPivot(OrbitCamera camera)
    {
        var length = (float)(camera.Distance * 0.04);
        var thickness = (float)(camera.Distance * 0.0015);
        var frame = camera.Frame;

        DrawAxis(camera.Pivot, frame.Right, length, thickness, new Color(230, 70, 70));
        DrawAxis(camera.Pivot, frame.Up, length, thickness, new Color(90, 210, 90));
        DrawAxis(camera.Pivot, frame.Backward, length, thickness, new Color(80, 130, 240));
    }

    /// <summary>A line from the pivot towards the light, with a dot at its end.</summary>
    public static void DrawLightDirection(OrbitCamera camera, Vector3D towardsLight)
    {
        var length = (float)(camera.Distance * 0.25);
        var thickness = (float)(camera.Distance * 0.002);
        var color = new Color(255, 210, 90);
        DrawAxis(camera.Pivot, towardsLight, length, thickness, color);
        MyTransparentGeometry.AddPointBillboard(LineMaterial, color.ToVector4(), camera.Pivot + towardsLight * length, thickness * 4, 0,
            blendType: MyBillboard.BlendTypeEnum.PostPP);
    }

    private static void DrawAxis(Vector3D origin, Vector3D direction, float length, float thickness, Color color)
    {
        MyTransparentGeometry.AddLineBillboard(LineMaterial, color.ToVector4(), origin, (Vector3)direction, length,
            thickness, MyBillboard.BlendTypeEnum.PostPP);
    }
}
