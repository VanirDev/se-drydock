using ClientPlugin.Editor;
using HarmonyLib;
using Sandbox.Game.Entities;

namespace ClientPlugin.Patches;

/// <summary>
/// When the block builder's target grid changes, it switches the block in hand to the size of that grid
/// (the <c>CurrentGrid</c> setter of <c>MyCubeBuilder</c>). In the editor the size is chosen by the palette tile
/// or toolbar slot the block was taken from, so the grid under the cursor must not change it. Turns off the
/// builder's size modes for the duration of that setter only; activating a block keeps its size toggle.
/// </summary>
[HarmonyPatch]
public static class KeepCubeSizePatch
{
    private static bool inCurrentGridSetter;

    [HarmonyPatch(typeof(MyCubeBuilder), "CurrentGrid", MethodType.Setter)]
    [HarmonyPrefix]
    // ReSharper disable once UnusedMember.Local
    private static void SetterPrefix()
    {
        inCurrentGridSetter = ShipyardController.IsOpen;
    }

    [HarmonyPatch(typeof(MyCubeBuilder), "CurrentGrid", MethodType.Setter)]
    [HarmonyFinalizer]
    // ReSharper disable once UnusedMember.Local
    private static void SetterFinalizer()
    {
        inCurrentGridSetter = false;
    }

    [HarmonyPatch(typeof(MyCubeBuilder), nameof(MyCubeBuilder.IsCubeSizeModesAvailable), MethodType.Getter)]
    [HarmonyPostfix]
    // ReSharper disable once UnusedMember.Local
    private static void SizeModesPostfix(ref bool __result)
    {
        if (inCurrentGridSetter)
            __result = false;
    }
}
