using ClientPlugin.Editor;
using HarmonyLib;
using Sandbox.Game.Gui;

namespace ClientPlugin.Patches;

/// <summary>
/// While the editor screen has focus, the screen manager calls <c>InputLost</c> on the gameplay screen
/// on every input pass, which clears the block builder's gizmo (<c>MyCubeBuilder.InputLost</c>). That
/// wipes the start of a Ctrl + drag line and the block targeted for removal between frames.
/// The editor forwards input to the builder itself, so the builder has not lost its input.
/// </summary>
[HarmonyPatch(typeof(MyGuiScreenGamePlay), nameof(MyGuiScreenGamePlay.InputLost))]
public static class KeepBuilderStatePatch
{
    // ReSharper disable once UnusedMember.Local
    private static bool Prefix()
    {
        return !ShipyardController.IsOpen;
    }
}
