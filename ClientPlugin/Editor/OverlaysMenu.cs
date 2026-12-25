using ClientPlugin.UI;
using VRage.Utils;
using VRageMath;

namespace ClientPlugin.Editor;

/// <summary>
/// The top bar's Overlays menu: data about the grid being edited, drawn over it, and how its non-functional blocks
/// show. One overlay shows at a time, and the choices stay until changed, also the next time the editor opens.
/// </summary>
public sealed class OverlaysMenu : IBarMenu
{
    private static readonly (GridOverlay Overlay, string Label, string Hint)[] Choices =
    {
        (GridOverlay.Conveyors, "Conveyors",
            "Lines through the conveyor networks of the grid you are editing and the grids attached to it, to find where they break"),
    };

    private static readonly (NonFunctionalBlocks Look, string Label, string Hint)[] Looks =
    {
        (NonFunctionalBlocks.Shown, "Show", "Show every block"),
        (NonFunctionalBlocks.Faded, "Fade",
            "Make armour, conveyors, windows and the other blocks that aren't in the terminal see-through. Selecting and painting pass through them"),
        (NonFunctionalBlocks.Hidden, "Hide",
            "Hide armour, conveyors, windows and the other blocks that aren't in the terminal. Selecting and painting pass through them"),
    };

    private readonly Ui ui;

    /// <summary>An overlay is on, or the non-functional blocks are faded or hidden.</summary>
    public static bool AnyOn() => Config.Current.GridOverlay != GridOverlay.None || Config.Current.NonFunctionalBlocks != NonFunctionalBlocks.Shown;

    public OverlaysMenu(Ui ui)
    {
        this.ui = ui;
    }

    public float Width => 260;

    public bool Outdated => false;

    public void Build(RowList rows, float rowHeight)
    {
        foreach (var (overlay, label, hint) in Choices)
            rows.Add(rowHeight, row => DrawChoice(row, overlay, label, hint));

        rows.Add(ui.Px(8))
            .Add(rowHeight, row => ui.Label(new Vector2(row.X, row.Center.Y), "Non-functional blocks", Theme.TextDim,
                MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_CENTER))
            .Add(rowHeight, DrawLooks);
    }

    private void DrawChoice(RectangleF row, GridOverlay overlay, string label, string hint)
    {
        var on = Config.Current.GridOverlay == overlay;
        if (ui.Checkbox(row, label, on, hint) != on)
            Config.Current.GridOverlay = on ? GridOverlay.None : overlay;
    }

    private void DrawLooks(RectangleF row)
    {
        var gap = ui.Px(4);
        var width = (row.Width - (Looks.Length - 1) * gap) / Looks.Length;
        for (var i = 0; i < Looks.Length; i++)
        {
            var (look, label, hint) = Looks[i];
            var button = new RectangleF(row.X + i * (width + gap), row.Y + ui.Px(1), width, row.Height - ui.Px(2));
            if (ui.Button(button, label, Config.Current.NonFunctionalBlocks == look, hint))
                Config.Current.NonFunctionalBlocks = look;
        }
    }
}
