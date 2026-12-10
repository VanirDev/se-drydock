using System;
using System.Diagnostics;
using ClientPlugin.UI;
using VRage.Input;
using VRage.Utils;
using VRageMath;

namespace ClientPlugin.Editor;

/// <summary>
/// A small card at the bottom right of the editor with the plugin's name and version, which opens the changelog. While
/// the changelog is unread, a NEW tag leads it and a band of light crosses it shortly after the editor opens, then
/// every 10 seconds. Made as the editor opens.
/// </summary>
public sealed class VersionCard
{
    private static readonly string Text = $"{Plugin.Name} v{Changelog.CurrentVersion}";
    private const string New = "NEW";
    private const string Hint = "What's new in Drydock";

    // The band of light: when it first crosses, how often after that, how long it takes, its colour at its brightest
    private const double FirstSweepMs = 1500;
    private const double SweepEveryMs = 10000;
    private const double SweepMs = 700;
    private static readonly Color SweepColor = Theme.Fade(Theme.Accent, 0.22f);

    private readonly Stopwatch sinceOpened = Stopwatch.StartNew();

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

    /// <summary>Draws the card. Returns true when it is clicked.</summary>
    public bool Draw(Ui ui, float margin)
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
            x += ui.Chip(new Vector2(x, rect.Center.Y), New, Theme.NewTag) + ChipGap(ui);

        // The font's line box has more room above the letters than below, so centring it leaves them low
        ui.Label(new Vector2(x, rect.Center.Y - ui.Px(1)), Text, hovered ? Theme.TextBright : Theme.TextDim,
            MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_CENTER, scale: Theme.SmallTextScale);

        if (SweepProgress() is { } progress)
            DrawSweep(ui, rect, progress);

        return hovered && MyInput.Static.IsNewLeftMousePressed();
    }

    /// <summary>How far across the card the band of light is, from 0 to 1, or null while none crosses it.</summary>
    private float? SweepProgress()
    {
        var sinceFirst = sinceOpened.Elapsed.TotalMilliseconds - FirstSweepMs;
        if (!Changelog.IsUnread || sinceFirst < 0)
            return null;

        var progress = sinceFirst % SweepEveryMs / SweepMs;
        return progress < 1 ? (float)progress : null;
    }

    /// <summary>
    /// The band of light <paramref name="progress"/> of the way across, as GameCore's mission lines draw it: a third of
    /// the card's width in strips, brightest in its middle, kept inside the card.
    /// </summary>
    private static void DrawSweep(Ui ui, RectangleF rect, float progress)
    {
        const int strips = 10;
        var band = rect.Width * 0.35f;
        var left = rect.X - band + (rect.Width + band) * progress;
        var strip = band / strips;

        // Neighbouring strips share their edge, on a pixel the renderer stores as a left edge (see PixelSnap), so
        // none is moved over by a pixel and leaves a dark line between them
        var right = (int)Math.Round(rect.Right);
        int Edge(float x) => Math.Min(PixelSnap.HalfCeiling((int)Math.Round(MathHelper.Clamp(x, rect.X, rect.Right))), right);
        var from = Edge(left);
        for (var i = 0; i < strips; i++)
        {
            var to = Edge(left + (i + 1) * strip);
            if (to <= from)
                continue;

            var alpha = 1f - Math.Abs((i + 0.5f) / strips * 2f - 1f);
            ui.Fill(new RectangleF(from, rect.Y, to - from, rect.Height), Theme.Fade(SweepColor, alpha));
            from = to;
        }
    }
}
