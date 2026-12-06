using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using Sandbox.Game.Entities;
using Sandbox.Game.World;
using VRage.Library.Utils;

namespace ClientPlugin.Patches;

/// <summary>
/// While the editor is open, grids don't fall apart: when blocks are removed or moved the game checks the grid for
/// pieces that are no longer connected and splits them off into grids of their own (and removes pieces that have
/// nothing that can stand alone). That check is held back and remembered here, and run when the editor closes
/// (<see cref="Editor.HeldSplits"/>). It is held back for every grid in the world, not just the edited one: anything
/// that changes a grid while the editor is open is an edit, and the dialog on leaving lists every grid it affects.
/// </summary>
[HarmonyPatch(typeof(MyCubeGrid), "DetectDisconnects")]
public static class DeferSplitsPatch
{
    private static readonly AccessTools.FieldRef<MyCubeGrid, MyCubeGrid.MyTestDisconnectsReason> DisconnectsDirty =
        AccessTools.FieldRefAccess<MyCubeGrid, MyCubeGrid.MyTestDisconnectsReason>("m_disconnectsDirty");

    // The check is scheduled to run in parallel, so it may come from a worker thread
    private static readonly object Lock = new object();
    private static readonly Dictionary<MyCubeGrid, MyCubeGrid.MyTestDisconnectsReason> Deferred = new Dictionary<MyCubeGrid, MyCubeGrid.MyTestDisconnectsReason>();

    // Read by the split checks, which run as parallel jobs
    private static volatile bool active;

    /// <summary>Holds splits back while true.</summary>
    public static bool Active
    {
        get => active;
        set => active = value;
    }

    /// <summary>Some split checks are held back.</summary>
    public static bool AnyHeld
    {
        get
        {
            lock (Lock)
                return Deferred.Count > 0;
        }
    }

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
            // In this order: DetectDisconnectsAfterFrame only schedules the check while the grid's reason is NoReason,
            // and sets its own reason (BlockRemoved), which is then replaced by the one the check was asked with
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

/// <summary>
/// No autosave while split checks are held back: the save would keep a grid that is in pieces as one grid, and
/// loading a world doesn't check for pieces, so they would split later outside the editor without asking. The
/// autosave timer is held at "just saved" until the editor has closed and let the grids split.
/// </summary>
[HarmonyPatch(typeof(MySession), nameof(MySession.Update))]
public static class HoldAutosavePatch
{
    private static readonly AccessTools.FieldRef<MySession, MyTimeSpan> TimeOfSave =
        AccessTools.FieldRefAccess<MySession, MyTimeSpan>("m_timeOfSave");

    // ReSharper disable once UnusedMember.Local
    private static void Prefix(MySession __instance, MyTimeSpan updateTime)
    {
        if (DeferSplitsPatch.AnyHeld)
            TimeOfSave(__instance) = updateTime;
    }
}
