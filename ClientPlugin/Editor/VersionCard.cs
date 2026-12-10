using ClientPlugin.UI;
using VRage.Input;
using VRage.Utils;
using VRageMath;

namespace ClientPlugin.Editor;

/// <summary>
/// A small card at the bottom right of the editor with the plugin's name and version, which opens the changelog. While
/// the changelog is unread, a NEW tag leads it and a band of light crosses it now and then.
/// </summary>
public static class VersionCard
{
    private static readonly string Text = $"{Plugin.Name} v{Changelog.CurrentVersion}";
    private const string New = "NEW";
    private const string Hint = "What's new in Drydock";
    private static readonly Color SweepColor = Theme.Fade(Theme.Accent, 0.22f);

    private static float Padding(Ui ui) => ui.Px(8);
    private static float ChipGap(Ui ui) => ui.Px(6);

    /// <summary>Where the card goes: the bottom right corner, inside the margin.</summary>
    public static RectangleF Area(Ui ui, float margin)
    {
        var width = ui.MeasureText(Text, Theme.SmallTextScale).X + 2 * Padding(ui);
        if (Changelog.IsUnread)
            width += ui.ChipWidth(New) + ChipGap(ui);
        var height = ui.Px(22);
        return new RectangleF(ui.Screen.Right - margin - width, ui.Screen.Bottom - margin - height, width, height);
    }

    /// <summary>Draws the card, with the band of light <paramref name="sweep"/> of the way across (0 for none). Returns true when clicked.</summary>
    public static bool Draw(Ui ui, float margin, float sweep)
    {
        var rect = Area(ui, margin);
        var hovered = ui.IsHovered(rect);
        ui.Panel(rect, hovered ? Theme.ButtonHover : Theme.Panel);
        if (hovered)
        {
            // Above the card, as next to the mouse it would cover the card
            ui.Outline(rect, Theme.BorderHover);
            var hintSize = Tooltip.PlainSize(ui, Hint);
            ui.Hint(Hint, new Vector2(rect.Right - hintSize.X, rect.Y - ui.Px(4) - hintSize.Y));
        }

        var x = rect.X + Padding(ui);
        if (Changelog.IsUnread)
            x += ui.Chip(new Vector2(x, rect.Center.Y), New, Theme.Accent) + ChipGap(ui);

        // The font's line box has more room above the letters than below, so centring it leaves them low
        ui.Label(new Vector2(x, rect.Center.Y - ui.Px(1)), Text, hovered ? Theme.TextBright : Theme.TextDim,
            MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_CENTER, scale: Theme.SmallTextScale);

        if (Changelog.IsUnread)
            ui.Sweep(rect, sweep, SweepColor);

        return hovered && MyInput.Static.IsNewLeftMousePressed();
    }
}
