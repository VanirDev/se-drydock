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
    GridsPanel,
    Build,
    Select,
    Move,
    Rotate,
    Paint,
    Undo,
    Redo,
    Symmetry,
    View,
    Overlays,
    Scene,
    Color,
    Settings,
    Close,
}

/// <summary>Where the top bar goes (<see cref="Config.TopBarPosition"/>).</summary>
public enum TopBarPosition
{
    /// <summary>A row centred at the top of the screen.</summary>
    Top,

    /// <summary>A column down the left, against the side panel (or the screen's edge while it is hidden), centred vertically.</summary>
    Left,
}

/// <summary>
/// The tools and the editor's commands as a row of icons at the top of the screen (or a column at the left), and the
/// side and grids panels' toggles as tabs of their own (<see cref="EditorLayout.SideTab"/>,
/// <see cref="EditorLayout.GridsTab"/>). Symmetry, View, Overlays, Scene and Settings open their menus next to the bar
/// (<see cref="MenuHost"/>), one at a time.
/// </summary>
public sealed class TopBar
{
    private readonly Ui ui;
    private readonly EditorLayout layout;
    private readonly UndoTool undo;
    private readonly Func<bool> showsPaint;
    private readonly Func<bool> symmetryOn;
    private readonly Func<bool> overlayOn;

    // Groups of the bar, left to right
    private static readonly TopBarItem[][] Groups =
    {
        new[] { TopBarItem.Build, TopBarItem.Select, TopBarItem.Move, TopBarItem.Rotate, TopBarItem.Paint },
        new[] { TopBarItem.Undo, TopBarItem.Redo },
        new[] { TopBarItem.Symmetry, TopBarItem.View, TopBarItem.Overlays, TopBarItem.Scene },
        new[] { TopBarItem.Color },
        new[] { TopBarItem.Settings, TopBarItem.Close },
    };

    private static readonly Dictionary<TopBarItem, Tooltip> Tooltips = new Dictionary<TopBarItem, Tooltip>
    {
        [TopBarItem.Build] = new Tooltip("Build", null, ("Click", "re-equips the last block used"), ("1-9", "a toolbar slot"), ("Enter", "search the palette"), ("LMB", "place"), ("RMB", "remove"),
            ("Ctrl + drag", "a line"), ("Ctrl + Shift + drag", "a plane"), ("Ctrl + wheel", "variant"), ("PgUp-Del", "turn the block"),
            ("Alt + click", "take the block under the cursor"), ("Alt + drag", "put it on a toolbar slot"), ("Esc", "put it away")),
        [TopBarItem.Select] = new Tooltip("Select", "Q", ("LMB", "select"), ("Shift / Ctrl", "add / toggle"), ("Drag", "box select"), ("Face handles", "grow / shrink"),
            ("Double click", "open a subassembly"), ("Ctrl + A", "select all"), ("Ctrl + Z", "the selection before"), ("Del", "remove")),
        [TopBarItem.Move] = new Tooltip("Move", "E", ("Drag an arrow", "along an axis"), ("Drag a square", "in a plane"), ("Ctrl + drag", "an array of copies"), ("Enter", "confirm the array"), ("Esc", "cancel")),
        [TopBarItem.Rotate] = new Tooltip("Rotate", "R", ("Drag a ring", "quarter turns"), ("Ctrl + drag", "an array of copies"), ("Enter", "confirm the array"), ("Esc", "cancel")),
        [TopBarItem.Paint] = new Tooltip("Paint", "B", ("LMB", "paint, drag to keep painting"), ("Shift + wheel, [ ]", "radius"), ("Alt + click", "take a block's colour"),
            ("Ctrl + Shift + click", "paint the whole grid"), ("Esc", "back to Select")),
        [TopBarItem.Overlays] = new Tooltip("Overlays", null, ("", "Data about the grid drawn over it, such as its conveyor networks")),
        [TopBarItem.Scene] = new Tooltip("Scene", null, ("", "Backdrop, light direction, sun and ambient light")),
        [TopBarItem.Color] = new Tooltip("Colour and skin", "P", ("", "What blocks are built and painted with. Click to choose")),
        [TopBarItem.Settings] = new Tooltip("Settings", null, ("", "Where the bar goes, how the camera moves, and whether selected blocks are tinted")),
    };

