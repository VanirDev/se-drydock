using System;
using ClientPlugin.UI;
using VRage.Utils;
using VRageMath;

namespace ClientPlugin.Editor;

/// <summary>
/// The top bar's View menu: framing the grid, the preset views, perspective or orthographic, which side of the grid
/// is up for the orbit camera, and whether selected blocks are tinted.
/// </summary>
public sealed class ViewMenu : IBarMenu
{
    private static readonly (string Label, string Shortcut, ViewPreset View)[] Views =
    {
        ("Front", "Numpad 1", ViewPreset.Front),
        ("Back", "Ctrl + Numpad 1", ViewPreset.Back),
        ("Right", "Numpad 3", ViewPreset.Right),
        ("Left", "Ctrl + Numpad 3", ViewPreset.Left),
        ("Top", "Numpad 7", ViewPreset.Top),
        ("Bottom", "Ctrl + Numpad 7", ViewPreset.Bottom),
        ("Isometric", "Numpad 5", ViewPreset.Isometric),
    };

    private static readonly CameraUp[] UpChoices = { CameraUp.Up, CameraUp.Forward, CameraUp.Right, CameraUp.Down, CameraUp.Backward, CameraUp.Left };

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

    public float Width => 280;

    public bool Outdated => false;

    public void Build(RowList rows, float rowHeight)
    {
        var gap = ui.Px(4);
        rows.Add(rowHeight, row => Item(row, "Frame the grid", "F", frame)).Add(ui.Px(8));
        foreach (var (label, shortcut, view) in Views)
            rows.Add(rowHeight, row => Item(row, label, shortcut, () => camera.SetView(view)));

        rows.Add(ui.Px(8))
            .Add(rowHeight, row => ui.Caption(new Vector2(row.X, row.Center.Y), "Projection"))
            .Add(rowHeight, DrawProjectionChoices);

        // Which side of the grid is up for the orbit camera
        rows.Add(ui.Px(8))
            .Add(rowHeight, row => ui.Caption(new Vector2(row.X, row.Center.Y), "Up direction (grid)"))
            .Add(2 * rowHeight + gap, area => DrawUpChoices(area, rowHeight, gap))
            .Add(gap)
            .Add(rowHeight, row => Config.Current.SelectionTint = ui.Checkbox(row, "Tint selected blocks", Config.Current.SelectionTint,
                "Tint the faces of selected blocks as well as outlining them. Never while painting, so colours show true"));
    }

    private void Item(RectangleF row, string label, string shortcut, Action pick)
    {
        if (ui.ListItem(row, label, false))
        {
            pick();
            close();
        }

        ui.Label(new Vector2(row.Right - ui.Px(8), row.Center.Y), shortcut, Theme.TextDim, MyGuiDrawAlignEnum.HORISONTAL_RIGHT_AND_VERTICAL_CENTER);
    }

    private void DrawProjectionChoices(RectangleF row)
    {
        var gap = ui.Px(4);
        var width = (row.Width - gap) / 2;
        var choices = new[]
        {
            ("Perspective", CameraProjection.Perspective, "Nearer things look larger, as the eye sees them"),
            ("Orthographic", CameraProjection.Orthographic, "No perspective: sizes don't change with distance and parallel lines stay parallel, as in a technical drawing"),
        };
        for (var i = 0; i < choices.Length; i++)
        {
            var (label, projection, hint) = choices[i];
            var button = new RectangleF(row.X + i * (width + gap), row.Y, width, row.Height);
            if (ui.Button(button, label, Config.Current.Projection == projection, hint))
                Config.Current.Projection = projection;
        }
    }

    private void DrawUpChoices(RectangleF area, float rowHeight, float gap)
    {
        var buttonWidth = (area.Width - 2 * gap) / 3;
        for (var i = 0; i < UpChoices.Length; i++)
        {
            var choice = UpChoices[i];
            var button = new RectangleF(area.X + (i % 3) * (buttonWidth + gap), area.Y + (i / 3) * (rowHeight + gap), buttonWidth, rowHeight);
            if (ui.Button(button, choice.ToString(), camera.UpAxis == choice, $"Orbit with the grid's {choice.ToString().ToLowerInvariant()} side up"))
            {
                camera.SetUp(choice);
                Config.Current.CameraUp = choice;
            }
        }
    }
}
