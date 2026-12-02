using System;
using ClientPlugin.Editor;
using HarmonyLib;
using Sandbox.Game.Entities;

namespace ClientPlugin.Patches;

/// <summary>
/// Hides the block builder's ghost block and gizmo while the editor camera is being orbited or panned.
/// </summary>
[HarmonyPatch(typeof(MyCubeBuilder), nameof(MyCubeBuilder.Draw))]
public static class HideBuilderGhostPatch
{
    private static readonly Action<MyCubeBuilder> ClearRenderData =
        AccessTools.MethodDelegate<Action<MyCubeBuilder>>(AccessTools.Method(typeof(MyCubeBuilder), "ClearRenderData"));

    // ReSharper disable once UnusedMember.Local
    private static bool Prefix(MyCubeBuilder __instance)
    {
        if (!ShipyardController.HideBuilderGhost)
            return true;

        // Same as the builder does when it has nothing to show
        ClearRenderData(__instance);
        return false;
    }
}
