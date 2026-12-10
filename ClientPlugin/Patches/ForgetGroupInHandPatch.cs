using ClientPlugin.Editor;
using HarmonyLib;
using Sandbox.Game.Entities;

namespace ClientPlugin.Patches;

/// <summary>
/// Every time the block builder takes a block in hand or puts it away (the editor's and the game's toolbar, the G menu
/// and radial menu, putting the block away, closing the editor), the block in hand no longer comes from a variant
/// group's palette tile. <see cref="BuilderBlocks.PickTile"/> remembers the group after its own activation, and variant
/// steps (Ctrl + wheel, the variant pane) don't activate, so they keep the group tile in hand.
/// </summary>
[HarmonyPatch]
public static class ForgetGroupInHandPatch
{
    [HarmonyPatch(typeof(MyCubeBuilder), nameof(MyCubeBuilder.Activate))]
    [HarmonyPostfix]
    // ReSharper disable once UnusedMember.Local
    private static void ActivatePostfix()
    {
        BuilderBlocks.ForgetGroupInHand();
    }

    [HarmonyPatch(typeof(MyCubeBuilder), nameof(MyCubeBuilder.Deactivate))]
    [HarmonyPostfix]
    // ReSharper disable once UnusedMember.Local
    private static void DeactivatePostfix()
    {
        BuilderBlocks.ForgetGroupInHand();
    }
}
