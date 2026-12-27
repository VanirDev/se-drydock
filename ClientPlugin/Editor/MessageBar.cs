using System;
using ClientPlugin.UI;
using VRage.Utils;
using VRageMath;

namespace ClientPlugin.Editor;

/// <summary>
/// The editor's short messages, since the game's HUD notifications are not drawn under it: one at a time, centred
/// over the toolbar, with a bar in its colour, fading out at the end.
/// </summary>
public sealed class MessageBar
{
    private string message;
    private Color color;
    private int until;

    /// <summary>The top of the space the message takes, whether one is shown or not. Set by <see cref="Draw"/>.</summary>
    public float Top { get; private set; }

    public void Show(string text, Color color, int milliseconds = 2500)
    {
        message = text;
        this.color = color;
        until = Now + milliseconds;
    }

    /// <summary>Adds <paramref name="text"/> after the message shown, or shows it alone when none is.</summary>
    public void Append(string text, Color color, int milliseconds = 2500)
    {
        Show(message != null && until > Now ? $"{message}. {text}" : text, color, milliseconds);
    }

    /// <summary>The message, if one is shown, with its bottom centre at <paramref name="bottomCenter"/>.</summary>
    public void Draw(Ui ui, Vector2 bottomCenter)
    {
        Top = bottomCenter.Y - ui.LineHeight - ui.Px(12);
        var remaining = until - Now;
        if (message == null || remaining <= 0)
            return;

        DrawLine(ui, message, color, bottomCenter, Math.Min(1f, remaining / 500f));
    }

    /// <summary>
    /// A line of text that looks like a message, with its bottom centre at <paramref name="bottomCenter"/> and a bar
    /// in <paramref name="color"/>. Returns its top.
    /// </summary>
    public static float DrawLine(Ui ui, string text, Color color, Vector2 bottomCenter, float alpha = 1f)
    {
        var size = ui.MeasureText(text) + new Vector2(ui.Px(28), ui.Px(12));
        var rect = new RectangleF(bottomCenter.X - size.X / 2, bottomCenter.Y - size.Y, size.X, size.Y);
        ui.Fill(rect, Theme.Tooltip * alpha);
        ui.Outline(rect, Theme.Border * alpha);
        ui.Fill(new RectangleF(rect.X, rect.Y, ui.Px(3), rect.Height), color * alpha);
        ui.Label(new Vector2(rect.Center.X + ui.Px(2), rect.Center.Y), text, Theme.Text * alpha, MyGuiDrawAlignEnum.HORISONTAL_CENTER_AND_VERTICAL_CENTER);
        return rect.Y;
    }

    private static int Now => Sandbox.MySandboxGame.TotalGamePlayTimeInMilliseconds;
}
