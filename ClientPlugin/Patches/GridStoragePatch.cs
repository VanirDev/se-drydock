using System;
using System.Collections.Generic;
using System.Linq;
using ClientPlugin.Editor;
using HarmonyLib;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Cube;
using Sandbox.Game.EntityComponents;
using VRage.Game;
using VRage.Game.ObjectBuilders.ComponentSystem;
using VRage.ObjectBuilders;
using VRage.Serialization;

namespace ClientPlugin.Patches;

/// <summary>
/// The game saves only the mod storage entries a mod's definitions claim. The editor's entries
/// (<see cref="GridStorage"/>) are saved too, without the warning the game logs for unclaimed entries: they are taken
/// out before the game serializes the component and put into what it made afterwards.
/// </summary>
[HarmonyPatch(typeof(MyModStorageComponent), nameof(MyModStorageComponent.Serialize))]
public static class GridStoragePatch
{
    // ReSharper disable once UnusedMember.Local
    private static void Prefix(MyModStorageComponent __instance, out Dictionary<Guid, string> __state)
    {
        // Changes the editor kept back are written first
        GridStorage.Flush(__instance.Entity as MyCubeGrid);

        __state = null;
        foreach (var key in GridStorage.RegisteredKeys)
        {
            if (!__instance.TryGetValue(key, out var value))
                continue;

            (__state ??= new Dictionary<Guid, string>())[key] = value;
            __instance.RemoveValue(key);
        }
    }

    // ReSharper disable once UnusedMember.Local
    private static void Postfix(ref MyObjectBuilder_ComponentBase __result, Dictionary<Guid, string> __state)
    {
        if (__state == null)
            return;

        if (__result is not MyObjectBuilder_ModStorageComponent builder)
        {
            builder = MyObjectBuilderSerializer.CreateNewObject<MyObjectBuilder_ModStorageComponent>();
            builder.Storage = new SerializableDictionary<Guid, string>();
            __result = builder;
        }

        builder.Storage ??= new SerializableDictionary<Guid, string>();
        foreach (var pair in __state)
            builder.Storage[pair.Key] = pair.Value;
    }

    /// <summary>The entries go back into the live component even if the game's Serialize threw.</summary>
    // ReSharper disable once UnusedMember.Local
    private static void Finalizer(MyModStorageComponent __instance, Dictionary<Guid, string> __state)
    {
        if (__state == null)
            return;

        foreach (var pair in __state)
            __instance.SetValue(pair.Key, pair.Value);
    }
}

/// <summary>
/// Subassemblies follow their blocks to another grid: when a grid merges into another (a paste onto a grid) and when
/// a grid splits. The member blocks are noted before, and their cells read in the grid they end up in after.
/// </summary>
[HarmonyPatch]
public static class SubassemblyHandOverPatch
{
    [HarmonyPrefix]
    [HarmonyPatch(typeof(MyCubeGrid), "MergeGridInternal")]
    // ReSharper disable once UnusedMember.Local
    private static void MergePrefix(MyCubeGrid gridToMerge, out List<(string Name, List<MySlimBlock> Blocks)> __state) => __state = Members(gridToMerge);

    [HarmonyPostfix]
    [HarmonyPatch(typeof(MyCubeGrid), "MergeGridInternal")]
    // ReSharper disable once UnusedMember.Local
    private static void MergePostfix(List<(string Name, List<MySlimBlock> Blocks)> __state) => HandOver(__state, null);

    [HarmonyPrefix]
    [HarmonyPatch(typeof(MyCubeGrid), nameof(MyCubeGrid.CreateSplit))]
    // ReSharper disable once UnusedMember.Local
    private static void SplitPrefix(MyCubeGrid originalGrid, out List<(string Name, List<MySlimBlock> Blocks)> __state) => __state = Members(originalGrid);

    [HarmonyPostfix]
    [HarmonyPatch(typeof(MyCubeGrid), nameof(MyCubeGrid.CreateSplit))]
    // ReSharper disable once UnusedMember.Local
    private static void SplitPostfix(MyCubeGrid originalGrid, List<(string Name, List<MySlimBlock> Blocks)> __state) => HandOver(__state, originalGrid);

    [HarmonyPrefix]
    [HarmonyPatch(typeof(MyCubeGrid), nameof(MyCubeGrid.CreateSplits))]
    // ReSharper disable once UnusedMember.Local
    private static void SplitsPrefix(MyCubeGrid originalGrid, out List<(string Name, List<MySlimBlock> Blocks)> __state) => __state = Members(originalGrid);

    [HarmonyPostfix]
    [HarmonyPatch(typeof(MyCubeGrid), nameof(MyCubeGrid.CreateSplits))]
    // ReSharper disable once UnusedMember.Local
    private static void SplitsPostfix(MyCubeGrid originalGrid, List<(string Name, List<MySlimBlock> Blocks)> __state) => HandOver(__state, originalGrid);

    private static List<(string, List<MySlimBlock>)> Members(MyCubeGrid grid)
    {
        var list = Subassemblies.Of(grid);
        return list.Count == 0 ? null : list.Select(subassembly => (subassembly.Name, Subassemblies.Blocks(grid, subassembly))).ToList();
    }

    /// <summary>Each subassembly's blocks that are now in another grid than <paramref name="stays"/> become a subassembly there.</summary>
    private static void HandOver(List<(string Name, List<MySlimBlock> Blocks)> members, MyCubeGrid stays)
    {
        if (members == null)
            return;

        foreach (var (name, blocks) in members)
        {
            foreach (var moved in blocks.Where(block => block.CubeGrid != null && block.CubeGrid != stays).GroupBy(block => block.CubeGrid))
                Subassemblies.Adopt(moved.Key, new List<(string, List<MySlimBlock>)> { (name, moved.ToList()) });
        }
    }
}
