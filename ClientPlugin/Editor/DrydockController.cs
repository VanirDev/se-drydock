using ClientPlugin.Multiplayer;
using Sandbox.Game.Gui;
using Sandbox.Game.World;
using Sandbox.Graphics.GUI;
using Sandbox.ModAPI;
using VRage.Game;
using VRage.Input;
using VRageMath;

namespace ClientPlugin.Editor;

/// <summary>
/// Watches for the editor hotkey and opens the editor when the session allows it.
/// </summary>
public static class DrydockController
{
    private static DrydockScreen screen;

    public static bool IsOpen => screen?.IsOpen == true;

    /// <summary>Set by the editor while the camera is dragged, read by the builder draw patch.</summary>
    public static bool HideBuilderGhost { get; set; }

    /// <summary>
    /// Where the editor wants the block builder's rotation cube, in screen pixels, or null for where the game puts it.
    /// Read by the rotation hints patch.
    /// </summary>
    public static RectangleF? RotationCubeArea { get; set; }

    /// <summary>
    /// The camera mode and spectator view matrix from before the editor opened, while it is open.
    /// Saves store this instead of the editor's camera.
    /// </summary>
    public static (MyCameraControllerEnum Mode, MatrixD SpectatorView)? CameraBeforeEditor { get; set; }

    public static void Update()
    {
        var input = MyInput.Static;
        if (input == null || MySession.Static == null || !MySession.Static.Ready)
            return;

        if (!Config.Current.ToggleEditor.HasPressed(input))
            return;

        // Toggle here in both directions: if the screen closed itself on the hotkey,
        // this method could see the same key press and reopen it in the same frame.
        if (IsOpen)
        {
            screen.RequestClose();
            return;
        }

        // Only from plain gameplay, not from chat, the terminal or menus
        if (MyScreenManager.GetScreenWithFocus() is not MyGuiScreenGamePlay)
            return;

        if (!CanOpen(out var reason))
        {
            MyAPIGateway.Utilities.ShowNotification(reason, 3000, MyFontEnum.Red);
            return;
        }

        screen = new DrydockScreen();
        screen.Open();
    }

    /// <summary>Closes the editor without asking, because it may no longer be open in this world, and says why.</summary>
    public static void CloseNow(string text)
    {
        screen?.Close();
        MyAPIGateway.Utilities.ShowNotification(text, 5000, MyFontEnum.Red);
    }

    /// <summary>Lets go of the editor once it has closed, so it doesn't keep the world it was opened in.</summary>
    public static void Forget(DrydockScreen closed)
    {
        if (screen == closed)
            screen = null;
    }

    private static bool CanOpen(out string reason)
    {
        if (!SharedWorld.CanEdit(opening: true, out reason))
            return false;

        if (!MySession.Static.CreativeMode)
        {
            reason = "Drydock works only in creative worlds";
            return false;
        }

        reason = null;
        return true;
    }
}
