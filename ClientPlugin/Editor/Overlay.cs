using Sandbox.Game.Entities.Cube;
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

    public static readonly Color HoverColor = new Color(80, 190, 255);

    public static void DrawBlockBox(MySlimBlock block, Color color)
    {
        var grid = block.CubeGrid;
        var size = grid.GridSize;
        var half = new Vector3D(size / 2);

        var box = new BoundingBoxD(block.Min * size - half, block.Max * size + half).Inflate(size * 0.02);
        var world = grid.WorldMatrix;
        var lineWidth = size * 0.03f;

        MySimpleObjectDraw.DrawTransparentBox(ref world, ref box, ref color, MySimpleObjectRasterizer.Wireframe, 1,
            lineWidth, lineMaterial: LineMaterial, blendType: MyBillboard.BlendTypeEnum.PostPP);

        var fill = color * 0.15f;
        MySimpleObjectDraw.DrawTransparentBox(ref world, ref box, ref fill, MySimpleObjectRasterizer.Solid, 1,
            faceMaterial: LineMaterial, blendType: MyBillboard.BlendTypeEnum.Standard);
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
