using System.Collections.Generic;
using ClientPlugin.Editor.ShipCores;
using HarmonyLib;
using Sandbox.Game.Entities;
using VRage.Utils;
using VRageMath;

namespace ClientPlugin.Patches;

/// <summary>
/// The block builder places blocks only through the two MyCubeGrid.BuildBlocks overloads. While the editor is open
/// on a world with the Ship Core Framework, the blocks the mod would refuse are left out here (<see cref="CoreGate"/>).
/// </summary>
public static class CoreLimitsPatch
{
    [HarmonyPatch(typeof(MyCubeGrid), nameof(MyCubeGrid.BuildBlocks),
        new[] { typeof(Vector3), typeof(MyStringHash), typeof(HashSet<MyCubeGrid.MyBlockLocation>), typeof(long), typeof(long) })]
    public static class Locations
    {
        // ReSharper disable once UnusedMember.Local
        private static bool Prefix(MyCubeGrid __instance, HashSet<MyCubeGrid.MyBlockLocation> locations) => CoreGate.AllowLocations(__instance, locations);
    }

    [HarmonyPatch(typeof(MyCubeGrid), nameof(MyCubeGrid.BuildBlocks),
        new[] { typeof(MyCubeGrid.MyBlockBuildArea), typeof(long), typeof(long) }, new[] { ArgumentType.Ref, ArgumentType.Normal, ArgumentType.Normal })]
    public static class Area
    {
        // ReSharper disable once UnusedMember.Local
        private static bool Prefix(MyCubeGrid __instance, ref MyCubeGrid.MyBlockBuildArea area) => CoreGate.AllowArea(__instance, area);
    }
}
