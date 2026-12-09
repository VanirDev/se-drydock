using ClientPlugin.Editor;
using HarmonyLib;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Cube;
using Sandbox.Game.World;
using VRageMath;

namespace ClientPlugin.Patches;

/// <summary>
/// The grid clipboard aims its paste preview along the camera's (or head's) forward direction. In the editor it
/// aims along the ray under the mouse cursor, the same ray the block builder uses.
/// </summary>
[HarmonyPatch(typeof(MyGridClipboard), "GetPasteMatrix")]
public static class PasteAimPatch
{
    // ReSharper disable once UnusedMember.Local
    private static bool Prefix(ref MatrixD __result)
    {
        if (!DrydockController.IsOpen || MyBlockBuilderBase.PlacementProvider == null || MySector.MainCamera == null)
            return true;

        var direction = MyBlockBuilderBase.IntersectionDirection;
        if (!direction.IsValid() || direction.LengthSquared() < 0.5)
            return true;

        __result = MatrixD.CreateWorld(MyBlockBuilderBase.IntersectionStart, direction, MySector.MainCamera.WorldMatrix.Up);
        return false;
    }
}

/// <summary>
/// The grid clipboard looks for a grid to snap to only as far as the copied blocks were from the camera
/// (<c>m_dragDistance</c>), which suits first person building. In the editor the camera orbits and zooms freely, so
/// the grid under the cursor is often further away. While the editor is open the snap test reaches as far as the
/// cursor ray; where the preview floats over empty space is unchanged.
/// </summary>
[HarmonyPatch(typeof(MyGridClipboard), "UpdateHitEntity")]
public static class PasteSnapReachPatch
{
    private const float Reach = 5000f;

    private static readonly AccessTools.FieldRef<MyGridClipboard, float> DragDistance =
        AccessTools.FieldRefAccess<MyGridClipboard, float>("m_dragDistance");

    // ReSharper disable once UnusedMember.Local
    private static void Prefix(MyGridClipboard __instance, out float __state)
    {
        __state = -1f;
        if (!DrydockController.IsOpen)
            return;

        __state = DragDistance(__instance);
        DragDistance(__instance) = Reach + ProjectionView.ExtraDistance;
    }

    // ReSharper disable once UnusedMember.Local
    private static void Finalizer(MyGridClipboard __instance, float __state)
    {
        if (__state >= 0f)
            DragDistance(__instance) = __state;
    }
}
