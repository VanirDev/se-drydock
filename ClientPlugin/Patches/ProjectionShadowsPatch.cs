using System.Reflection;
using ClientPlugin.Editor;
using HarmonyLib;

namespace ClientPlugin.Patches;

/// <summary>
/// The shadow cascades cover set depths from the camera, the nearest the sharpest. With the orthographic camera set
/// back (<see cref="ProjectionView"/>) they move out by the same distance, so they cover what is around the pivot
/// as they do in perspective.
/// </summary>
[HarmonyPatch]
public static class ProjectionShadowsPatch
{
    // ReSharper disable once UnusedMember.Local
    private static MethodBase TargetMethod() =>
        AccessTools.Method(AccessTools.TypeByName("VRageRender.MyRenderSettings1Extensions"), "ShadowCascadeSplit");

    // ReSharper disable once UnusedMember.Local
    private static void Postfix(ref float __result)
    {
        __result += ProjectionView.ExtraDistance;
    }
}
