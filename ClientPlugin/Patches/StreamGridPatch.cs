using ClientPlugin.Multiplayer;
using HarmonyLib;
using Sandbox.Game.Entities;
using Sandbox.Game.Replication;
using VRage.Network;

namespace ClientPlugin.Patches;

/// <summary>
/// Puts the number of a grid's last change into the grid while the game sends it to a player, so that player knows
/// which of the editor's changes it has already (<see cref="GridSync"/>).
/// </summary>
[HarmonyPatch(typeof(MyCubeGridReplicable), nameof(MyCubeGridReplicable.Serialize))]
public static class StreamGridPatch
{
    // ReSharper disable once UnusedMember.Local
    private static void Prefix(MyCubeGridReplicable __instance, out MyCubeGrid __state)
    {
        __state = SharedWorld.IsHost ? __instance.Instance as MyCubeGrid : null;
        if (__state != null)
            GridSync.BeforeStreaming(__state);
    }

    // ReSharper disable once UnusedMember.Local
    private static void Finalizer(MyCubeGrid __state)
    {
        if (__state != null)
            GridSync.AfterStreaming(__state);
    }
}
