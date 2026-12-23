using System.Collections.Generic;
using System.Reflection;
using ClientPlugin.Editor;
using ClientPlugin.Multiplayer;
using HarmonyLib;
using Sandbox.Game.Entities;

namespace ClientPlugin.Patches;

/// <summary>
/// Marks the blocks the block builder places, for <see cref="BuilderEdits"/> to copy. The builder places blocks only
/// through two requests (a line or plane of blocks, and single blocks), which run where the world's grids are: offline
/// within the builder's call, in a shared world on the host, also for the guests' builders. The blocks are added while
/// the flag is set; blocks added any other way, such as a welded projection, a script or a mod, are not.
/// </summary>
[HarmonyPatch]
public static class BuildRequestPatch
{
    // ReSharper disable once UnusedMember.Local
    private static IEnumerable<MethodBase> TargetMethods()
    {
        yield return AccessTools.Method(typeof(MyCubeGrid), "BuildBlocksAreaRequest");
        yield return AccessTools.Method(typeof(MyCubeGrid), "BuildBlocksRequest");
    }

    // ReSharper disable once UnusedMember.Local
    private static void Prefix(out Acting.Scope __state)
    {
        __state = Acting.AsSender();
        BuilderEdits.AddingByBuilder = true;
    }

    // ReSharper disable once UnusedMember.Local
    private static void Finalizer(Acting.Scope __state)
    {
        BuilderEdits.AddingByBuilder = false;
        __state.Dispose();
    }
}

/// <summary>What the game does to grids for a guest of a shared world goes into that guest's undo step (<see cref="Acting"/>).</summary>
[HarmonyPatch]
public static class GuestRequestPatch
{
    // ReSharper disable once UnusedMember.Local
    private static IEnumerable<MethodBase> TargetMethods()
    {
        foreach (var name in new[] { "RazeBlocksAreaRequest", nameof(MyCubeGrid.RazeBlocksRequest), "ColorBlockRequest", "ColorGridFriendlyRequest", "SkinBlockRequest", "SkinGridFriendlyRequest",
                     "PasteBlocksToGridServer_Implementation", nameof(MyCubeGrid.TryPasteGrid_Implementation) })
            yield return AccessTools.Method(typeof(MyCubeGrid), name);
        yield return AccessTools.Method(typeof(MyCubeBuilder), "RequestGridSpawn");
    }

    // ReSharper disable once UnusedMember.Local
    private static void Prefix(out Acting.Scope __state) => __state = Acting.AsSender();

    // ReSharper disable once UnusedMember.Local
    private static void Finalizer(Acting.Scope __state) => __state.Dispose();
}
