using System;
using System.Collections.Generic;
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
    private static readonly Color SelectionColor = new Color(80, 190, 255) * 0.8f;

    /// <summary>Selections bigger than this only outline this many blocks, to keep the frame rate up.</summary>
    private const int MaxSelectionOutlines = 4000;

    /// <summary>
    /// Wireframe around the block exactly like the one shown when aiming a hand welder at it.
    /// </summary>
    public static void DrawHoverHighlight(MySlimBlock block) => DrawBlockOutline(block, HoverColor);

    /// <summary>The same wireframe in the selection colour around every selected block.</summary>
    public static void DrawSelection(IEnumerable<MySlimBlock> blocks)
    {
        var drawn = 0;
        foreach (var block in blocks)
        {
            if (drawn++ >= MaxSelectionOutlines)
                return;

            DrawBlockOutline(block, SelectionColor);
        }
    }

    private static void DrawBlockOutline(MySlimBlock block, Color color)
    {
        var grid = block.CubeGrid;
        var definition = block.BlockDefinition;

        block.Orientation.GetMatrix(out Matrix orientation);
        MatrixD gridWorld = grid.Physics?.GetWorldMatrix() ?? grid.WorldMatrix;
        MatrixD blockWorld = orientation;
        blockWorld = blockWorld * Matrix.CreateTranslation(block.Position) * Matrix.CreateScale(grid.GridSize) * gridWorld;

        // The welder's widths, but never thinner than about two pixels, as the editor camera is often far away
        var lineWidth = grid.GridSizeEnum == MyCubeSize.Large ? 0.06f : 0.03f;
        var camera = MySector.MainCamera;
        if (camera != null)
        {
            var distance = (float)Vector3D.Distance(camera.Position, blockWorld.Translation);
            lineWidth = Math.Max(lineWidth, distance * 0.0025f);
        }
        var half = new Vector3(0.5f);
        var margin = new Vector3(0.05f);
        var box = new BoundingBoxD(-definition.Center - half - margin, definition.Size - definition.Center - half + margin);

        var renderObjectId = grid.Render.GetRenderObjectID();
        if (renderObjectId == uint.MaxValue)
        {
            MySimpleObjectDraw.DrawTransparentBox(ref blockWorld, ref box, ref color, MySimpleObjectRasterizer.Wireframe, 1,
                lineWidth, null, HoverMaterial);
            return;
        }

        // Attached to the grid's render object, so the outline does not lag behind a moving grid
        var worldToLocal = MatrixD.Invert(grid.PositionComp.WorldMatrixRef);
        MySimpleObjectDraw.DrawAttachedTransparentBox(ref blockWorld, ref box, ref color, renderObjectId, ref worldToLocal,
            MySimpleObjectRasterizer.Wireframe, Vector3I.One, lineWidth, null, HoverMaterial, onlyFrontFaces: false,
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

    private static void DrawAxis(Vector3D origin, Vector3D direction, float length, float thickness, Color color)
    {
        MyTransparentGeometry.AddLineBillboard(LineMaterial, color.ToVector4(), origin, (Vector3)direction, length,
            thickness, MyBillboard.BlendTypeEnum.PostPP);
    }
}
