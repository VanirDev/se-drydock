using System;
using Sandbox;
using VRage.Game.Utils;
using VRageMath;

namespace ClientPlugin.Editor;

public enum CameraProjection
{
    Perspective,
    Orthographic,
}

/// <summary>
/// The editor camera's projection. The game's renderer only draws in perspective: its lighting finds each pixel's
/// position along a ray from the camera. So orthographic is a long lens instead. The camera backs off along its
/// view and narrows its field of view to match, so the pivot's surroundings fill the screen as they did and lines
/// that run away from the camera stay all but parallel. The shadow cascades move out by the same distance
/// (<see cref="Patches.ProjectionShadowsPatch"/>), so shadows stay as sharp as in perspective.
/// </summary>
public static class ProjectionView
{
    // How many times the orbit distance the camera sits back: things 1/40 of the distance nearer look 2.5% larger
    private const double Telephoto = 40;

    // Of the game's view distance, so the ship is drawn however far out the camera is zoomed
    private const double FarPlaneShare = 0.4;

    private static volatile float extraDistance;

    /// <summary>How far behind the orbit distance the camera sits; 0 in perspective. Read on the render thread.</summary>
    public static float ExtraDistance => extraDistance;

    /// <summary>The player's field of view, which perspective uses and orthographic matches at the pivot.</summary>
    public static float BaseFov => MySandboxGame.Config?.FieldOfView ?? MathHelper.ToRadians(70);

    /// <summary>Sets the camera back and its field of view for the chosen projection, every frame.</summary>
    public static void Update(OrbitCamera orbit, MyCamera camera)
    {
        var extra = 0.0;
        if (Config.Current.Projection == CameraProjection.Orthographic && camera != null)
            extra = Math.Max(0, Math.Min((Telephoto - 1) * orbit.Distance, camera.FarPlaneDistance * FarPlaneShare - orbit.Distance));

        orbit.ExtraDistance = extra;
        extraDistance = (float)extra;
        if (camera == null)
            return;

        var fov = BaseFov;
        camera.FieldOfView = extra > 0
            ? (float)(2 * Math.Atan(Math.Tan(fov / 2.0) * orbit.Distance / (orbit.Distance + extra)))
            : fov;
    }

    /// <summary>Back to the player's own camera, when the editor closes.</summary>
    public static void Reset(OrbitCamera orbit, MyCamera camera)
    {
        orbit.ExtraDistance = 0;
        extraDistance = 0;
        if (camera != null)
            camera.FieldOfView = BaseFov;
    }
}
