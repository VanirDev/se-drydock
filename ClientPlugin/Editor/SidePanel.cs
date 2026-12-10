using System;
using ClientPlugin.UI;
using Sandbox.Definitions;
using VRage.Input;
using VRageMath;

namespace ClientPlugin.Editor;

/// <summary>
/// The panel at the side: the block palette, or the paint panel while painting. When the paint panel takes the
/// palette's place, the palette's search box lets go of the keyboard. While the search box has the keyboard (Enter), the
/// palette shows also with the Paint tool chosen.
/// </summary>
public sealed class SidePanel
{
    private readonly Ui ui;
    private readonly PaintPanel paint;
    private readonly Func<bool> painting;
    private PalettePanel palette;
    private bool paintShown;

    /// <param name="painting">The paint panel is shown: the Paint tool is chosen with no block in hand and no paste waiting.</param>
    public SidePanel(Ui ui, PaintPanel paint, PaintTool tool, Func<bool> painting)
    {
        this.ui = ui;
        this.paint = paint;
        this.painting = painting;
        tool.ColorTaken += paint.OnColorTaken;
        tool.GridPaintRequested += paint.PaintGrid;
    }

    public bool ShowsPaint => painting() && palette?.IsSearching(ui) != true;

    /// <summary>Makes the palette of the blocks there are, which picks blocks with <paramref name="placement"/>.</summary>
    public void Load(MouseRayPlacementProvider placement)
    {
        palette = new PalettePanel(BlockCatalog.Load());
        palette.BlockPicked += block => BuilderBlocks.PickTile(block, placement);
    }

    /// <summary>Enter with the keyboard free: shows the panel with the palette and puts the keyboard in its search box.</summary>
    public void FocusSearch()
    {
        if (palette == null)
            return;

        Config.Current.ShowSidePanel = true;
        palette.FocusSearch(ui);
    }

    /// <summary>Enter in the palette's search box (<see cref="PalettePanel.HandleKeys"/>).</summary>
    public void HandleSearchKeys(IMyInput input) => palette?.HandleKeys(ui, input);

    /// <summary>What the panel highlights in the world. Call before the panels are drawn.</summary>
    public void DrawWorld(ScreenLines lines)
    {
        if (ShowsPaint)
            paint.DrawWorld(lines);
    }

    /// <summary>The panel, unless the user hid it (<see cref="Config.ShowSidePanel"/>).</summary>
    /// <param name="current">The block in hand, which the palette marks.</param>
    public void Draw(RectangleF area, MyCubeBlockDefinition current)
    {
        var shown = Config.Current.ShowSidePanel;
        var showsPaint = shown && ShowsPaint;
        if (showsPaint && !paintShown)
            ui.ClearFocus();
        paintShown = showsPaint;

        if (!shown)
            return;

        if (showsPaint)
            paint.Draw(ui, area);
        else
            palette?.Draw(ui, area, current);
    }

    public void Reset()
    {
        paint.Reset();
        paintShown = false;
    }
}
