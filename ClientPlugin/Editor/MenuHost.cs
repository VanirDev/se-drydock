using System.Collections.Generic;
using ClientPlugin.UI;
using VRage.Input;
using VRageMath;

namespace ClientPlugin.Editor;

/// <summary>A dropdown menu of the top bar.</summary>
public interface IBarMenu
{
    /// <summary>The menu's width, in pixels at 1080p.</summary>
    float Width { get; }

    /// <summary>
    /// Adds the menu's rows, as it opens and whenever <see cref="Outdated"/>. A row of controls is
    /// <paramref name="rowHeight"/> high.
    /// </summary>
    void Build(RowList rows, float rowHeight);

    /// <summary>What the menu shows changed since the last <see cref="Build"/>, so its rows no longer fit.</summary>
    bool Outdated { get; }
}

/// <summary>
/// Draws the top bar's open menu in a popup next to its button (<see cref="TopBar.MenuPosition"/>), sized to its rows.
/// A click outside the menu and its button closes it.
/// </summary>
public sealed class MenuHost
{
    private readonly Ui ui;
    private readonly TopBar bar;
    private readonly Dictionary<TopBarItem, IBarMenu> menus;
    private readonly RowList rows = new RowList();
    private TopBarItem? built;
    private float builtScale;

    public MenuHost(Ui ui, TopBar bar, Dictionary<TopBarItem, IBarMenu> menus)
    {
        this.ui = ui;
        this.bar = bar;
        this.menus = menus;
    }

    public void Draw()
    {
        if (bar.OpenMenu is not { } item || !menus.TryGetValue(item, out var menu) || bar.ButtonOf(item) is not { } anchor)
        {
            built = null;
            return;
        }

        if (built != item || builtScale != ui.Scale || menu.Outdated)
        {
            rows.Clear();
            menu.Build(rows, ui.Px(26));
            built = item;
            builtScale = ui.Scale;
        }

        var padding = ui.Px(8);
        var height = 2 * padding + rows.Height;
        var width = ui.Px(menu.Width);
        var position = bar.MenuPosition(anchor, new Vector2(width, height));
        var rect = new RectangleF(position.X, position.Y, width, height);

        var clickedOutside = MyInput.Static.IsNewLeftMousePressed() && ui.HasMouse && !rect.Contains(ui.Mouse) && !anchor.Contains(ui.Mouse);

        using (ui.Popup(rect))
        {
            rows.Draw(new RectangleF(rect.X + padding, rect.Y + padding, rect.Width - 2 * padding, rect.Height - 2 * padding));
        }

        if (clickedOutside)
            bar.CloseMenu();
    }
}
