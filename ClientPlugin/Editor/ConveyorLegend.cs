using System;
using ClientPlugin.UI;
using VRage.Utils;
using VRageMath;

namespace ClientPlugin.Editor;

/// <summary>
/// The Conveyors overlay's panel at the top left of the view: the networks found, a key for each mark, a warning for
/// grids without power, and a button that turns the overlay off.
/// </summary>
public sealed class ConveyorLegend
{
    private static readonly (string Text, Action<ConveyorLegend, Vector2> Symbol)[] Keys =
    {
        ("A colour for each network", (legend, at) => legend.DrawNetworkColors(at)),
        ("Unfinished, damaged, or a sorter that is off", (legend, at) => legend.DrawLineSymbol(at, ConveyorNetworks.BrokenColor)),
        ("Not connected to another block", (legend, at) => legend.DrawLineSymbol(at, ConveyorNetworks.IsolatedColor)),
        ("Can connect to another grid", (legend, at) => legend.DrawDotSymbol(at, ConveyorNetworks.ConnectableColor)),
        ("A dead end", (legend, at) => legend.DrawDotSymbol(at, ConveyorNetworks.NetworkColors[0])),
        ("Has an inventory", (legend, at) => legend.DrawBoxSymbol(at)),
        ("A one-way port", (legend, at) => legend.DrawArrowSymbol(at)),
    };

    private static readonly Tooltip CloseTooltip = new Tooltip("Turn the overlay off");

    private readonly Ui ui;
    private readonly EditFocus focus;

    public ConveyorLegend(Ui ui, EditFocus focus)
    {
        this.ui = ui;
        this.focus = focus;
    }

    private float Row => ui.Px(22);

    private float SymbolWidth => ui.Px(48);

    /// <param name="free">The view's free area; the panel goes at its top left.</param>
    /// <param name="networks">The networks found, null while there is nothing to find them in.</param>
    public void Draw(RectangleF free, ConveyorNetworks networks)
    {
        var padding = ui.Px(8);
        var lines = 1 + (networks == null || networks.Blocks == 0 ? 1 : 1 + Keys.Length + (networks.Powered < networks.GridCount ? 1 : 0));
        var panel = new RectangleF(free.X, free.Y, Width(padding), 2 * padding + lines * Row + (lines > 2 ? ui.Px(6) : 0));
        ui.Panel(panel);

        var x = panel.X + padding;
        var y = panel.Y + padding;
        ui.Caption(new Vector2(x, y + Row / 2), "Conveyors");
        var close = new RectangleF(panel.Right - ui.Px(4) - Row, panel.Y + ui.Px(4), Row, Row);
        if (ui.ToolButton(close, Icon.Close, false, ui.IsHovered(close) ? CloseTooltip : null, new Vector2(close.X, close.Bottom + ui.Px(6)), accent: false))
            Config.Current.GridOverlay = GridOverlay.None;
        y += Row;

        if (networks == null || networks.Blocks == 0)
        {
            Text(x, y, focus.Grid == null ? "Focus a grid to see its conveyors" : "No blocks with conveyor ports", Theme.TextDim);
            return;
        }

        Text(x, y, $"{Counts.Networks(networks.Networks)} in {Counts.Blocks(networks.Blocks)}", Theme.TextDim);
        y += Row + ui.Px(6);
        foreach (var (text, symbol) in Keys)
        {
            symbol(this, new Vector2(x + SymbolWidth / 2, y + Row / 2));
            Text(x + SymbolWidth + ui.Px(6), y, text, Theme.Text);
            y += Row;
        }

        if (networks.Powered < networks.GridCount)
            Text(x, y, networks.GridCount == 1 ? "The grid has no power" : networks.Powered == 0 ? "The grids have no power" : "Some of the grids have no power", Theme.Warning);
    }

    /// <summary>Wide enough for the longest key, so the panel keeps its width as the counts change.</summary>
    private float Width(float padding)
    {
        var text = ui.MeasureText("Focus a grid to see its conveyors").X;
        foreach (var (key, _) in Keys)
            text = Math.Max(text, SymbolWidth + ui.Px(6) + ui.MeasureText(key).X);
        return (float)Math.Ceiling(text + 2 * padding + ui.Px(4));
    }

    private void Text(float x, float y, string text, Color color) =>
        ui.Label(new Vector2(x, y + Row / 2), text, color, MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_CENTER);

    private void DrawNetworkColors(Vector2 center)
    {
        var size = ui.Px(5);
        var colors = ConveyorNetworks.NetworkColors;
        var left = center.X - (colors.Length * size + (colors.Length - 1) * ui.Px(1)) / 2;
        for (var i = 0; i < colors.Length; i++)
            ui.Fill(new RectangleF(left + i * (size + ui.Px(1)), center.Y - ui.Px(4), size, ui.Px(8)), colors[i]);
    }

    private void DrawLineSymbol(Vector2 center, Color color)
    {
        var from = center - new Vector2(ui.Px(16), 0);
        var to = center + new Vector2(ui.Px(16), 0);
        OverlaySprites.LineShadow(ui, from, to, ui.Px(14));
        ui.Line(from, to, color, Math.Max(2f, ui.Px(2.2f)));
    }

    private void DrawDotSymbol(Vector2 center, Color color)
    {
        OverlaySprites.DotShadow(ui, center, ui.Px(24));
        OverlaySprites.Dot(ui, center, ui.Px(7), color);
    }

    private void DrawBoxSymbol(Vector2 center)
    {
        var size = ui.Px(11);
        ui.Fill(new RectangleF(center.X - size / 2, center.Y - size / 2, size, size), Theme.Fade(ConveyorNetworks.NetworkColors[0], ConveyorOverlay.BoxOpacity));
    }

    private void DrawArrowSymbol(Vector2 center)
    {
        var half = new Vector2(ui.Px(9), 0);
        OverlaySprites.ArrowShadow(ui, center - half, center + half, ui.Px(18));
        OverlaySprites.Arrow(ui, center - half, center + half, ui.Px(18), ConveyorNetworks.NetworkColors[0]);
    }
}
