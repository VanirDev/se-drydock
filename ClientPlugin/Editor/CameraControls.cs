using System;
using System.Diagnostics;
using ClientPlugin.UI;
using Sandbox.Game.Entities;
using VRage.Input;
using VRageMath;

namespace ClientPlugin.Editor;

/// <summary>How the mouse drives the camera, as in these programs: see <see cref="CameraControls.MouseHints"/>.</summary>
public enum CameraScheme
{
    Blender,
    Fusion360,
}

/// <summary>
/// The mouse button that orbits and pans in both <see cref="CameraScheme"/>s: the middle button, or one of the two
/// side buttons for mice whose middle button is hard to drag with.
/// </summary>
public enum CameraButton
{
    Middle,
    Mouse4,
    Mouse5,
}

/// <summary>
/// The keyboard and mouse controls of the <see cref="OrbitCamera"/>: orbiting and panning with the chosen
/// <see cref="CameraButton"/> (the way the chosen <see cref="CameraScheme"/> has it), zooming with the wheel, the
/// standard views on the numpad, and W, A, S, D, Space and C moving the pivot. The pivot moves in the plane square to
/// the orbit's up axis, and up and down along that axis; meanwhile a grid fixed to the grid being edited shows in that
/// plane, so how far it moved can be seen.
/// </summary>
public sealed class CameraControls
{
    // Seconds the grid takes to fade out after the pivot stops
    private const double GridFadeSeconds = 0.46;

    // A frame longer than this moves as if it were this long, so a stall doesn't throw the pivot far
    private const double MaxStepSeconds = 0.1;

    private const float ShiftSpeedFactor = 3f;

    private readonly OrbitCamera camera;
    private readonly Action frameTarget;
    private readonly Func<MyCubeGrid> focusGrid;
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private readonly CursorDrag mouse = new();

    private DragMode drag;

    // The button that started the drag, so the drag ends when that one is let go
    private MyMouseButtonsEnum dragButton;

    // When the keys last moved the pivot, and the clock at the last key update
    private double lastMoved = double.NegativeInfinity;
    private double lastUpdate;

    private enum DragMode
    {
        None,
        Orbit,
        Pan,
    }

    /// <param name="frameTarget">Frames the grid being edited (F).</param>
    /// <param name="focusGrid">The grid being edited, whose cells the motion grid follows.</param>
    public CameraControls(OrbitCamera camera, Action frameTarget, Func<MyCubeGrid> focusGrid)
    {
        this.camera = camera;
        this.frameTarget = frameTarget;
        this.focusGrid = focusGrid;
    }

    /// <summary>A drag with the camera button orbits or pans: the mouse belongs to the camera.</summary>
    public bool IsDragging => drag != DragMode.None;

    private double Now => clock.Elapsed.TotalSeconds;

    /// <summary>How visible the motion grid is: 1 while the pivot moves, fading to 0 after it stops.</summary>
    private float GridOpacity => (float)MathHelper.Clamp(1 - (Now - lastMoved) / GridFadeSeconds, 0, 1);

    /// <summary>
    /// Every <see cref="CameraButton"/> with the mouse button it stands for and its short name for tooltips, in the
    /// order the Settings menu shows them.
    /// </summary>
    public static readonly (CameraButton Choice, MyMouseButtonsEnum Button, string Name)[] Buttons =
    {
        (CameraButton.Middle, MyMouseButtonsEnum.Middle, "MMB"),
        (CameraButton.Mouse4, MyMouseButtonsEnum.XButton1, "Mouse 4"),
        (CameraButton.Mouse5, MyMouseButtonsEnum.XButton2, "Mouse 5"),
    };

    /// <summary>The <see cref="Buttons"/> entry of the button the settings choose.</summary>
    private static (CameraButton Choice, MyMouseButtonsEnum Button, string Name) ChosenButton
    {
        get
        {
            var choice = Config.Current.CameraButton;
            foreach (var entry in Buttons)
            {
                if (entry.Choice == choice)
                    return entry;
            }

            throw new InvalidOperationException($"{choice} is missing from {nameof(CameraControls)}.{nameof(Buttons)}");
        }
    }

    /// <summary>The mouse buttons of each camera move in the scheme, with the chosen button, for tooltips.</summary>
    public static (string Orbit, string Pan) MouseHints(CameraScheme scheme)
    {
        var drag = ChosenButton.Name + " drag";
        return scheme == CameraScheme.Fusion360 ? ("Shift + " + drag, drag) : (drag, "Shift + " + drag);
    }

    /// <summary>The scheme's camera moves in a sentence.</summary>
    public static string Describe(CameraScheme scheme)
    {
        var (orbit, pan) = MouseHints(scheme);
        return $"{orbit} orbits, {pan} pans, the wheel zooms";
    }

    // Shift swaps orbiting and panning, the scheme says which is which
    private static bool Orbits(CameraScheme scheme, bool shift) => scheme == CameraScheme.Fusion360 ? shift : !shift;

    #region Mouse

