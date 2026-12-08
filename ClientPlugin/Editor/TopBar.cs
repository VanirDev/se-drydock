using System;
using System.Collections.Generic;
using System.Linq;
using ClientPlugin.UI;
using Sandbox.Game;
using VRage.Input;
using VRageMath;

namespace ClientPlugin.Editor;

public enum TopBarItem
{
    Panel,
    Build,
    Select,
    Move,
    Rotate,
    Paint,
    Undo,
    Redo,
    Symmetry,
    View,
    Scene,
    Color,
    Close,
}

/// <summary>
/// The tools and the editor's commands as a row of icons at the top of the screen, and the side panel's toggle as a
/// tab of its own. Symmetry, View and Scene open their menus under the bar (<see cref="MenuHost"/>), one at a time.
/// </summary>
public sealed class TopBar
{
    private readonly Ui ui;
    private readonly EditorLayout layout;
    private readonly UndoTool undo;
    private readonly Func<bool> showsPaint;
    private readonly Func<bool> symmetryOn;

    // Groups of the bar, left to right
    private static readonly TopBarItem[][] Groups =
    {
        new[] { TopBarItem.Build, TopBarItem.Select, TopBarItem.Move, TopBarItem.Rotate, TopBarItem.Paint },
        new[] { TopBarItem.Undo, TopBarItem.Redo },
        new[] { TopBarItem.Symmetry, TopBarItem.View, TopBarItem.Scene },
        new[] { TopBarItem.Color },
        new[] { TopBarItem.Close },
    };

    private static readonly Dictionary<TopBarItem, Tooltip> Tooltips = new Dictionary<TopBarItem, Tooltip>
    {
        [TopBarItem.Build] = new Tooltip("Build", null, ("Click", "the last block in hand again"), ("1-9", "a toolbar slot"), ("LMB", "place"), ("RMB", "remove"),
            ("Ctrl + drag", "a line"), ("Ctrl + Shift + drag", "a plane"), ("Ctrl + wheel", "variant"), ("PgUp-Del", "turn the block"), ("Esc", "put it away")),
        [TopBarItem.Select] = new Tooltip("Select", "Q", ("LMB", "select"), ("Shift / Ctrl", "add / toggle"), ("Drag", "box select"), ("Face handles", "grow / shrink"),
            ("Double click", "open a subassembly"), ("Ctrl + A", "select all"), ("Del", "remove")),
        [TopBarItem.Move] = new Tooltip("Move", "W", ("Drag an arrow", "along an axis"), ("Drag a square", "in a plane"), ("Esc", "cancel")),
        [TopBarItem.Rotate] = new Tooltip("Rotate", "E", ("Drag a ring", "quarter turns"), ("Esc", "cancel")),
        [TopBarItem.Paint] = new Tooltip("Paint", "B", ("LMB", "paint, drag to keep painting"), ("Shift + wheel, [ ]", "radius"), ("Alt + click", "take a block's colour"),
            ("Esc", "back to Select")),
        [TopBarItem.View] = new Tooltip("View", null, ("F", "frame the grid"), ("Numpad 1 / 3 / 7", "front, right, top"), ("Ctrl + numpad", "the opposite side"),
            ("Numpad 5", "isometric"), ("MMB drag", "orbit"), ("Shift + MMB drag", "pan"), ("Wheel", "zoom")),
        [TopBarItem.Scene] = new Tooltip("Scene", null, ("", "Backdrop, light direction and ambient light")),
        [TopBarItem.Color] = new Tooltip("Colour and skin", "P", ("", "What blocks are built and painted with. Click to choose")),
        [TopBarItem.Close] = new Tooltip("Close the editor", "Esc", ("", "Back to the character")),
    };

    private static readonly Tooltip PaletteTooltip = new Tooltip("Block palette", "G", ("", "Shows or hides the panel at the left"));

    private static readonly Tooltip PaintPanelTooltip = new Tooltip("Paint panel", "G", ("", "Shows or hides the panel at the left"));

    // Where the buttons were drawn, for the menus that open under them
    private readonly Dictionary<TopBarItem, RectangleF> buttons = new Dictionary<TopBarItem, RectangleF>();

