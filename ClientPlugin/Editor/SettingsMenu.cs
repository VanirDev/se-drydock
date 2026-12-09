using System;
using ClientPlugin.UI;
using VRage.Utils;
using VRageMath;

namespace ClientPlugin.Editor;

/// <summary>The top bar's Settings menu: where the bar goes, and which mouse buttons move the camera.</summary>
public sealed class SettingsMenu : IBarMenu
{
    private readonly Ui ui;

    public SettingsMenu(Ui ui)
    {
        this.ui = ui;
    }

    public float Width => 320;

    public bool Outdated => false;

    public void Build(RowList rows, float rowHeight)
    {
        rows.Add(rowHeight, row => Choices(row, "Tool bar", new[] { ("Top", TopBarPosition.Top), ("Left", TopBarPosition.Left) },
                Config.Current.TopBarPosition, value => Config.Current.TopBarPosition = value,
                value => value == TopBarPosition.Top ? "A row at the top of the screen" : "A column at the left, next to the side panel"))
            .Add(ui.Px(8))
            .Add(rowHeight, row => Choices(row, "Camera", new[] { ("Blender", CameraScheme.Blender), ("Fusion 360", CameraScheme.Fusion360) },
                Config.Current.CameraScheme, value => Config.Current.CameraScheme = value,
                value => value == CameraScheme.Blender
                    ? "Middle mouse drag orbits, Shift + middle mouse drag pans, the wheel zooms"
                    : "Middle mouse drag pans, Shift + middle mouse drag orbits, the wheel zooms"))
            .Add(ui.Px(8))
            .Add(rowHeight, row => Config.Current.MoveSpeed = (float)Math.Round(ui.Slider("settings.movespeed", row, "Move speed", Config.Current.MoveSpeed, 0.2f, 3f,
                "0.0", "How fast W, A, S, D, Space and C move the orbit pivot, relative to how far away it is (Shift moves faster)"), 1));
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
