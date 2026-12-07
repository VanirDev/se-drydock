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
/// Subassemblies follow their blocks to another grid, nested as they were: when a grid merges into another (a paste
/// onto a grid) and when a grid splits. The member blocks are noted before, and their cells read in the grid they end
/// up in after. Blocks that merge into a grid with an opened subassembly join it, those not in a subassembly already.
/// </summary>
[HarmonyPatch]
public static class SubassemblyHandOverPatch
{
    public sealed class Before
    {
        public List<(Subassembly Copy, List<MySlimBlock> Blocks)> Subassemblies;
        public List<MySlimBlock> Blocks;
    }

    [HarmonyPrefix]
    [HarmonyPatch(typeof(MyCubeGrid), "MergeGridInternal")]
    // ReSharper disable once UnusedMember.Local
    private static void MergePrefix(MyCubeGrid __instance, MyCubeGrid gridToMerge, out Before __state) =>
        __state = Note(gridToMerge, Subassemblies.OpenIn(__instance) != Guid.Empty);

    [HarmonyPostfix]
    [HarmonyPatch(typeof(MyCubeGrid), "MergeGridInternal")]
    // ReSharper disable once UnusedMember.Local
    private static void MergePostfix(MyCubeGrid __instance, Before __state)
    {
        HandOver(__state, null);
        if (__state?.Blocks != null)
            Subassemblies.Merged(__instance, __state.Blocks);
    }

    [HarmonyPrefix]
    [HarmonyPatch(typeof(MyCubeGrid), nameof(MyCubeGrid.CreateSplit))]
    // ReSharper disable once UnusedMember.Local
    private static void SplitPrefix(MyCubeGrid originalGrid, out Before __state) => __state = Note(originalGrid, false);

    [HarmonyPostfix]
    [HarmonyPatch(typeof(MyCubeGrid), nameof(MyCubeGrid.CreateSplit))]
    // ReSharper disable once UnusedMember.Local
    private static void SplitPostfix(MyCubeGrid originalGrid, Before __state) => HandOver(__state, originalGrid);

    [HarmonyPrefix]
    [HarmonyPatch(typeof(MyCubeGrid), nameof(MyCubeGrid.CreateSplits))]
    // ReSharper disable once UnusedMember.Local
    private static void SplitsPrefix(MyCubeGrid originalGrid, out Before __state) => __state = Note(originalGrid, false);

    [HarmonyPostfix]
    [HarmonyPatch(typeof(MyCubeGrid), nameof(MyCubeGrid.CreateSplits))]
    // ReSharper disable once UnusedMember.Local
    private static void SplitsPostfix(MyCubeGrid originalGrid, Before __state) => HandOver(__state, originalGrid);

    private static Before Note(MyCubeGrid grid, bool withBlocks)
    {
        var subassemblies = Subassemblies.Of(grid).Count == 0 ? null : Subassemblies.WithBlocks(grid);
        if (subassemblies == null && !withBlocks)
            return null;

        return new Before { Subassemblies = subassemblies, Blocks = withBlocks ? grid.GetBlocks().ToList() : null };
    }

    /// <summary>The subassemblies with blocks that are now in another grid than <paramref name="stays"/> are copied there.</summary>
    private static void HandOver(Before before, MyCubeGrid stays)
    {
        if (before?.Subassemblies == null)
            return;

        var grids = before.Subassemblies.SelectMany(item => item.Blocks).Select(block => block.CubeGrid).Where(grid => grid != null && grid != stays).Distinct().ToList();
        foreach (var grid in grids)
            Subassemblies.Adopt(grid, before.Subassemblies);
    }
}