    private static readonly Tooltip PaletteTooltip = new Tooltip("Block palette", "G", ("", "Shows or hides the panel at the left"),
        ("Enter", "search, Enter again takes the first block found"));

    private static readonly Tooltip PaintPanelTooltip = new Tooltip("Paint panel", "G", ("", "Shows or hides the panel at the left"));

    private static readonly Tooltip GridsPanelTooltip = new Tooltip("Grids panel", "Shift + G", ("", "Shows or hides the list of grids at the top right"));

    // Where the buttons were drawn, for the menus that open under them
    private readonly Dictionary<TopBarItem, RectangleF> buttons = new Dictionary<TopBarItem, RectangleF>();

    /// <param name="showsPaint">The side panel shows the paint panel rather than the block palette.</param>
    /// <param name="symmetryOn">Symmetry makes copies, which the Symmetry button shows with a dot.</param>
    /// <param name="overlayOn">Something in the Overlays menu is on (<see cref="OverlaysMenu.AnyOn"/>), which its button shows with a dot.</param>
    public TopBar(Ui ui, EditorLayout layout, UndoTool undo, Func<bool> showsPaint, Func<bool> symmetryOn, Func<bool> overlayOn)
    {
        this.ui = ui;
        this.layout = layout;
        this.undo = undo;
        this.showsPaint = showsPaint;
        this.symmetryOn = symmetryOn;
        this.overlayOn = overlayOn;
    }

    /// <summary>The Build button: re-equip the last block used.</summary>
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

    private float Padding => ui.Px(4);

    private float ButtonSize => Height - 2 * Padding;

    private float Separator => ui.Px(11);

    /// <summary>The bar's thickness: its height at the top, its width at the left.</summary>
    private float Height => layout.BarSize;

    /// <summary>The bar is a column at the left rather than a row at the top.</summary>
    public bool IsVertical => Config.Current.TopBarPosition == TopBarPosition.Left;

    /// <summary>The bar's length along its row or column.</summary>
    private float Length => 2 * Padding + Groups.Sum(group => group.Length) * ButtonSize + (Groups.Length - 1) * Separator;

    /// <summary>
    /// The bar. At the top: centred, moved in between the panel tabs when it would overlap them.
    /// At the left: against the side panel's right edge (the screen's edge while it is hidden), centred vertically
    /// below the panel tab.
    /// </summary>
    public RectangleF Area
    {
        get
        {
            var length = Length;
            if (IsVertical)
            {
                var x = Config.Current.ShowSidePanel ? layout.Side.Right - ui.Px(1) : ui.Screen.X + layout.Margin;
                var top = layout.SideTab.Bottom + layout.Gap;
                var bottom = ui.Screen.Bottom - layout.Margin;
                var y = bottom - top >= length ? MathHelper.Clamp(ui.Screen.Center.Y - length / 2, top, bottom - length) : top;
                return new RectangleF(x, y, Height, length);
            }

            var left = layout.SideTab.Right + layout.Gap;
            var right = layout.GridsTab.X - layout.Gap;
            var barX = right - left >= length ? MathHelper.Clamp(ui.Screen.Center.X - length / 2, left, right - length) : (left + right - length) / 2;
            return new RectangleF(barX, ui.Screen.Y + layout.Margin, length, Height);
        }
    }

    /// <summary>The part of the screen where the world shows, clear of the panels and the bar.</summary>
    public RectangleF Free
    {
        get
        {
            var bar = Area;
            if (!IsVertical)
                return layout.Free(bar.Bottom + layout.Gap);

            var free = layout.Free(ui.Screen.Y + layout.Margin);
            var left = Math.Max(free.X, bar.Right + layout.Gap);
            return new RectangleF(left, free.Y, Math.Max(0, free.Right - left), free.Height);
        }
    }

