using ClientPlugin.Editor;
using HarmonyLib;
using Sandbox;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Cube;
using VRage.Game.Entity;
using VRage.Utils;
using VRageMath;

namespace ClientPlugin.Patches;

/// <summary>
/// Reports every change to a grid's blocks to the <see cref="UndoHistory"/>: the primitives every way of adding,
/// removing and painting blocks goes through, and grids closing. Grids appearing come from MyEntities.OnEntityAdd.
/// Whether a change is recorded is decided by the history alone (<c>UndoHistory.IsRecording</c>).
/// </summary>
[HarmonyPatch]
public static class UndoHooksPatch
{
    [HarmonyPrefix]
    [HarmonyPatch(typeof(MyCubeGrid), "RemoveBlockInternal")]
    // ReSharper disable once UnusedMember.Local
    private static void RemoveBlockInternalPrefix(MyCubeGrid __instance, MySlimBlock block)
    {
        if (block != null && block.CubeGrid == __instance)
            UndoHistory.OnRemoving(__instance, block);
    }

    [HarmonyPostfix]
    [HarmonyPatch(typeof(MyCubeGrid), "NotifyBlockAdded")]
    // ReSharper disable once UnusedMember.Local
    private static void NotifyBlockAddedPostfix(MyCubeGrid __instance, MySlimBlock block)
    {
        if (block != null)
            UndoHistory.OnAdded(__instance, block);
    }

    [HarmonyPrefix]
    [HarmonyPatch(typeof(MyCubeGrid), nameof(MyCubeGrid.ChangeColorAndSkin))]
    // ReSharper disable once UnusedMember.Local
    private static void ChangeColorAndSkinPrefix(MyCubeGrid __instance, MySlimBlock block, Vector3? newHSV, MyStringHash? skinSubtypeId)
    {
        if (block != null)
            UndoHistory.OnPainting(__instance, block, newHSV, skinSubtypeId);
    }

    /// <summary>
    /// The block builder's removal drops the block's inventory into space (OnRemovedByCubeBuilder), so the saved
    /// block leaves it out: an undo must not bring the items back a second time.
    /// </summary>
    [HarmonyPrefix]
    [HarmonyPatch(typeof(MyCubeGrid), "RemoveBlockByCubeBuilder")]
    // ReSharper disable once UnusedMember.Local
    private static void RemoveBlockByCubeBuilderPrefix() => UndoHistory.RemovingByBuilder = true;

    [HarmonyFinalizer]
    [HarmonyPatch(typeof(MyCubeGrid), "RemoveBlockByCubeBuilder")]
    // ReSharper disable once UnusedMember.Local
    private static void RemoveBlockByCubeBuilderFinalizer() => UndoHistory.RemovingByBuilder = false;

    [HarmonyPrefix]
    [HarmonyPatch(typeof(MySandboxGame), nameof(MySandboxGame.ProcessInvoke))]
    // ReSharper disable once UnusedMember.Local
    private static void ProcessInvokePrefix() => UndoHistory.InvokeDepth++;

    [HarmonyFinalizer]
    [HarmonyPatch(typeof(MySandboxGame), nameof(MySandboxGame.ProcessInvoke))]
    // ReSharper disable once UnusedMember.Local
    private static void ProcessInvokeFinalizer() => UndoHistory.InvokeDepth--;

    /// <summary>A grid merging into another goes away without closing the usual way (MoveBlocksAndClose).</summary>
    [HarmonyPrefix]
    [HarmonyPatch(typeof(MyCubeGrid), "MergeGridInternal")]
    // ReSharper disable once UnusedMember.Local
    private static void MergeGridInternalPrefix(MyCubeGrid gridToMerge)
    {
        if (gridToMerge != null)
            UndoHistory.OnGridClosing(gridToMerge);
    }

    [HarmonyPrefix]
    [HarmonyPatch(typeof(MyEntity), nameof(MyEntity.Close))]
    // ReSharper disable once UnusedMember.Local
    private static void ClosePrefix(MyEntity __instance)
    {
        if (__instance is MyCubeGrid grid)
            UndoHistory.OnGridClosing(grid);
    }
}
