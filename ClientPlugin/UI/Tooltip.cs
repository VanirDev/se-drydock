using System;
using System.Collections.Generic;
using VRage.Utils;
using VRageMath;

namespace ClientPlugin.UI;

/// <summary>
/// A tooltip: one line of text, or a titled one with its shortcut and rows of a key and what it does. A row with no
/// key is a line of description. Rows can have a value, lined up at the right, and <see cref="Lines"/> go under the
/// rows in their own colours.
/// </summary>
public sealed class Tooltip
{
    private readonly (string Key, string Action, string Value)[] rows;

    public Tooltip(string title, string shortcut = null, params (string Key, string Action)[] rows)
    {
        Title = title;
        Shortcut = shortcut;
        this.rows = Array.ConvertAll(rows, row => (row.Key, row.Action, (string)null));
    }

    public Tooltip(string title, (string Key, string Action, string Value)[] rows)
    {
        Title = title;
        this.rows = rows;
    }

    /// <summary>A plain tooltip of one line of text, so a string can stand for one.</summary>
    public static implicit operator Tooltip(string title) => title == null ? null : new Tooltip(title);

    public string Title { get; }

    public string Shortcut { get; }

    /// <summary>Lines under the rows, each in its colour, such as what stops an action.</summary>
    public List<(string Text, Color Color)> Lines { get; } = new List<(string, Color)>();

    private bool IsPlain => rows.Length == 0 && string.IsNullOrEmpty(Shortcut) && Lines.Count == 0;

    /// <summary>Draws it with its top left corner at <paramref name="at"/>, or next to the mouse, kept on the screen.</summary>
    internal void Draw(Ui ui, Vector2? at)
    {
        if (IsPlain)
            DrawPlain(ui, at);
        else
            DrawTitled(ui, at);
    }

    /// <summary>The size of a plain tooltip of this text, to place it clear of what it explains.</summary>
    public static Vector2 PlainSize(Ui ui, string text) => ui.MeasureText(text) + new Vector2(ui.Px(16), ui.Px(8));

    private void DrawPlain(Ui ui, Vector2? at)
    {
        var size = PlainSize(ui, Title);
        var position = at ?? ui.Mouse + new Vector2(ui.Px(16), ui.Px(20));
        if (position.X + size.X > ui.Screen.Right)
            position.X = ui.Screen.Right - size.X;
        if (position.Y + size.Y > ui.Screen.Bottom)
            position.Y = ui.Mouse.Y - size.Y - ui.Px(4);

        var rect = new RectangleF(position, size);
        ui.Fill(rect, Theme.Tooltip);
        ui.Outline(rect, Theme.Border);
        ui.Label(rect.Center, Title, Theme.Text, MyGuiDrawAlignEnum.HORISONTAL_CENTER_AND_VERTICAL_CENTER);
    }

    private void DrawTitled(Ui ui, Vector2? at)
    {
        var keyWidth = 0f;
        var actionWidth = 0f;
        var valueWidth = 0f;
        foreach (var (key, action, value) in rows)
        {
            keyWidth = Math.Max(keyWidth, ui.MeasureText(key).X);
            actionWidth = Math.Max(actionWidth, ui.MeasureText(action).X);
            if (!string.IsNullOrEmpty(value))
                valueWidth = Math.Max(valueWidth, ui.MeasureText(value).X);
        }

        var linesWidth = 0f;
        foreach (var (text, _) in Lines)
            linesWidth = Math.Max(linesWidth, ui.MeasureText(text).X);

        var padding = ui.Px(10);
        var columnGap = keyWidth > 0 ? ui.Px(14) : 0;
        var rowHeight = ui.Px(20);
        var shortcutWidth = string.IsNullOrEmpty(Shortcut) ? 0 : ui.CaptionWidth(Shortcut) + ui.Px(16);
        var valueGap = valueWidth > 0 ? ui.Px(14) : 0;
        var rowsWidth = keyWidth + columnGap + actionWidth + valueGap + valueWidth;
        var width = 2 * padding + Math.Max(Math.Max(ui.MeasureText(Title).X + shortcutWidth, rowsWidth), linesWidth);
        var height = 2 * padding + rowHeight + ui.Px(6) + (rows.Length + Lines.Count) * rowHeight;

        var position = at ?? ui.Mouse + new Vector2(ui.Px(18), ui.Px(14));
        if (position.X + width > ui.Screen.Right)
            position.X = at.HasValue ? ui.Screen.Right - width : ui.Mouse.X - width - ui.Px(8);
        if (position.Y + height > ui.Screen.Bottom)
            position.Y = at.HasValue ? ui.Screen.Bottom - height : Math.Max(ui.Screen.Y, ui.Mouse.Y - height - ui.Px(8));

        var rect = new RectangleF(position.X, position.Y, width, height);
        ui.Fill(rect, Theme.Tooltip);
        ui.Outline(rect, Theme.Border);

        var y = rect.Y + padding + rowHeight / 2;
        ui.Label(new Vector2(rect.X + padding, y), Title, Theme.TextBright, MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_CENTER);
        if (!string.IsNullOrEmpty(Shortcut))
            ui.Caption(new Vector2(rect.Right - padding, y), Shortcut, Theme.Accent, MyGuiDrawAlignEnum.HORISONTAL_RIGHT_AND_VERTICAL_CENTER);

        y += rowHeight + ui.Px(6);
        foreach (var (key, action, value) in rows)
        {
            ui.Label(new Vector2(rect.X + padding, y), key, Theme.Text, MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_CENTER);
            ui.Label(new Vector2(rect.X + padding + keyWidth + columnGap, y), action, Theme.TextDim, MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_CENTER);
            if (!string.IsNullOrEmpty(value))
                ui.Label(new Vector2(rect.Right - padding, y), value, Theme.TextDim, MyGuiDrawAlignEnum.HORISONTAL_RIGHT_AND_VERTICAL_CENTER);
            y += rowHeight;
        }

        foreach (var (text, color) in Lines)
        {
            ui.Label(new Vector2(rect.X + padding, y), text, color, MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_CENTER);
            y += rowHeight;
        }
    }
}
