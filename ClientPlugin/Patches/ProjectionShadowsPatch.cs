using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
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

/// <summary>
/// The shadow lookup moves each point towards the camera by a share of its distance (the shadow settings' ZBias, 1%),
/// against shadow acne. With the orthographic camera set back that would be metres, losing cast shadows and banding
/// lit faces, so the share shrinks to what it is at the orbit distance.
/// </summary>
[HarmonyPatch]
public static class ProjectionShadowBiasPatch
{
    // ReSharper disable once UnusedMember.Local
    private static MethodBase TargetMethod() =>
        AccessTools.Method(AccessTools.TypeByName("VRageRender.MyShadowCascades"), "FillConstantBuffer");

    // ReSharper disable once UnusedMember.Local
    private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
    {
        var zBias = AccessTools.Field(AccessTools.TypeByName("VRageRender.MyShadowsSettings+Struct"), "ZBias");
        var scaled = AccessTools.Method(typeof(ProjectionShadowBiasPatch), nameof(Scaled));
        var found = false;
        foreach (var instruction in instructions)
        {
            yield return instruction;
            if (instruction.LoadsField(zBias))
            {
                found = true;
                yield return new CodeInstruction(OpCodes.Call, scaled);
            }
        }

        if (!found)
            VRage.Utils.MyLog.Default.WriteLine($"{Plugin.Name}: the shadow bias was not found, orthographic shadows will be off");
    }

    private static float Scaled(float zBias) => zBias * ProjectionView.DistanceRatio;
}
