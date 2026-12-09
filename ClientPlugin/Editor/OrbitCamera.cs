using System;
using VRage;
using VRageMath;

namespace ClientPlugin.Editor;

/// <summary>The grid direction the orbit camera treats as up.</summary>
public enum CameraUp
{
    Up,
    Down,
    Forward,
    Backward,
    Left,
    Right,
}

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

    /// <summary>Reference orientation: the grid's, turned so <see cref="UpAxis"/> is up. The translation is ignored.</summary>
    public MatrixD Frame = MatrixD.Identity;

    /// <summary>The grid's orientation, the views are relative to it.</summary>
    public MatrixD GridFrame { get; private set; } = MatrixD.Identity;

    public CameraUp UpAxis { get; private set; } = CameraUp.Up;

    /// <summary>Unit vector from the pivot towards the camera, in world space.</summary>
    public Vector3D Offset => Vector3D.TransformNormal(LocalOffset(), Frame);

    public Vector3D Position => Pivot + Offset * Distance;

    /// <summary>How much farther back than <see cref="Distance"/> the game's camera sits, for the orthographic projection.</summary>
    public double ExtraDistance;

    /// <summary>Where the game's camera is: <see cref="Position"/>, or farther back along the view for orthographic.</summary>
    public Vector3D ViewPosition => Pivot + Offset * (Distance + ExtraDistance);

    public Vector3D Forward => -Offset;

    /// <summary>Camera right vector, stays horizontal in the reference frame, valid at any pitch.</summary>
    public Vector3D Right => Vector3D.TransformNormal(new Vector3D(Math.Cos(Yaw), 0, -Math.Sin(Yaw)), Frame);

    public Vector3D Up => Vector3D.Cross(Right, Forward);

    public void SetFrame(MatrixD gridFrame)
    {
        GridFrame = gridFrame.GetOrientation();
        Frame = UpRotation(UpAxis) * GridFrame;
    }

    /// <summary>Makes another grid direction the up axis, keeping the camera where it is.</summary>
    public void SetUp(CameraUp up)
    {
        if (up == UpAxis)
            return;

        var position = Position;
        UpAxis = up;
        Frame = UpRotation(up) * GridFrame;
        LookFrom(position);
    }

    /// <summary>The orbit frame in grid space: its up is the chosen grid direction, "behind" is a sensible neighbour.</summary>
    private static MatrixD UpRotation(CameraUp up)
    {
        var (upVector, back) = up switch
        {
            CameraUp.Down => (Vector3D.Down, Vector3D.Backward),
            CameraUp.Forward => (Vector3D.Forward, Vector3D.Up),
            CameraUp.Backward => (Vector3D.Backward, Vector3D.Up),
            CameraUp.Left => (Vector3D.Left, Vector3D.Backward),
            CameraUp.Right => (Vector3D.Right, Vector3D.Backward),
            _ => (Vector3D.Up, Vector3D.Backward),
        };

        return MatrixD.CreateWorld(Vector3D.Zero, -back, upVector);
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

    /// <summary>Looks at the grid from one of its sides. The sides are the grid's, whichever direction is up.</summary>
    public void SetView(ViewPreset view)
    {
        // Direction from the pivot to the camera, in grid space
        var gridOffset = view switch
        {
            ViewPreset.Front => Vector3D.Forward,
            ViewPreset.Back => Vector3D.Backward,
            ViewPreset.Right => Vector3D.Right,
            ViewPreset.Left => Vector3D.Left,
            ViewPreset.Top => Vector3D.Up,
            ViewPreset.Bottom => Vector3D.Down,
            ViewPreset.Isometric => new Vector3D(Math.Sin(Math.PI * 0.75) * Math.Cos(IsoPitch), Math.Sin(IsoPitch), Math.Cos(Math.PI * 0.75) * Math.Cos(IsoPitch)),
            _ => Offset,
        };

        var world = Vector3D.TransformNormal(gridOffset, GridFrame);
        var local = Vector3D.TransformNormal(world, MatrixD.Transpose(Frame));
        Pitch = Math.Asin(MathHelper.Clamp(local.Y, -1, 1));

        // Looking straight along the up axis, yaw 0 keeps the frame's forward at the top of the screen
        Yaw = Math.Abs(local.Y) > 0.999 ? 0.0 : Math.Atan2(local.X, local.Z);
    }

    /// <summary>Writes the camera into the game's spectator, call it every frame while the editor is open.</summary>
    public void Apply(MySpectator spectator)
    {
        if (spectator == null)
            return;

        ProjectionView.Update(this, Sandbox.Game.World.MySector.MainCamera);
        spectator.Position = ViewPosition;
        spectator.SetTarget(Pivot, Up);
    }

    private Vector3D LocalOffset()
    {
        var cosPitch = Math.Cos(Pitch);
        return new Vector3D(cosPitch * Math.Sin(Yaw), Math.Sin(Pitch), cosPitch * Math.Cos(Yaw));
    }
}
