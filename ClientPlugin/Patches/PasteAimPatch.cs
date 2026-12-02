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
        if (!ShipyardController.IsOpen || MyBlockBuilderBase.PlacementProvider == null || MySector.MainCamera == null)
            return true;

        var direction = MyBlockBuilderBase.IntersectionDirection;
        if (!direction.IsValid() || direction.LengthSquared() < 0.5)
            return true;

        __result = MatrixD.CreateWorld(MyBlockBuilderBase.IntersectionStart, direction, MySector.MainCamera.WorldMatrix.Up);
        return false;
    }
}
