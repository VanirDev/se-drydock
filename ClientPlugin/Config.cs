using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using ClientPlugin.Editor;
using ClientPlugin.Settings;
using ClientPlugin.Settings.Elements;
using ClientPlugin.Settings.Tools;
using VRage.Input;
using VRageMath;

namespace ClientPlugin;

public class Config : INotifyPropertyChanged
{
    #region Options

    private Binding toggleEditor = new Binding(MyKeys.Y, ctrl: true, shift: true);
    private float orbitSensitivity = 1f;
    private float panSensitivity = 1f;
    private float zoomStep = 0.15f;
    private bool invertOrbitY;
    private CameraUp cameraUp = CameraUp.Up;
    private SceneBackground background = SceneBackground.World;
    private bool customLight;
    private float lightAzimuth = 35f;
    private float lightElevation = 40f;
    private bool lightFollowsCamera = true;
    private float sunIntensity = 1f;
    private float ambientIntensity = 1f;
    private float paintRadius;
    private bool paintSurfaceOnly = true;
    private bool selectionTint = true;
    private bool showSidePanel = true;
    private bool showGridsPanel = true;
    private TopBarPosition topBarPosition = TopBarPosition.Top;
    private CameraScheme cameraScheme = CameraScheme.Blender;
    private CameraButton cameraButton = CameraButton.Middle;
    private float moveSpeed = 1f;
    private float uiScale = 1f;
    private float paletteWidth = 1f;
    private float fieldOfView;
    private GridOverlay gridOverlay;
    private NonFunctionalBlocks nonFunctionalBlocks;
    private string changelogSeenVersion = "";

    #endregion

    #region User interface

    public readonly string Title = "Drydock";

    [Separator("Editor")]
    [Keybind(description: "Opens and closes the Drydock editor. Right click to unbind.")]
    public Binding ToggleEditor
    {
        get => toggleEditor;
        set => SetField(ref toggleEditor, value);
    }

    [Checkbox(description: "Show the block palette, or the paint panel while painting, at the left of the editor (G shows and hides it)")]
    public bool ShowSidePanel
    {
        get => showSidePanel;
        set => SetField(ref showSidePanel, value);
    }

    [Checkbox(description: "Show the grids panel at the top right of the editor (Shift + G shows and hides it)")]
    public bool ShowGridsPanel
    {
        get => showGridsPanel;
        set => SetField(ref showGridsPanel, value);
    }

    [Dropdown(description: "Where the editor's tool bar goes: centred at the top of the screen, or down the left, next to the side panel")]
    public TopBarPosition TopBarPosition
    {
        get => topBarPosition;
        set => SetField(ref topBarPosition, value);
    }

    public const float UiScaleMin = 0.5f;
    public const float UiScaleMax = 1.5f;
    public const string UiScaleDescription = "Size of the editor's panels, buttons and text, on top of the screen's resolution (100% is the size at 1080p scaled to the screen)";

    [Slider(UiScaleMin, UiScaleMax, 0.05f, SliderAttribute.SliderType.Float, label: "UI scale", description: UiScaleDescription)]
    public float UiScale
    {
        get => uiScale;
        set => SetField(ref uiScale, MathHelper.Clamp(value, UiScaleMin, UiScaleMax));
    }

    public const float PaletteWidthMin = 0.7f;
    public const float PaletteWidthMax = 1.6f;
    public const string PaletteWidthDescription = "Width of the block palette and the paint panel at the left of the editor, wider gives bigger block tiles";

    [Slider(PaletteWidthMin, PaletteWidthMax, 0.05f, SliderAttribute.SliderType.Float, description: PaletteWidthDescription)]
    public float PaletteWidth
    {
        get => paletteWidth;
        set => SetField(ref paletteWidth, MathHelper.Clamp(value, PaletteWidthMin, PaletteWidthMax));
    }

    [Separator("Camera")]
    [Dropdown(description: "Mouse controls of the camera, as in Blender or Fusion 360. The editor's Settings menu and View tooltip show the buttons")]
    public CameraScheme CameraScheme
    {
        get => cameraScheme;
        set => SetField(ref cameraScheme, value);
    }

    public const string CameraButtonDescription = "Mouse button that orbits and pans the camera in either scheme: the middle button, or a side button (Mouse 4 is usually back, Mouse 5 forward)";

    [Dropdown(description: CameraButtonDescription)]
    public CameraButton CameraButton
    {
        get => cameraButton;
        set => SetField(ref cameraButton, value);
    }

    [Slider(0.1f, 3f, 0.1f, SliderAttribute.SliderType.Float, description: "Orbit speed when dragging the mouse")]
    public float OrbitSensitivity
    {
        get => orbitSensitivity;
        set => SetField(ref orbitSensitivity, value);
    }

    [Slider(0.1f, 3f, 0.1f, SliderAttribute.SliderType.Float, description: "Pan speed when dragging the mouse")]
    public float PanSensitivity
    {
        get => panSensitivity;
        set => SetField(ref panSensitivity, value);
    }

    [Slider(0.05f, 0.5f, 0.05f, SliderAttribute.SliderType.Float, description: "Fraction of the distance zoomed per mouse wheel step")]
    public float ZoomStep
    {
        get => zoomStep;
        set => SetField(ref zoomStep, value);
    }

