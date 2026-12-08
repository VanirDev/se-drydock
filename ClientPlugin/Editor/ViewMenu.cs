using System;
using ClientPlugin.UI;
using VRage.Utils;
using VRageMath;

namespace ClientPlugin.Editor;

/// <summary>
/// The toolbar's View menu: framing the grid, the preset views, which side of the grid is up for the orbit camera, and whether
/// selected blocks are tinted.
/// </summary>
public sealed class ViewMenu
{
    private readonly Ui ui;
    private readonly OrbitCamera camera;
    private readonly Action frame;
    private readonly Action close;

    /// <param name="frame">Frames the grid in view.</param>
    /// <param name="close">Closes the menu, after a view is picked.</param>
    public ViewMenu(Ui ui, OrbitCamera camera, Action frame, Action close)
    {
        this.ui = ui;
        this.camera = camera;
        this.frame = frame;
        this.close = close;
    }

    /// <summary>The rows the menu needs.</summary>
    public int Rows => 1 + 7 + 1 + 2 + 1;

    /// <summary>The space between the rows, in unscaled pixels.</summary>
    public const float Spacing = 8 + 8 + 2 * 4;

    public void Draw(RectangleF area, float rowHeight)
    {
        var y = area.Y;

        void ViewItem(string label, string shortcut, ViewPreset view)
        {
            var row = new RectangleF(area.X, y, area.Width, rowHeight);
            y += rowHeight;
            if (ui.ListItem(row, label, false))
            {
                camera.SetView(view);
                close();
            }

            ui.Label(new Vector2(row.Right - ui.Px(8), row.Center.Y), shortcut, Theme.TextDim, MyGuiDrawAlignEnum.HORISONTAL_RIGHT_AND_VERTICAL_CENTER);
        }

        var frameRow = new RectangleF(area.X, y, area.Width, rowHeight);
        y += rowHeight + ui.Px(8);
        if (ui.ListItem(frameRow, "Frame the grid", false))
        {
            frame();
            close();
        }

        ui.Label(new Vector2(frameRow.Right - ui.Px(8), frameRow.Center.Y), "F", Theme.TextDim, MyGuiDrawAlignEnum.HORISONTAL_RIGHT_AND_VERTICAL_CENTER);

        ViewItem("Front", "Numpad 1", ViewPreset.Front);
        ViewItem("Back", "Ctrl + Numpad 1", ViewPreset.Back);
        ViewItem("Right", "Numpad 3", ViewPreset.Right);
        ViewItem("Left", "Ctrl + Numpad 3", ViewPreset.Left);
        ViewItem("Top", "Numpad 7", ViewPreset.Top);
        ViewItem("Bottom", "Ctrl + Numpad 7", ViewPreset.Bottom);
        ViewItem("Isometric", "Numpad 5", ViewPreset.Isometric);

        // Which side of the grid is up for the orbit camera
        y += ui.Px(8);
        ui.Caption(new Vector2(area.X, y + rowHeight / 2), "Up direction (grid)");
        y += rowHeight;

        var choices = new[] { CameraUp.Up, CameraUp.Forward, CameraUp.Right, CameraUp.Down, CameraUp.Backward, CameraUp.Left };
        var gap = ui.Px(4);
        var buttonWidth = (area.Width - 2 * gap) / 3;
        for (var i = 0; i < choices.Length; i++)
        {
            var choice = choices[i];
            var button = new RectangleF(area.X + (i % 3) * (buttonWidth + gap), y + (i / 3) * (rowHeight + gap), buttonWidth, rowHeight);
            if (ui.Button(button, choice.ToString(), camera.UpAxis == choice, $"Orbit with the grid's {choice.ToString().ToLowerInvariant()} side up"))
            {
                camera.SetUp(choice);
                Config.Current.CameraUp = choice;
            }
        }

        y += 2 * rowHeight + 2 * gap;
        Config.Current.SelectionTint = ui.Checkbox(new RectangleF(area.X, y, area.Width, rowHeight), "Tint selected blocks", Config.Current.SelectionTint,
            "Tint the faces of selected blocks as well as outlining them. Never while painting, so colours show true");
    }
}