    /// <param name="showsPaint">The side panel shows the paint panel rather than the block palette.</param>
    /// <param name="symmetryOn">Symmetry makes copies, which the Symmetry button shows with a dot.</param>
    public TopBar(Ui ui, EditorLayout layout, UndoTool undo, Func<bool> showsPaint, Func<bool> symmetryOn)
    {
        this.ui = ui;
        this.layout = layout;
        this.undo = undo;
        this.showsPaint = showsPaint;
        this.symmetryOn = symmetryOn;
    }

    /// <summary>The Build button: take the last block again.</summary>
    public event Action BuildClicked;

    /// <summary>One of the tool buttons.</summary>
    public event Action<EditTool> ToolClicked;

    public event Action CloseClicked;

    /// <summary>The button whose menu is open, if one is.</summary>
    public TopBarItem? OpenMenu { get; private set; }

    /// <summary>Closes the open menu. False if none was open.</summary>
    public bool CloseMenu()
    {
        var wasOpen = OpenMenu != null;
        OpenMenu = null;
        return wasOpen;
    }

    /// <summary>Where the button was last drawn.</summary>
    public RectangleF? ButtonOf(TopBarItem item) => buttons.TryGetValue(item, out var rect) ? rect : null;

    private float ButtonSize => ui.Px(38);

    private float Padding => ui.Px(4);

    private float Separator => ui.Px(11);

    private float Height => ButtonSize + 2 * Padding;

    /// <summary>
    /// The side panel's toggle: a tab on the outside of the panel's top right corner, or at the top left of the
    /// screen while the panel is hidden.
    /// </summary>
    private RectangleF TabArea =>
        Config.Current.ShowSidePanel
            ? new RectangleF(layout.Side.Right - ui.Px(1), layout.Side.Y, Height, Height)
            : new RectangleF(ui.Screen.X + layout.Margin, ui.Screen.Y + layout.Margin, Height, Height);

    /// <summary>The bar: centred at the top of the screen, moved in between the panel tab and the right column when it would overlap them.</summary>
    public RectangleF Area
    {
        get
        {
            var width = 2 * Padding + Groups.Sum(group => group.Length) * ButtonSize + (Groups.Length - 1) * Separator;
            var left = TabArea.Right + layout.Gap;
            var right = layout.RightColumn - layout.Gap;
            var x = right - left >= width ? MathHelper.Clamp(ui.Screen.Center.X - width / 2, left, right - width) : (left + right - width) / 2;
            return new RectangleF(x, ui.Screen.Y + layout.Margin, width, Height);
        }
    }

    /// <summary>Shows or hides the side panel (G).</summary>
    public void ToggleSidePanel()
    {
        Config.Current.ShowSidePanel = !Config.Current.ShowSidePanel;
        if (!Config.Current.ShowSidePanel)
            ui.ClearFocus();
    }

    /// <summary>The bar and the panel tab. Tooltips open under them.</summary>
    /// <param name="placing">A block is in hand.</param>
    /// <param name="tool">The tool chosen.</param>
    public void Draw(bool placing, EditTool tool)
    {
        var bar = Area;
        ui.Panel(bar);

        var x = bar.X + Padding;
        for (var g = 0; g < Groups.Length; g++)
        {
            if (g > 0)
            {
                ui.VerticalDivider(x + Separator / 2, bar.Center.Y, ButtonSize - ui.Px(14));
                x += Separator;
            }

            foreach (var item in Groups[g])
            {
                var rect = buttons[item] = new RectangleF(x, bar.Y + Padding, ButtonSize, ButtonSize);
                x += ButtonSize;
                var active = IsActive(item, placing, tool);
                if (ui.ToolButton(rect, IconOf(item), active, TooltipOf(item, rect, active), new Vector2(rect.X, bar.Bottom + layout.Gap), accent: !IsMenu(item)))
                    OnClick(item);
                DrawExtras(item, rect);
            }
        }

        var tab = TabArea;
        ui.Panel(tab);
        var tabButton = new RectangleF(tab.X + Padding, tab.Y + Padding, ButtonSize, ButtonSize);
        if (ui.ToolButton(tabButton, IconOf(TopBarItem.Panel), false, TooltipOf(TopBarItem.Panel, tabButton, false), new Vector2(tab.X, tab.Bottom + layout.Gap)))
            ToggleSidePanel();
    }

