using System.Collections.Generic;
using ClientPlugin.Editor;
using HarmonyLib;
using Sandbox.Game.Entities;

namespace ClientPlugin.Patches;

/// <summary>
/// While the editor is open, grids don't fall apart: when blocks are removed or moved the game checks the grid for
/// pieces that are no longer connected and splits them off into grids of their own (and removes pieces that have
/// nothing that can stand alone). That check is held back and remembered here, and run when the editor closes.
/// </summary>
[HarmonyPatch(typeof(MyCubeGrid), "DetectDisconnects")]
public static class DeferSplitsPatch
{
    private static readonly AccessTools.FieldRef<MyCubeGrid, MyCubeGrid.MyTestDisconnectsReason> DisconnectsDirty =
        AccessTools.FieldRefAccess<MyCubeGrid, MyCubeGrid.MyTestDisconnectsReason>("m_disconnectsDirty");

    // The check is scheduled to run in parallel, so it may come from a worker thread
    private static readonly object Lock = new object();
    private static readonly HashSet<MyCubeGrid> Deferred = new HashSet<MyCubeGrid>();

    /// <summary>Holds splits back while true.</summary>
    public static bool Active { get; set; }

    /// <summary>The grids whose split check was held back, and are still there.</summary>
    public static List<MyCubeGrid> DeferredGrids()
    {
        var result = new List<MyCubeGrid>();
        lock (Lock)
        {
            Deferred.RemoveWhere(grid => grid.MarkedForClose || grid.Closed);
            result.AddRange(Deferred);
        }

        return result;
    }

    /// <summary>Has the game run the held back checks, which splits the grids that are in pieces.</summary>
    public static void RunDeferred()
    {
        foreach (var grid in DeferredGrids())
            grid.DetectDisconnectsAfterFrame();

        lock (Lock)
            Deferred.Clear();
    }

    /// <summary>Forgets the held back checks, when the world unloads.</summary>
    public static void Forget()
    {
        lock (Lock)
            Deferred.Clear();
    }

    // ReSharper disable once UnusedMember.Local
    private static bool Prefix(MyCubeGrid __instance)
    {
        if (!Active)
            return true;

        lock (Lock)
            Deferred.Add(__instance);

        // Ready for the next request, as after a check that ran
        DisconnectsDirty(__instance) = MyCubeGrid.MyTestDisconnectsReason.NoReason;
        return false;
    }
}
