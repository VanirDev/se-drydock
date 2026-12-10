using Sandbox.Engine.Platform.VideoMode;
using Sandbox.Game.World;
using VRage.Game.Utils;
using VRageMath;

namespace ClientPlugin.Editor;

/// <summary>
/// The editor's field of view. Until the player moves the View menu's slider it follows the game's Field of view
/// option, afterwards it keeps its own (<see cref="Config.FieldOfView"/>). It is only ever put on the camera, never
/// into the game's settings: the camera's own value comes back when the editor closes.
/// </summary>
public static class CameraFov
{
    /// <summary>Narrowest vertical angle the slider goes to, in degrees. The game's option stops at 40.</summary>
    public const float MinDegrees = 20f;

    // The camera's angle and the game's option from before the editor opened
    private static float cameraBefore;
    private static float settingBefore;

    /// <summary>The editor is open and puts its angle on the camera (<see cref="Patches.CameraFovPatch"/>).</summary>
    public static bool Active { get; private set; }

    /// <summary>True while the angle follows the game's option, before the slider was moved.</summary>
    public static bool FollowsGame => Config.Current.FieldOfView <= 0f;

    /// <summary>Widest vertical angle in degrees, the game's limit for the screen's shape.</summary>
    public static float MaxDegrees
    {
        get
        {
            MyVideoSettingsManager.GetFovBounds(out _, out var max);
            return MathHelper.ToDegrees(max);
        }
    }

    /// <summary>The game's Field of view option, in degrees.</summary>
    public static float GameDegrees => MathHelper.ToDegrees(GameSetting);

    /// <summary>The vertical angle the editor uses, in degrees.</summary>
    public static float Degrees => FollowsGame ? GameDegrees : MathHelper.Clamp(Config.Current.FieldOfView, MinDegrees, MaxDegrees);

    /// <summary>The vertical angle the editor uses, in radians, as the camera keeps it.</summary>
    public static float Radians => MathHelper.ToRadians(Degrees);

    // The game's option in radians, as the camera keeps it
    private static float GameSetting => MyVideoSettingsManager.CurrentGraphicsSettings.FieldOfView;

    /// <summary>Remembers the camera's angle and puts the editor's on it, so the editor's first framing already uses it.</summary>
    public static void Begin()
    {
        var camera = MySector.MainCamera;
        if (camera == null)
            return;

        cameraBefore = camera.FieldOfView;
        settingBefore = GameSetting;
        Active = true;
        Apply(camera);
    }

    public static void Apply(MyCamera camera) => camera.FieldOfView = Radians;

    /// <summary>
    /// Gives the camera its angle back: the one it had (a camera block's zoom, another plugin's angle), or the game's
    /// option when the player changed it while the editor was open.
    /// </summary>
    public static void End()
    {
        if (!Active)
            return;

        Active = false;
        var camera = MySector.MainCamera;
        if (camera != null)
            camera.FieldOfView = GameSetting != settingBefore ? GameSetting : cameraBefore;
    }
}
