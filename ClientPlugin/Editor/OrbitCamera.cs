using System;
using VRage;
using VRageMath;

namespace ClientPlugin.Editor;

public enum ViewPreset
{
    Front,
    Back,
    Right,
    Left,
    Top,
    Bottom,
    Isometric,
}

/// <summary>
/// CAD-style orbit camera state: a pivot, a distance and yaw/pitch angles measured in a reference
/// frame (normally the target grid's orientation, so the standard views line up with the ship).
/// It drives the game's spectator camera every frame.
/// </summary>
public sealed class OrbitCamera
{
    private const double MinDistance = 0.5;
    private const double MaxDistance = 50000;
    private const double MaxPitch = Math.PI / 2;

    // Isometric elevation: atan(1 / sqrt(2))
    private const double IsoPitch = 0.6154797086703874;

    public Vector3D Pivot;
    public double Distance = 50;

    /// <summary>Yaw around the frame's Up axis. 0 = camera behind the ship (+Z, looking forward).</summary>
    public double Yaw;

    /// <summary>Elevation above the frame's horizontal plane, -90 to +90 degrees.</summary>
    public double Pitch;

    /// <summary>Reference orientation, the translation is ignored.</summary>
    public MatrixD Frame = MatrixD.Identity;

    /// <summary>Unit vector from the pivot towards the camera, in world space.</summary>
    public Vector3D Offset => Vector3D.TransformNormal(LocalOffset(), Frame);

    public Vector3D Position => Pivot + Offset * Distance;

    public Vector3D Forward => -Offset;

    /// <summary>Camera right vector, stays horizontal in the reference frame, valid at any pitch.</summary>
    public Vector3D Right => Vector3D.TransformNormal(new Vector3D(Math.Cos(Yaw), 0, -Math.Sin(Yaw)), Frame);

    public Vector3D Up => Vector3D.Cross(Right, Forward);

    public void SetFrame(MatrixD frame)
    {
        Frame = frame.GetOrientation();
    }

    /// <summary>Points the camera from where it is now, so entering the editor does not jump the view.</summary>
    public void LookFrom(Vector3D cameraPosition)
    {
        var delta = cameraPosition - Pivot;
        var length = delta.Length();
        if (length < 1e-6)
            return;

        var local = Vector3D.TransformNormal(delta / length, MatrixD.Transpose(Frame));
        Pitch = Math.Asin(MathHelper.Clamp(local.Y, -1, 1));
        Yaw = Math.Atan2(local.X, local.Z);
        Distance = MathHelper.Clamp(length, MinDistance, MaxDistance);
    }

    /// <summary>Drag in pixels. Dragging right turns the model right, dragging down tilts its top towards you.</summary>
    public void Orbit(Vector2 dragPixels, float sensitivity, bool invertY)
    {
        const double radiansPerPixel = 0.005;
        Yaw -= dragPixels.X * radiansPerPixel * sensitivity;
        Pitch += (invertY ? -dragPixels.Y : dragPixels.Y) * radiansPerPixel * sensitivity;
        Pitch = MathHelper.Clamp(Pitch, -MaxPitch, MaxPitch);
        Yaw = MathHelper.WrapAngle((float)Yaw);
    }

    /// <summary>Moves the pivot so the point under the cursor follows the mouse.</summary>
    public void Pan(Vector2 dragPixels, float viewportHeight, float verticalFov, float sensitivity)
    {
        if (viewportHeight <= 0)
            return;

        var worldPerPixel = 2.0 * Distance * Math.Tan(verticalFov / 2.0) / viewportHeight * sensitivity;
        Pivot += (-Right * dragPixels.X + Up * dragPixels.Y) * worldPerPixel;
    }

    /// <summary>Positive steps zoom in.</summary>
    public void Zoom(float steps, float stepFraction)
    {
        Distance *= Math.Pow(1.0 - stepFraction, steps);
        Distance = MathHelper.Clamp(Distance, MinDistance, MaxDistance);
    }

    /// <summary>Centres the pivot on the box and backs off until the whole box fits the view.</summary>
    public void FrameBox(BoundingBoxD box, float verticalFov)
    {
        Pivot = box.Center;
        var radius = Math.Max(box.HalfExtents.Length(), 1.0);
        Distance = MathHelper.Clamp(radius / Math.Sin(verticalFov / 2.0) * 1.1, MinDistance, MaxDistance);
    }

    public void SetView(ViewPreset view)
    {
        (Yaw, Pitch) = view switch
        {
            ViewPreset.Front => (Math.PI, 0.0),
            ViewPreset.Back => (0.0, 0.0),
            ViewPreset.Right => (Math.PI / 2, 0.0),
            ViewPreset.Left => (-Math.PI / 2, 0.0),
            // Yaw 0 keeps the bow at the top of the screen when looking straight down or up
            ViewPreset.Top => (0.0, MaxPitch),
            ViewPreset.Bottom => (0.0, -MaxPitch),
            ViewPreset.Isometric => (Math.PI * 0.75, IsoPitch),
            _ => (Yaw, Pitch),
        };
    }

    /// <summary>Writes the camera into the game's spectator, call it every frame while the editor is open.</summary>
    public void Apply(MySpectator spectator)
    {
        if (spectator == null)
            return;

        spectator.Position = Position;
        spectator.SetTarget(Pivot, Up);
    }

    private Vector3D LocalOffset()
    {
        var cosPitch = Math.Cos(Pitch);
        return new Vector3D(cosPitch * Math.Sin(Yaw), Math.Sin(Pitch), cosPitch * Math.Cos(Yaw));
    }
}
