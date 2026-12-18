using ClientPlugin.UI;
using VRageMath;

namespace ClientPlugin.Editor;

/// <summary>
/// The top bar's Overlays menu: data about the grid being edited, drawn over it. One overlay shows at a time, and
/// it stays on until turned off, also the next time the editor opens.
/// </summary>
public sealed class OverlaysMenu : IBarMenu
{
    private static readonly (GridOverlay Overlay, string Label, string Hint)[] Choices =
    {
        (GridOverlay.Conveyors, "Conveyors",
            "Lines through the conveyor networks of the grid you are editing and the grids attached to it, to find where they break"),
    };

    private readonly Ui ui;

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
    }

    private void DrawChoice(RectangleF row, GridOverlay overlay, string label, string hint)
    {
        var on = Config.Current.GridOverlay == overlay;
        if (ui.Checkbox(row, label, on, hint) != on)
            Config.Current.GridOverlay = on ? GridOverlay.None : overlay;
    }
}
