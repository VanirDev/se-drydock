using System;
using ClientPlugin.UI;
using VRageMath;

namespace ClientPlugin.Editor;

/// <summary>
/// Where the editor's parts go on the screen: the side panel at the left, the grids and properties panels in a
/// column at the right, the tabs that show and hide the side and grids panels, and the free area between them where
/// the world shows.
/// </summary>
public sealed class EditorLayout
{
    private readonly Ui ui;
    private readonly ExplorerPanel explorer;
    private readonly PropertiesPanel properties;

    public EditorLayout(Ui ui, ExplorerPanel explorer, PropertiesPanel properties)
    {
        this.ui = ui;
        this.explorer = explorer;
        this.properties = properties;
    }

    /// <summary>The space between the screen's edge and the panels.</summary>
    public float Margin => ui.Px(8);

    /// <summary>The space between the panels.</summary>
    public float Gap => ui.Px(6);

    /// <summary>The side panel (the block palette or the paint panel), as wide as the user set it but never more than 40% of the screen.</summary>
    public RectangleF Side => new RectangleF(ui.Screen.X + Margin, ui.Screen.Y + Margin,
        Math.Min(ui.Px(470 * Config.Current.PaletteWidth), ui.Screen.Width * 0.4f), ui.Screen.Height - 2 * Margin);

    /// <summary>The left edge of the right column.</summary>
    public float RightColumn => ui.Screen.Right - Margin - RightColumnWidth;

    private float RightColumnWidth => ui.Px(380);

    /// <summary>The grids panel, at the top of the right column. Not drawn while hidden (<see cref="Config.ShowGridsPanel"/>).</summary>
    public RectangleF Explorer => new RectangleF(RightColumn, ui.Screen.Y + Margin, RightColumnWidth, explorer.Height(ui));

    /// <summary>The top bar's thickness, and the size of the panel tabs.</summary>
    public float BarSize => ui.Px(46);

    /// <summary>
    /// The side panel's tab, which shows and hides it: on the outside of the panel's top right corner, or at the top
    /// left of the screen while the panel is hidden.
    /// </summary>
    public RectangleF SideTab =>
        Config.Current.ShowSidePanel
            ? new RectangleF(Side.Right - ui.Px(1), Side.Y, BarSize, BarSize)
            : new RectangleF(ui.Screen.X + Margin, ui.Screen.Y + Margin, BarSize, BarSize);

    /// <summary>
    /// The grids panel's tab, the side panel's mirrored: on the outside of the panel's top left corner, or at the top
    /// right of the screen while the panel is hidden.
    /// </summary>
    public RectangleF GridsTab =>
        Config.Current.ShowGridsPanel
            ? new RectangleF(RightColumn - BarSize + ui.Px(1), ui.Screen.Y + Margin, BarSize, BarSize)
            : new RectangleF(ui.Screen.Right - Margin - BarSize, ui.Screen.Y + Margin, BarSize, BarSize);

    /// <summary>The height of the core panel under the grids panel; 0 while it doesn't show (<see cref="ShipCores.CorePanel"/>).</summary>
    public Func<float, float> CorePanelHeight { get; set; } = _ => 0;

    /// <summary>The core panel: under the grids panel, or under its tab while it is hidden.</summary>
    public RectangleF CorePanel => new RectangleF(RightColumn, (Config.Current.ShowGridsPanel ? Explorer.Bottom : GridsTab.Bottom) + Gap, RightColumnWidth, CorePanelHeight(RightColumnWidth));

    public RectangleF Properties
    {
        get
        {
            // Under the grids panel (and the core panel), or under its tab while it is hidden, and above the version card in the bottom right corner
            var core = CorePanel;
            var top = core.Height > 0 ? core.Bottom + Gap : core.Y;
            var available = VersionCard.Area(ui, Margin).Y - Gap - top;
            return new RectangleF(RightColumn, top, RightColumnWidth, Math.Max(0, Math.Min(available, properties.Height(ui, available))));
        }
    }

    /// <summary>
    /// The part of the screen between the side panel and the right column, below <paramref name="top"/>, where the
    /// world shows. While the right column holds no panel (the grids panel hidden, nothing selected) it reaches the
    /// screen's right edge.
    /// </summary>
    public RectangleF Free(float top)
    {
        var left = Config.Current.ShowSidePanel ? Side.Right + Gap : ui.Screen.X + Margin;
        var right = Config.Current.ShowGridsPanel || Properties.Height > 0 || CorePanel.Height > 0 ? RightColumn - Gap : ui.Screen.Right - Margin;
        return new RectangleF(left, top, Math.Max(0, right - left), Math.Max(0, ui.Screen.Bottom - Margin - top));
    }

    /// <summary>The block builder's rotation cube: the top right corner of the free area, below the grids panel's tab.</summary>
    public RectangleF RotationCube(RectangleF free)
    {
        var top = Math.Max(free.Y, GridsTab.Bottom + Gap);
        var height = Math.Min(ui.Px(250), Math.Max(0, free.Bottom - top) / 3);
        var width = Math.Min(height * 1.45f, free.Width / 2);
        return new RectangleF(free.Right - width, top, width, height);
    }
}