    /// <summary>A press of the camera button in the world starts orbiting or panning. True if it did.</summary>
    public bool TryBeginDrag(IMyInput input)
    {
        var button = ChosenButton.Button;
        if (!input.IsNewMousePressed(button))
            return false;

        dragButton = button;
        drag = Orbits(Config.Current.CameraScheme, input.IsAnyShiftKeyPressed()) ? DragMode.Orbit : DragMode.Pan;
        mouse.Begin(input);
        return true;
    }

    /// <summary>Follows the drag while its button is held, and ends it when it is let go.</summary>
    public void ContinueDrag(IMyInput input, float viewportHeight, float verticalFov)
    {
        if (!input.IsMousePressed(dragButton))
        {
            EndDrag();
            return;
        }

        var delta = mouse.Step(input);
        if (delta == Vector2.Zero)
            return;

        var config = Config.Current;
        if (drag == DragMode.Orbit)
            camera.Orbit(delta, config.OrbitSensitivity, config.InvertOrbitY);
        else
            camera.Pan(delta, viewportHeight, verticalFov, config.PanSensitivity);
    }

    /// <summary>Ends the drag, whatever ended it, and puts the cursor back where the drag started.</summary>
    public void EndDrag()
    {
        if (drag == DragMode.None)
            return;

        drag = DragMode.None;
        mouse.End(MyInput.Static);
    }

    /// <summary>The plain wheel zooms.</summary>
    public void Zoom(float notches)
    {
        if (notches != 0)
            camera.Zoom(notches, Config.Current.ZoomStep);
    }

    #endregion

    #region Keys

    /// <summary>F frames the grid, the numpad picks a standard view, W, A, S, D, Space and C move the pivot.</summary>
    public void HandleKeys(IMyInput input)
    {
        var now = Now;
        var step = Math.Min(now - lastUpdate, MaxStepSeconds);
        lastUpdate = now;

        if (input.IsAnyCtrlKeyPressed() || input.IsAnyAltKeyPressed())
        {
            if (input.IsAnyCtrlKeyPressed())
                HandleViewKeys(input, opposite: true);
            return;
        }

        if (input.IsNewKeyPressed(MyKeys.F))
        {
            frameTarget();
            return;
        }

        HandleViewKeys(input, opposite: false);
        Move(input, step);
    }

    private void HandleViewKeys(IMyInput input, bool opposite)
    {
        if (input.IsNewKeyPressed(MyKeys.NumPad1))
            camera.SetView(opposite ? ViewPreset.Back : ViewPreset.Front);
        else if (input.IsNewKeyPressed(MyKeys.NumPad3))
            camera.SetView(opposite ? ViewPreset.Left : ViewPreset.Right);
        else if (input.IsNewKeyPressed(MyKeys.NumPad7))
            camera.SetView(opposite ? ViewPreset.Bottom : ViewPreset.Top);
        else if (input.IsNewKeyPressed(MyKeys.NumPad5))
            camera.SetView(ViewPreset.Isometric);
    }

    /// <summary>
    /// W and S move the pivot towards and away from where the camera looks, A and D to the sides, all in the plane
    /// square to the orbit's up axis; Space and C move it up and down. Shift moves faster.
    /// </summary>
    private void Move(IMyInput input, double seconds)
    {
        var forward = Axis(input, MyKeys.W, MyKeys.S);
        var right = Axis(input, MyKeys.D, MyKeys.A);
        var up = Axis(input, MyKeys.Space, MyKeys.C);
        if (forward == 0 && right == 0 && up == 0)
            return;

        // The camera's right stays level in the orbit frame at any pitch, so ahead in the plane is square to it
        var upAxis = camera.Frame.Up;
        var ahead = Vector3D.Normalize(Vector3D.Cross(upAxis, camera.Right));
        var direction = ahead * forward + camera.Right * right + upAxis * up;
        if (direction.LengthSquared() < 1e-6)
            return;

        var speed = Config.Current.MoveSpeed * Math.Max(camera.Distance, 2.0) * (input.IsAnyShiftKeyPressed() ? ShiftSpeedFactor : 1f);
        camera.Pivot += Vector3D.Normalize(direction) * speed * seconds;
        lastMoved = Now;
    }

    private static int Axis(IMyInput input, MyKeys positive, MyKeys negative) =>
        (input.IsKeyPress(positive) ? 1 : 0) - (input.IsKeyPress(negative) ? 1 : 0);

    #endregion

    #region Drawing

    /// <summary>The motion grid, under everything else the editor draws in the world.</summary>
    public void DrawWorld(ScreenLines lines)
    {
        var opacity = GridOpacity;
        if (opacity > 0)
            MotionGrid.Draw(lines, camera, focusGrid(), opacity);
    }

    /// <summary>The pivot's axes while the camera is dragged or moved.</summary>
    public void DrawPivot(Ui ui)
    {
        if (IsDragging || GridOpacity > 0)
            Overlay.DrawPivot(ui, camera);
    }

    #endregion
}
