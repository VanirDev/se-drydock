using ClientPlugin.Editor;
using HarmonyLib;
using VRageRender;

namespace ClientPlugin.Patches;

/// <summary>
/// The gameplay screen rebuilds the render environment (sky, sun, ambient light) from the sector every frame and sends
/// it with this call. While the editor is open the editor's scene settings are applied on top.
/// </summary>
[HarmonyPatch(typeof(MyRenderProxy), nameof(MyRenderProxy.UpdateRenderEnvironment))]
public static class SceneEnvironmentPatch
{
    // ReSharper disable once UnusedMember.Local
    private static void Prefix(ref MyEnvironmentData data, ref bool resetEyeAdaptation)
    {
        if (!ShipyardController.IsOpen)
            return;

        if (Scene.Apply(ref data))
            resetEyeAdaptation = true;
    }
}
