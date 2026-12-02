using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using ClientPlugin.Settings;
using ClientPlugin.Settings.Elements;
using ClientPlugin.Settings.Tools;
using VRage.Input;

namespace ClientPlugin;

public class Config : INotifyPropertyChanged
{
    #region Options

    private Binding toggleEditor = new Binding(MyKeys.Y, ctrl: true, shift: true);
    private float orbitSensitivity = 1f;
    private float panSensitivity = 1f;
    private float zoomStep = 0.15f;
    private bool invertOrbitY;

    #endregion

    #region User interface

    public readonly string Title = "Shipyard";

    [Separator("Editor")]
    [Keybind(description: "Opens and closes the Shipyard editor. Right click to unbind.")]
    public Binding ToggleEditor
    {
        get => toggleEditor;
        set => SetField(ref toggleEditor, value);
    }

    [Separator("Camera")]
    [Slider(0.1f, 3f, 0.1f, SliderAttribute.SliderType.Float, description: "Orbit speed when dragging with the middle mouse button")]
    public float OrbitSensitivity
    {
        get => orbitSensitivity;
        set => SetField(ref orbitSensitivity, value);
    }

    [Slider(0.1f, 3f, 0.1f, SliderAttribute.SliderType.Float, description: "Pan speed when dragging with Shift + middle mouse button")]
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

    [Checkbox(description: "Invert vertical orbit direction")]
    public bool InvertOrbitY
    {
        get => invertOrbitY;
        set => SetField(ref invertOrbitY, value);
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
