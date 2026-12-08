using System;
using ClientPlugin.Editor;
using HarmonyLib;
using Sandbox.Game.World;
using Sandbox.Game.Entities.Cube;
using VRageMath;
using VRageRender;

namespace ClientPlugin.Patches;

/// <summary>
/// The block builder's rotation cube is drawn in a viewport of its own at the top right corner of the screen, where
/// the editor has its panels. While the editor is open the cube goes into <see cref="Area"/> instead. The game hands
/// the viewport to the renderer by id, so setting it again after the game replaces the game's one for the frame.
/// The renderer places a viewport (X, Y, W, H) at ((X + screen width - W) / 2, Y / 2), which is only where it says
/// for the top right corner the game uses, so the area is converted to that.
/// </summary>
[HarmonyPatch(typeof(MyBlockBuilderRotationHints), nameof(MyBlockBuilderRotationHints.CalculateRotationHints))]
public static class RotationHintsPlacementPatch
{
    private const int ViewProjectionId = 0;

    private static readonly AccessTools.FieldRef<MyBlockBuilderRotationHints, MyBillboardViewProjection> ViewProjection =
        AccessTools.FieldRefAccess<MyBlockBuilderRotationHints, MyBillboardViewProjection>("m_viewProjection");

    /// <summary>Where the editor wants the rotation cube, in screen pixels, or null for where the game puts it.</summary>
    public static RectangleF? Area { get; set; }

    // ReSharper disable once UnusedMember.Local
    private static void Postfix(MyBlockBuilderRotationHints __instance, MatrixD drawMatrix)
    {
        if (!ShipyardController.IsOpen || Area is not { } area || area.Width < 1 || area.Height < 1 || !drawMatrix.IsValid())
            return;

        var screenWidth = MySector.MainCamera?.Viewport.Width ?? 0f;
        if (screenWidth <= 0)
            return;

        ref var viewProjection = ref ViewProjection(__instance);
        viewProjection.Viewport = new MyViewport(2 * area.X + area.Width - screenWidth, 2 * area.Y, area.Width, area.Height);
        viewProjection.Projection = Matrix.CreatePerspectiveFieldOfView((float)Math.PI / 4f, area.Width / area.Height, 0.1f, 10f);
        MyRenderProxy.AddBillboardViewProjection(ViewProjectionId, viewProjection);
    }
}
