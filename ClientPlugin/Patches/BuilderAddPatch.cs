using System.Collections.Generic;
using System.Reflection;
using ClientPlugin.Editor;
using HarmonyLib;
using Sandbox.Game.Entities;
using VRage.Utils;
using VRageMath;

namespace ClientPlugin.Patches;

/// <summary>
/// Marks the blocks the block builder places, for <see cref="BuilderEdits"/> to copy. The builder places blocks only
/// through the two MyCubeGrid.BuildBlocks overloads (a block, a line or plane of them, and the first block of a
/// construction). Offline the build request runs within the call, so the blocks it adds are added while the flag is
/// set; blocks added any other way, such as a welded projection, a script or a mod, are not.
/// </summary>
[HarmonyPatch]
public static class BuilderAddPatch
{
    // ReSharper disable once UnusedMember.Local
    private static IEnumerable<MethodBase> TargetMethods()
    {
        yield return AccessTools.Method(typeof(MyCubeGrid), nameof(MyCubeGrid.BuildBlocks),
            new[] { typeof(MyCubeGrid.MyBlockBuildArea).MakeByRefType(), typeof(long), typeof(long) });
        yield return AccessTools.Method(typeof(MyCubeGrid), nameof(MyCubeGrid.BuildBlocks),
            new[] { typeof(Vector3), typeof(MyStringHash), typeof(HashSet<MyCubeGrid.MyBlockLocation>), typeof(long), typeof(long) });
    }

    // ReSharper disable once UnusedMember.Local
    private static void Prefix() => BuilderEdits.AddingByBuilder = true;

    // ReSharper disable once UnusedMember.Local
    private static void Finalizer() => BuilderEdits.AddingByBuilder = false;
}