    public const float MoveSpeedMin = 0.2f;
    public const float MoveSpeedMax = 3f;
    public const string MoveSpeedDescription = "How fast W, A, S, D, Space and C move the orbit pivot, relative to how far away it is (Shift moves faster)";

    [Slider(MoveSpeedMin, MoveSpeedMax, 0.1f, SliderAttribute.SliderType.Float, description: MoveSpeedDescription)]
    public float MoveSpeed
    {
        get => moveSpeed;
        set => SetField(ref moveSpeed, value);
    }

    [Checkbox(description: "Invert vertical orbit direction")]
    public bool InvertOrbitY
    {
        get => invertOrbitY;
        set => SetField(ref invertOrbitY, value);
    }

    [Dropdown(description: "The grid direction the orbit camera treats as up")]
    public CameraUp CameraUp
    {
        get => cameraUp;
        set => SetField(ref cameraUp, value);
    }

    [Separator("Scene")]
    [Dropdown(description: "What the editor shows behind the ship: the world's sky, or a plain grey or white backdrop")]
    public SceneBackground Background
    {
        get => background;
        set => SetField(ref background, value);
    }

    [Checkbox(description: "Light the scene from a direction of your choice instead of the world's sun")]
    public bool CustomLight
    {
        get => customLight;
        set => SetField(ref customLight, value);
    }

    [Slider(-180f, 180f, 5f, SliderAttribute.SliderType.Float, description: "Direction the light comes from, around the up axis (0 = from behind the camera when it follows the camera)")]
    public float LightAzimuth
    {
        get => lightAzimuth;
        set => SetField(ref lightAzimuth, value);
    }

    [Slider(-90f, 90f, 5f, SliderAttribute.SliderType.Float, description: "Height of the light above the horizon")]
    public float LightElevation
    {
        get => lightElevation;
        set => SetField(ref lightElevation, value);
    }

    [Checkbox(description: "Keep the light at the same angle to the camera while orbiting")]
    public bool LightFollowsCamera
    {
        get => lightFollowsCamera;
        set => SetField(ref lightFollowsCamera, value);
    }

    [Slider(0f, 4f, 0.1f, SliderAttribute.SliderType.Float, description: "Brightness of the sun, or of the custom light. 1 matches the game")]
    public float SunIntensity
    {
        get => sunIntensity;
        set => SetField(ref sunIntensity, value);
    }

    [Slider(0f, 4f, 0.1f, SliderAttribute.SliderType.Float, description: "Strength of the ambient (indirect) light")]
    public float AmbientIntensity
    {
        get => ambientIntensity;
        set => SetField(ref ambientIntensity, value);
    }

    [Separator("Paint tool")]
    [Slider(0f, PaintTool.MaxRadius, 1f, SliderAttribute.SliderType.Integer, description: "How far around the block under the cursor the Paint tool paints, in blocks")]
    public float PaintRadius
    {
        get => paintRadius;
        set => SetField(ref paintRadius, value);
    }

    public const string PaintSurfaceOnlyDescription = "With a radius, paint only the surface under the cursor, not the hull behind it";

    [Checkbox(description: PaintSurfaceOnlyDescription)]
    public bool PaintSurfaceOnly
    {
        get => paintSurfaceOnly;
        set => SetField(ref paintSurfaceOnly, value);
    }

    public const string SelectionTintDescription = "Tint the faces of selected blocks as well as outlining them. Off while painting, so you see the real colours";

    [Checkbox(description: SelectionTintDescription)]
    public bool SelectionTint
    {
        get => selectionTint;
        set => SetField(ref selectionTint, value);
    }

    /// <summary>
    /// The editor camera's vertical field of view in degrees, set with the View menu's slider. 0 follows the game's
    /// Field of view option. Not clamped here: the widest angle depends on the screen's shape, so
    /// <see cref="CameraFov.Degrees"/> clamps it when it is used.
    /// </summary>
    public float FieldOfView
    {
        get => fieldOfView;
        set => SetField(ref fieldOfView, value);
    }

    /// <summary>What the Overlays menu draws over the grid being edited, kept for the next time the editor opens.</summary>
    public GridOverlay GridOverlay
    {
        get => gridOverlay;
        set => SetField(ref gridOverlay, value);
    }

    /// <summary>How the editor shows the blocks with no terminal presence, set in the Overlays menu and kept for the next time it opens.</summary>
    public NonFunctionalBlocks NonFunctionalBlocks
    {
        get => nonFunctionalBlocks;
        set => SetField(ref nonFunctionalBlocks, value);
    }

    /// <summary>
    /// The plugin version whose changelog the user has seen, empty before 1.1.0. Any other version than the running one
    /// shows NEW on the version card (see <see cref="Changelog"/>).
    /// </summary>
    public string ChangelogSeenVersion
    {
        get => changelogSeenVersion;
        set => SetField(ref changelogSeenVersion, value);
    }

    #endregion

    #region Property change notification boilerplate

    public static readonly Config Default = new Config();
    public static readonly Config Current = ConfigStorage.Load();

    public event PropertyChangedEventHandler PropertyChanged;

    protected virtual void OnPropertyChanged(string propertyName)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }

    private bool SetField<T>(ref T field, T value, [CallerMemberName] string propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
            return false;
        field = value;
        OnPropertyChanged(propertyName);
        return true;
    }

    #endregion
}
