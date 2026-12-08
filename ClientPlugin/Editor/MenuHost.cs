using System;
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

    /// <summary>The rows the menu needs.</summary>
    int Rows { get; }

    /// <summary>The extra space between the menu's groups of rows, in pixels at 1080p.</summary>
    float Spacing { get; }

    void Draw(RectangleF area, float rowHeight);
}

/// <summary>Draws the top bar's open menu in a popup under its button. A click outside the menu and its button closes it.</summary>
public sealed class MenuHost
{
    private readonly Ui ui;
    private readonly EditorLayout layout;
    private readonly TopBar bar;
    private readonly Dictionary<TopBarItem, IBarMenu> menus;

    public MenuHost(Ui ui, EditorLayout layout, TopBar bar, Dictionary<TopBarItem, IBarMenu> menus)
    {
        this.ui = ui;
        this.layout = layout;
        this.bar = bar;
        this.menus = menus;
    }

    public void Draw()
    {
        if (bar.OpenMenu is not { } item || !menus.TryGetValue(item, out var menu) || bar.ButtonOf(item) is not { } anchor)
            return;

        var rowHeight = ui.Px(26);
        var padding = ui.Px(8);
        var height = 2 * padding + menu.Rows * rowHeight + ui.Px(menu.Spacing);
        var width = ui.Px(menu.Width);
        var left = MathHelper.Clamp(anchor.X, ui.Screen.X + layout.Margin, Math.Max(ui.Screen.X + layout.Margin, ui.Screen.Right - layout.Margin - width));
        var rect = new RectangleF(left, bar.Area.Bottom + layout.Gap, width, height);

        var clickedOutside = MyInput.Static.IsNewLeftMousePressed() && ui.HasMouse && !rect.Contains(ui.Mouse) && !anchor.Contains(ui.Mouse);

        using (ui.Popup(rect))
        {
            var inner = new RectangleF(rect.X + padding, rect.Y + padding, rect.Width - 2 * padding, rect.Height - 2 * padding);
            menu.Draw(inner, rowHeight);
        }

        if (clickedOutside)
            bar.CloseMenu();
    }
}
