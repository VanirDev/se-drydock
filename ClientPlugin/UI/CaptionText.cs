using System.Collections.Generic;
using System.Text;
using Sandbox.ModAPI;
using VRage.Utils;
using VRageMath;

namespace ClientPlugin.UI;

/// <summary>
/// Section labels: small, upper case and letter spaced. The game draws text without letter spacing, so a caption is
/// drawn a character at a time, with the widths of the characters measured once per screen size.
/// </summary>
internal sealed class CaptionText
{
    private const int MaxCachedTexts = 256;

    private readonly Ui ui;
    private readonly StringBuilder measureBuffer = new StringBuilder();
    private readonly Dictionary<char, float> charWidths = new Dictionary<char, float>();
    private float charWidthsScreenHeight;
    private static readonly Dictionary<char, string> CharStrings = new Dictionary<char, string>();
    private static readonly Dictionary<string, string> UpperCase = new Dictionary<string, string>();

    public CaptionText(Ui ui)
    {
        this.ui = ui;
    }

    private float Tracking => ui.Px(1.4f);

    /// <summary>The caption, dim unless coloured, cut short with dots past <paramref name="maxWidth"/>. Returns its width.</summary>
    public float Draw(Vector2 position, string text, Color? color, MyGuiDrawAlignEnum align, float maxWidth)
    {
        if (string.IsNullOrEmpty(text))
            return 0;

        text = Upper(text);
        var width = Width(text);
        var shown = text.Length;
        if (width > maxWidth)
        {
            var dots = Width("...");
            width = dots;
            for (shown = 0; shown < text.Length; shown++)
            {
                var next = CharWidth(text[shown]) + Tracking;
                if (width + next > maxWidth)
                    break;
                width += next;
            }
        }

        var x = position.X;
        var vertical = MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_CENTER;
        switch (align)
        {
            case MyGuiDrawAlignEnum.HORISONTAL_CENTER_AND_VERTICAL_TOP:
            case MyGuiDrawAlignEnum.HORISONTAL_CENTER_AND_VERTICAL_CENTER:
            case MyGuiDrawAlignEnum.HORISONTAL_CENTER_AND_VERTICAL_BOTTOM:
                x -= width / 2;
                break;
            case MyGuiDrawAlignEnum.HORISONTAL_RIGHT_AND_VERTICAL_TOP:
            case MyGuiDrawAlignEnum.HORISONTAL_RIGHT_AND_VERTICAL_CENTER:
            case MyGuiDrawAlignEnum.HORISONTAL_RIGHT_AND_VERTICAL_BOTTOM:
                x -= width;
                break;
        }

        switch (align)
        {
            case MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP:
            case MyGuiDrawAlignEnum.HORISONTAL_CENTER_AND_VERTICAL_TOP:
            case MyGuiDrawAlignEnum.HORISONTAL_RIGHT_AND_VERTICAL_TOP:
                vertical = MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP;
                break;
            case MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_BOTTOM:
            case MyGuiDrawAlignEnum.HORISONTAL_CENTER_AND_VERTICAL_BOTTOM:
            case MyGuiDrawAlignEnum.HORISONTAL_RIGHT_AND_VERTICAL_BOTTOM:
                vertical = MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_BOTTOM;
                break;
        }

        var tint = color ?? Theme.TextDim;
        for (var i = 0; i < shown; i++)
        {
            MyScreenSpaceText.DrawPixels(Theme.Font, CharString(text[i]), new Vector2(x, position.Y), Theme.CaptionScale, tint, vertical, float.PositiveInfinity);
            x += CharWidth(text[i]) + Tracking;
        }

        if (shown < text.Length)
            MyScreenSpaceText.DrawPixels(Theme.Font, "...", new Vector2(x, position.Y), Theme.CaptionScale, tint, vertical, float.PositiveInfinity);

        return width;
    }

    public float Width(string text)
    {
        if (string.IsNullOrEmpty(text))
            return 0;

        var width = 0f;
        foreach (var c in Upper(text))
            width += CharWidth(c);
        return width + (text.Length - 1) * Tracking;
    }

    private float CharWidth(char c)
    {
        if (charWidthsScreenHeight != ui.Screen.Height)
        {
            charWidths.Clear();
            charWidthsScreenHeight = ui.Screen.Height;
        }

        if (charWidths.TryGetValue(c, out var width))
            return width;

        measureBuffer.Clear().Append(c);
        width = MyScreenSpaceText.MeasurePixels(Theme.Font, measureBuffer, Theme.CaptionScale).X;
        charWidths[c] = width;
        return width;
    }

    private static string CharString(char c)
    {
        if (!CharStrings.TryGetValue(c, out var text))
            CharStrings[c] = text = c.ToString();
        return text;
    }

    private static string Upper(string text)
    {
        if (UpperCase.TryGetValue(text, out var upper))
            return upper;

        if (UpperCase.Count >= MaxCachedTexts)
            UpperCase.Clear();
        return UpperCase[text] = text.ToUpperInvariant();
    }
}
