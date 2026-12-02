using ClientPlugin.Editor;
using HarmonyLib;
using Sandbox.Game.World;
using VRage;
using VRage.Game;
using VRageMath;

namespace ClientPlugin.Patches;

/// <summary>
/// A save taken while the editor is open would store the editor's spectator camera as the player's
/// camera, so the world would load in spectator or third person. Store the camera from before the
/// editor opened instead.
/// </summary>
[HarmonyPatch(typeof(MySession), nameof(MySession.GetCheckpoint))]
public static class SaveCameraPatch
{
    // ReSharper disable once UnusedMember.Local
    private static void Postfix(MyObjectBuilder_Checkpoint __result)
    {
        var before = ShipyardController.CameraBeforeEditor;
        if (__result == null || !before.HasValue)
            return;

        var (mode, spectatorView) = before.Value;
        __result.CameraController = mode;

        var spectatorWorld = MatrixD.Invert(spectatorView);
        __result.SpectatorPosition = new MyPositionAndOrientation(ref spectatorWorld);

        if (mode == MyCameraControllerEnum.Entity && MySession.Static?.ControlledEntity?.Entity is { } controlled)
            __result.CameraEntity = controlled.EntityId;
    }
}
