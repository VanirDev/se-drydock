using System;
using ClientPlugin.UI;
using VRage.Utils;
using VRageMath;

namespace ClientPlugin.Editor;

/// <summary>
/// The top bar's Settings menu: where the bar goes, the size of the UI and the palette, how the camera moves and which
/// mouse button drags it, and whether selected blocks are tinted.
/// </summary>
public sealed class SettingsMenu : IBarMenu
{
    private readonly Ui ui;

    private const string AppliesOnRelease = ". Applies when you let go";

    private static readonly (string Label, CameraButton Value)[] ButtonChoices = Array.ConvertAll(CameraControls.Buttons, entry => (entry.Name, entry.Choice));

    // A size slider being dragged, and the value it will set when it is let go
    private string sizeSliderId;
    private float sizeSliderValue;

    public SettingsMenu(Ui ui)
    {
        this.ui = ui;
    }

    // Wide enough for three choice buttons of "Mouse 4" with the padding of a tool button
    public float Width => 380;

    public bool Outdated => false;

    public void Build(RowList rows, float rowHeight)
    {
        rows.Add(rowHeight, row => Choices(row, "Tool bar", new[] { ("Top", TopBarPosition.Top), ("Left", TopBarPosition.Left) },
                Config.Current.TopBarPosition, value => Config.Current.TopBarPosition = value,
                value => value == TopBarPosition.Top ? "A row at the top of the screen" : "A column at the left, next to the side panel"))
            .Add(ui.Px(8))
            .Add(rowHeight, row => SizeSlider(row, "settings.uiscale", "UI scale", Config.Current.UiScale, Config.UiScaleMin, Config.UiScaleMax,
                Config.UiScaleDescription + AppliesOnRelease, value => Config.Current.UiScale = value))
            .Add(ui.Px(8))
            .Add(rowHeight, row => SizeSlider(row, "settings.palettewidth", "Palette", Config.Current.PaletteWidth, Config.PaletteWidthMin, Config.PaletteWidthMax,
                Config.PaletteWidthDescription + AppliesOnRelease, value => Config.Current.PaletteWidth = value))
            .Add(ui.Px(8))
            .Add(rowHeight, row => Choices(row, "Camera", new[] { ("Blender", CameraScheme.Blender), ("Fusion 360", CameraScheme.Fusion360) },
                Config.Current.CameraScheme, value => Config.Current.CameraScheme = value, CameraControls.Describe))
            .Add(ui.Px(8))
            .Add(rowHeight, row => Choices(row, "Drag with", ButtonChoices,
                Config.Current.CameraButton, value => Config.Current.CameraButton = value, _ => Config.CameraButtonDescription))
            .Add(ui.Px(8))
            .Add(rowHeight, row => Config.Current.MoveSpeed = (float)Math.Round(ui.Slider("settings.movespeed", row, "Speed", Config.Current.MoveSpeed,
                Config.MoveSpeedMin, Config.MoveSpeedMax, "0.0", Config.MoveSpeedDescription), 1))
            .Add(ui.Px(8))
            .Add(rowHeight, row => Config.Current.SelectionTint = ui.Checkbox(row, "Tint selected blocks", Config.Current.SelectionTint,
                Config.SelectionTintDescription));
    }

    /// <summary>
    /// A slider in steps of 5% for a size that moves this menu: the UI's scale resizes it, the palette's width moves the
    /// tool bar it hangs from when the bar is at the left. So the track doesn't move under the cursor, the value is
    /// only set when the slider is let go.
    /// </summary>
    private void SizeSlider(RectangleF row, string id, string label, float value, float min, float max, string hint, Action<float> set)
    {
        var shown = sizeSliderId == id ? sizeSliderValue : value;
        var dragged = (float)Math.Round(ui.Slider(id, row, label, shown, min, max, "0%", hint) * 20) / 20;
        if (ui.IsSliding(id))
        {
            sizeSliderId = id;
            sizeSliderValue = dragged;
        }
        else if (sizeSliderId == id)
        {
            sizeSliderId = null;
            set(sizeSliderValue);
        }
    }

    /// <summary>A label and a button for each choice, the chosen one marked.</summary>
    private void Choices<T>(RectangleF row, string label, (string Label, T Value)[] choices, T current, Action<T> choose, Func<T, string> hint)
    {
        var gap = ui.Px(4);
        var labelWidth = ui.Px(90);
        ui.Label(new Vector2(row.X, row.Center.Y), label, Theme.Text, MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_CENTER);
        var buttonWidth = (row.Width - labelWidth - (choices.Length - 1) * gap) / choices.Length;
        for (var i = 0; i < choices.Length; i++)
        {
            var (text, value) = choices[i];
            var button = new RectangleF(row.X + labelWidth + i * (buttonWidth + gap), row.Y + ui.Px(1), buttonWidth, row.Height - ui.Px(2));
            if (ui.Button(button, text, Equals(value, current), hint(value)))
                choose(value);
        }
    }
}
