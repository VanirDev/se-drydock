using System;
using ClientPlugin.UI;
using VRage.Utils;
using VRageMath;

namespace ClientPlugin.Editor;

/// <summary>The top bar's Settings menu: where the bar goes, how the camera moves, and whether selected blocks are tinted.</summary>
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
                Config.Current.CameraScheme, value => Config.Current.CameraScheme = value, CameraControls.Describe))
            .Add(ui.Px(8))
            .Add(rowHeight, row => Config.Current.MoveSpeed = (float)Math.Round(ui.Slider("settings.movespeed", row, "Speed", Config.Current.MoveSpeed,
                Config.MoveSpeedMin, Config.MoveSpeedMax, "0.0", Config.MoveSpeedDescription), 1))
            .Add(ui.Px(8))
            .Add(rowHeight, row => Config.Current.SelectionTint = ui.Checkbox(row, "Tint selected blocks", Config.Current.SelectionTint,
                "Tint the faces of selected blocks as well as outlining them. Off while painting, so you see the real colours"));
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