    /// <summary>Where the tool's options and the opened subassembly's path go: the top centre of the bar's side of the world.</summary>
    public Vector2 OptionsTop => IsVertical ? new Vector2(Free.Center.X, ui.Screen.Y + layout.Margin) : new Vector2(Area.Center.X, Area.Bottom + layout.Gap);

    /// <summary>Where a menu of <paramref name="size"/> opens for its button: under it at the top, to its right at the left, kept on the screen.</summary>
    public Vector2 MenuPosition(RectangleF button, Vector2 size)
    {
        var margin = layout.Margin;
        if (IsVertical)
        {
            var y = MathHelper.Clamp(button.Y, ui.Screen.Y + margin, Math.Max(ui.Screen.Y + margin, ui.Screen.Bottom - margin - size.Y));
            return new Vector2(Area.Right + layout.Gap, y);
        }

        var x = MathHelper.Clamp(button.X, ui.Screen.X + margin, Math.Max(ui.Screen.X + margin, ui.Screen.Right - margin - size.X));
        return new Vector2(x, Area.Bottom + layout.Gap);
    }

    /// <summary>Shows or hides the side panel (G).</summary>
    public void ToggleSidePanel()
    {
        Config.Current.ShowSidePanel = !Config.Current.ShowSidePanel;
        if (!Config.Current.ShowSidePanel)
            ui.ClearFocus();
    }

    /// <summary>Shows or hides the grids panel (Shift + G).</summary>
    public void ToggleGridsPanel()
    {
        Config.Current.ShowGridsPanel = !Config.Current.ShowGridsPanel;
        if (!Config.Current.ShowGridsPanel)
            ui.ClearFocus();
    }

    /// <summary>The bar and the panel tabs. Tooltips open under them.</summary>
    /// <param name="placing">A block is in hand.</param>
    /// <param name="tool">The tool chosen.</param>
    public void Draw(bool placing, EditTool tool)
    {
        var bar = Area;
        var vertical = IsVertical;
        ui.Panel(bar);

        // How far along the bar the next button goes
        var along = Padding;
        for (var g = 0; g < Groups.Length; g++)
        {
            if (g > 0)
            {
                if (vertical)
                    ui.HorizontalDivider(bar.Center.X, bar.Y + along + Separator / 2, ButtonSize - ui.Px(14));
                else
                    ui.VerticalDivider(bar.X + along + Separator / 2, bar.Center.Y, ButtonSize - ui.Px(14));
                along += Separator;
            }

            foreach (var item in Groups[g])
            {
                var rect = buttons[item] = vertical
                    ? new RectangleF(bar.X + Padding, bar.Y + along, ButtonSize, ButtonSize)
                    : new RectangleF(bar.X + along, bar.Y + Padding, ButtonSize, ButtonSize);
                along += ButtonSize;
                var active = IsActive(item, placing, tool);
                var hintAt = vertical ? new Vector2(bar.Right + layout.Gap, rect.Y) : new Vector2(rect.X, bar.Bottom + layout.Gap);
                if (ui.ToolButton(rect, IconOf(item), active, TooltipOf(item, rect, active), hintAt, accent: !IsMenu(item), accentLeft: vertical, faded: IsFaded(item)))
                    OnClick(item);
                DrawExtras(item, rect);
            }
        }

        if (DrawTab(layout.SideTab, TopBarItem.Panel))
            ToggleSidePanel();
        if (DrawTab(layout.GridsTab, TopBarItem.GridsPanel))
            ToggleGridsPanel();
    }

    /// <summary>A panel's tab: one button on a panel of its own. True if it was clicked.</summary>
    private bool DrawTab(RectangleF tab, TopBarItem item)
    {
        ui.Panel(tab);
        var button = new RectangleF(tab.X + Padding, tab.Y + Padding, ButtonSize, ButtonSize);
        return ui.ToolButton(button, IconOf(item), false, TooltipOf(item, button, false), new Vector2(tab.X, tab.Bottom + layout.Gap));
    }

