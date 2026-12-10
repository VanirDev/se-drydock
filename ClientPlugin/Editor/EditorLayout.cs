using System;
using ClientPlugin.UI;
using VRageMath;

namespace ClientPlugin.Editor;

/// <summary>
/// Where the editor's parts go on the screen: the side panel at the left, the grids and properties panels in a
/// column at the right, and the free area between them where the world shows.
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

    public RectangleF Explorer => new RectangleF(RightColumn, ui.Screen.Y + Margin, RightColumnWidth, explorer.Height(ui));

    public RectangleF Properties
    {
        get
        {
            // Above the version card in the bottom right corner
            var explorerArea = Explorer;
            var top = explorerArea.Bottom + Gap;
            var available = VersionCard.Area(ui, Margin).Y - Gap - top;
            return new RectangleF(explorerArea.X, top, explorerArea.Width, Math.Max(0, Math.Min(available, properties.Height(ui, available))));
        }
    }

    /// <summary>The part of the screen between the side panel and the right column, below <paramref name="top"/>, where the world shows.</summary>
    public RectangleF Free(float top)
    {
        var left = Config.Current.ShowSidePanel ? Side.Right + Gap : ui.Screen.X + Margin;
        var right = RightColumn - Gap;
        return new RectangleF(left, top, Math.Max(0, right - left), Math.Max(0, ui.Screen.Bottom - Margin - top));
    }

    /// <summary>The block builder's rotation cube: the top right corner of the free area.</summary>
    public RectangleF RotationCube(RectangleF free)
    {
        var height = Math.Min(ui.Px(250), free.Height / 3);
        var width = Math.Min(height * 1.45f, free.Width / 2);
        return new RectangleF(free.Right - width, free.Y, width, height);
    }
}