    private static bool IsMenu(TopBarItem item) => item is TopBarItem.Symmetry or TopBarItem.View or TopBarItem.Scene;

    /// <summary>The colour button's swatch, and the dot on the Symmetry button while symmetry is on.</summary>
    private void DrawExtras(TopBarItem item, RectangleF button)
    {
        if (item == TopBarItem.Color)
        {
            var size = ui.Px(16);
            var swatch = new RectangleF(button.Center.X - size / 2, button.Center.Y - size / 2, size, size);
            ui.Fill(swatch, Painter.CurrentColor);
            ui.Outline(swatch, (ui.IsHovered(button) ? Theme.TextBright : Theme.Text) * 0.8f);
        }
        else if (item == TopBarItem.Symmetry && symmetryOn())
        {
            ui.Fill(new RectangleF(button.Right - ui.Px(9), button.Y + ui.Px(5), ui.Px(4), ui.Px(4)), Theme.Accent);
        }
    }

    private bool IsActive(TopBarItem item, bool placing, EditTool tool) => item switch
    {
        TopBarItem.Build => placing,
        TopBarItem.Select => !placing && tool == EditTool.Select,
        TopBarItem.Move => !placing && tool == EditTool.Move,
        TopBarItem.Rotate => !placing && tool == EditTool.Rotate,
        TopBarItem.Paint => !placing && tool == EditTool.Paint,
        _ => IsMenu(item) && OpenMenu == item,
    };

    private static Icon? IconOf(TopBarItem item) => item switch
    {
        TopBarItem.Panel => Config.Current.ShowSidePanel ? Icon.PanelOpen : Icon.Panel,
        TopBarItem.Build => Icon.Build,
        TopBarItem.Select => Icon.Select,
        TopBarItem.Move => Icon.Move,
        TopBarItem.Rotate => Icon.Rotate,
        TopBarItem.Paint => Icon.Paint,
        TopBarItem.Undo => Icon.Undo,
        TopBarItem.Redo => Icon.Redo,
        TopBarItem.Symmetry => Icon.Symmetry,
        TopBarItem.View => Icon.View,
        TopBarItem.Scene => Icon.Scene,
        TopBarItem.Close => Icon.Close,
        _ => null,
    };

    /// <summary>The button's tooltip while the mouse is over it. A menu's button has none while its menu is open.</summary>
    private Tooltip TooltipOf(TopBarItem item, RectangleF button, bool active)
    {
        if (!ui.IsHovered(button) || (active && IsMenu(item)))
            return null;

        return item switch
        {
            TopBarItem.Panel => showsPaint() ? PaintPanelTooltip : PaletteTooltip,
            TopBarItem.Undo => new Tooltip(undo.UndoHint),
            TopBarItem.Redo => new Tooltip(undo.RedoHint),
            TopBarItem.Symmetry => new Tooltip("Symmetry", MyInput.Static.GetGameControl(MyControlsSpace.USE_SYMMETRY)?.GetControlButtonName(MyGuiInputDeviceEnum.Keyboard),
                ("", "Mirror mode, the mirror planes and rotational symmetry of the grid")),
            _ => Tooltips[item],
        };
    }

    private void OnClick(TopBarItem item)
    {
        switch (item)
        {
            case TopBarItem.Build:
                BuildClicked?.Invoke();
                break;
            case TopBarItem.Select:
                ToolClicked?.Invoke(EditTool.Select);
                break;
            case TopBarItem.Move:
                ToolClicked?.Invoke(EditTool.Move);
                break;
            case TopBarItem.Rotate:
                ToolClicked?.Invoke(EditTool.Rotate);
                break;
            case TopBarItem.Paint:
                ToolClicked?.Invoke(EditTool.Paint);
                break;
            case TopBarItem.Undo:
                undo.Undo();
                break;
            case TopBarItem.Redo:
                undo.Redo();
                break;
            case TopBarItem.Symmetry:
            case TopBarItem.View:
            case TopBarItem.Scene:
                OpenMenu = OpenMenu == item ? null : item;
                break;
            case TopBarItem.Color:
                Painter.OpenColorPicker();
                break;
            case TopBarItem.Close:
                CloseClicked?.Invoke();
                break;
        }
    }
}
