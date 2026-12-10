using ClientPlugin.Editor;
using HarmonyLib;
using Sandbox.Game.World;
using VRage.Game.Utils;

namespace ClientPlugin.Patches;

/// <summary>
/// The gameplay screen builds the camera's projection from its field of view in this call, every frame. While the
/// editor is open the editor's angle goes on first, so the frame always uses it, whatever else set the camera's angle
/// since the last frame (the game's options, or a field of view plugin).
/// </summary>
[HarmonyPatch(typeof(MyCamera), nameof(MyCamera.Update))]
public static class CameraFovPatch
{
    // ReSharper disable once UnusedMember.Local
    private static void Prefix(MyCamera __instance)
    {
        if (CameraFov.Active && __instance == MySector.MainCamera)
            CameraFov.Apply(__instance);
    }
}