    private static bool IsMenu(TopBarItem item) => item is TopBarItem.Symmetry or TopBarItem.View or TopBarItem.Overlays or TopBarItem.Scene or TopBarItem.Settings;

    /// <summary>The colour button's swatch, and the dot on the Symmetry button while symmetry is on and on the Overlays button while an overlay is.</summary>
    private void DrawExtras(TopBarItem item, RectangleF button)
    {
        if (item == TopBarItem.Color)
        {
            var size = ui.Px(16);
            var swatch = new RectangleF(button.Center.X - size / 2, button.Center.Y - size / 2, size, size);
            ui.Fill(swatch, Painter.CurrentColor);
            ui.Outline(swatch, (ui.IsHovered(button) ? Theme.TextBright : Theme.Text) * 0.8f);
        }
        else if ((item == TopBarItem.Symmetry && symmetryOn()) || (item == TopBarItem.Overlays && overlayOn()))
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
        TopBarItem.GridsPanel => Config.Current.ShowGridsPanel ? Icon.PanelRightOpen : Icon.PanelRight,
        TopBarItem.Build => Icon.Build,
        TopBarItem.Select => Icon.Select,
        TopBarItem.Move => Icon.Move,
        TopBarItem.Rotate => Icon.Rotate,
        TopBarItem.Paint => Icon.Paint,
        TopBarItem.Undo => Icon.Undo,
        TopBarItem.Redo => Icon.Redo,
        TopBarItem.Symmetry => Icon.Symmetry,
        TopBarItem.View => Icon.View,
        TopBarItem.Overlays => Icon.Overlays,
        TopBarItem.Scene => Icon.Scene,
        TopBarItem.Settings => Icon.Settings,
        TopBarItem.Close => Icon.Close,
        _ => null,
    };

    /// <summary>
    /// Buttons with nothing to do now. Only Redo: Undo with an empty history still cancels a waiting move or array.
    /// </summary>
    private bool IsFaded(TopBarItem item) => item switch
    {
        TopBarItem.Redo => !undo.CanRedo,
        _ => false,
    };

    /// <summary>The button's tooltip while the mouse is over it. A menu's button has none while its menu is open.</summary>
    private Tooltip TooltipOf(TopBarItem item, RectangleF button, bool active)
    {
        if (!ui.IsHovered(button) || (active && IsMenu(item)))
            return null;

        return item switch
        {
            TopBarItem.Panel => showsPaint() ? PaintPanelTooltip : PaletteTooltip,
            TopBarItem.GridsPanel => GridsPanelTooltip,
            TopBarItem.Undo => new Tooltip(undo.UndoHint),
            TopBarItem.Redo => new Tooltip(undo.RedoHint),
            TopBarItem.Symmetry => new Tooltip("Symmetry", MyInput.Static.GetGameControl(MyControlsSpace.USE_SYMMETRY)?.GetControlButtonName(MyGuiInputDeviceEnum.Keyboard),
                ("", "Mirror mode, the mirror planes and rotational symmetry of the grid")),
            TopBarItem.View => ViewTooltip(),
            TopBarItem.Close => new Tooltip("Close the editor", Config.Current.ToggleEditor.ToString(), ("", "Back to the character. Esc opens the pause menu")),
            _ => Tooltips[item],
        };
    }

    /// <summary>The View tooltip, with the mouse buttons of the chosen camera controls.</summary>
    private static Tooltip ViewTooltip()
    {
        var (orbit, pan) = CameraControls.MouseHints(Config.Current.CameraScheme);
        return new Tooltip("View", null, ("F", "frame the grid"), ("Numpad 1 / 3 / 7", "front, right, top"), ("Ctrl + numpad", "the opposite side"),
            ("Numpad 5", "isometric"), (orbit, "orbit"), (pan, "pan"), ("Wheel", "zoom"), ("W A S D", "move the pivot"), ("Space / C", "move it up / down"),
            ("Shift", "move faster"));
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
            case TopBarItem.Overlays:
            case TopBarItem.Scene:
            case TopBarItem.Settings:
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
