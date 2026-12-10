using ClientPlugin.Editor;
using HarmonyLib;
using Sandbox.Game.Entities;

namespace ClientPlugin.Patches;

/// <summary>
/// Every time the block builder takes a block in hand or puts it away (the game's toolbar, G menu and radial menu,
/// putting the block away, closing the editor), the block in hand no longer comes from a variant group's palette tile.
/// The group tile's own pick is remembered after its activation (<see cref="BuilderBlocks.PickTile"/>), and stepping
/// through variants (Ctrl + wheel, the variant pane) does not activate, so both keep the group tile in hand.
/// </summary>
[HarmonyPatch]
public static class ForgetGroupPickPatch
{
    [HarmonyPatch(typeof(MyCubeBuilder), nameof(MyCubeBuilder.Activate))]
    [HarmonyPostfix]
    // ReSharper disable once UnusedMember.Local
    private static void ActivatePostfix()
    {
        BuilderBlocks.ForgetGroupPick();
    }

    [HarmonyPatch(typeof(MyCubeBuilder), nameof(MyCubeBuilder.Deactivate))]
    [HarmonyPostfix]
    // ReSharper disable once UnusedMember.Local
    private static void DeactivatePostfix()
    {
        BuilderBlocks.ForgetGroupPick();
    }
}
