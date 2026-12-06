using System.Collections.Generic;
using System.Linq;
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
    private static readonly Dictionary<MyCubeGrid, MyCubeGrid.MyTestDisconnectsReason> Deferred = new Dictionary<MyCubeGrid, MyCubeGrid.MyTestDisconnectsReason>();

    /// <summary>Holds splits back while true.</summary>
    public static bool Active { get; set; }

    /// <summary>The grids whose split check was held back, and are still there.</summary>
    public static List<MyCubeGrid> DeferredGrids()
    {
        var result = new List<MyCubeGrid>();
        lock (Lock)
        {
            foreach (var grid in Deferred.Keys.Where(grid => grid.MarkedForClose || grid.Closed).ToList())
                Deferred.Remove(grid);
            result.AddRange(Deferred.Keys);
        }

        return result;
    }

    /// <summary>Has the game run the held back checks, which splits the grids that are in pieces.</summary>
    public static void RunDeferred()
    {
        foreach (var grid in DeferredGrids())
        {
            // Scheduled as the game does, with the reason it was asked for (it decides how split pieces behave)
            MyCubeGrid.MyTestDisconnectsReason reason;
            lock (Lock)
                reason = Deferred[grid];
            grid.DetectDisconnectsAfterFrame();
            if (reason != MyCubeGrid.MyTestDisconnectsReason.NoReason)
                DisconnectsDirty(grid) = reason;
        }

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
        {
            if (!Deferred.TryGetValue(__instance, out var reason) || reason == MyCubeGrid.MyTestDisconnectsReason.NoReason)
                Deferred[__instance] = DisconnectsDirty(__instance);
        }

        // Ready for the next request, as after a check that ran
        DisconnectsDirty(__instance) = MyCubeGrid.MyTestDisconnectsReason.NoReason;
        return false;
    }
}
