using System;
using HarmonyLib;
using Sandbox.Engine.Multiplayer;
using Sandbox.Game;
using Sandbox.Game.Gui;
using Sandbox.Game.Multiplayer;
using Sandbox.Game.World;
using VRage.Game;
using VRage.Network;

namespace ClientPlugin.Editor.ShipCores;

/// <summary>
/// The admin setting Ignore PCU limits, as the game's admin menu sets it. The Ship Core Framework doesn't apply its
/// limits to an admin with it on.
/// </summary>
public static class IgnorePcu
{
    // The admin menu's own request to the server, which keeps it with the other admin settings of the player
    private static readonly Action<AdminSettingsEnum> SendToServer = (Action<AdminSettingsEnum>)Delegate.CreateDelegate(typeof(Action<AdminSettingsEnum>),
        AccessTools.Method(typeof(MyGuiScreenAdminMenu), "AdminSettingsChanged", new[] { typeof(AdminSettingsEnum) }));

    // The same getter every time: the replication layer remembers the event of each
    private static readonly Func<IMyEventOwner, Action<AdminSettingsEnum>> ServerEvent = _ => SendToServer;

    /// <summary>The player is an admin, who can have the setting.</summary>
    public static bool Shown
    {
        get
        {
            var session = MySession.Static;
            return session != null && MyPlatformGameSettings.IsIgnorePcuAllowed && session.IsUserAdmin(Sync.MyId);
        }
    }

    /// <summary>Like the admin menu, offline worlds allow it in experimental mode only.</summary>
    public static bool Allowed
    {
        get
        {
            var session = MySession.Static;
            return session != null && (session.IsRunningExperimental || session.OnlineMode != MyOnlineModeEnum.OFFLINE);
        }
    }

    public static bool On => MySession.Static != null && (MySession.Static.AdminSettings & AdminSettingsEnum.IgnorePcu) != 0;

    public static void Set(bool on)
    {
        var session = MySession.Static;
        if (session == null || on == On || !Shown || !Allowed)
            return;

        session.AdminSettings = on ? session.AdminSettings | AdminSettingsEnum.IgnorePcu : session.AdminSettings & ~AdminSettingsEnum.IgnorePcu;
        MyMultiplayer.RaiseStaticEvent(ServerEvent, session.AdminSettings);
    }
}
