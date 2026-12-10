using System;
using System.Collections.Generic;
using System.Text;
using VRage.Input;
using VRage.Utils;
using VRageMath;

namespace ClientPlugin.UI;

/// <summary>How a run of <see cref="RichText"/> is drawn.</summary>
public enum TextStyle
{
    Plain,

    /// <summary>
    /// <c>**strong**</c>: brighter, and drawn twice a pixel apart, as the game's font has no bold. It has no italic either, so
    /// <c>*emphasis*</c> stays plain.
    /// </summary>
    Strong,

    /// <summary><c>`code`</c>: in the accent colour on a faint box.</summary>
    Code,

    /// <summary><c>[text](url)</c> or <c>&lt;url&gt;</c>: in the accent colour, underlined under the cursor, opened on click.</summary>
    Link,
}

/// <summary>The colours of a <see cref="RichText"/>'s styles.</summary>
public readonly struct TextColors
{
    public readonly Color Plain;
    public readonly Color Strong;
    public readonly Color Code;
    public readonly Color Link;

    public TextColors(Color plain, Color strong, Color code, Color link)
    {
        Plain = plain;
        Strong = strong;
        Code = code;
        Link = link;
    }

    public Color Of(TextStyle style) => style switch
    {
        TextStyle.Strong => Strong,
        TextStyle.Code => Code,
        TextStyle.Link => Link,
        _ => Plain,
    };
}

/// <summary>
/// A paragraph of Markdown's inline formatting, wrapped to a width: <c>**strong**</c> (or <c>__strong__</c>),
/// <c>*emphasis*</c> (or <c>_emphasis_</c>, drawn plain), <c>`code`</c>, <c>[links](https://…)</c>, <c>&lt;https://…&gt;</c> and
/// backslash escapes. Anything else shows as written. Lay it out once per width and UI scale, then draw it every frame.
/// </summary>
public sealed class RichText
{
    private readonly struct Run
    {
        public readonly string Text;
        public readonly TextStyle Style;
        public readonly string Url;

        public Run(string text, TextStyle style, string url = null)
        {
            Text = text;
            Style = style;
            Url = url;
        }
    }

    /// <summary>Part of one run on one line, at its offset from the text's top left corner.</summary>
    private readonly struct Piece
    {
        public readonly string Text;
        public readonly TextStyle Style;
        public readonly string Url;
        public readonly Vector2 Offset;
        public readonly float Width;

        public Piece(string text, TextStyle style, string url, Vector2 offset, float width)
        {
            Text = text;
            Style = style;
            Url = url;
            Offset = offset;
            Width = width;
        }
    }

    private readonly List<Piece> pieces = new List<Piece>();
    private readonly float lineHeight;

    private RichText(float lineHeight)
    {
        this.lineHeight = lineHeight;
    }

    public int LineCount { get; private set; }

    public float Height => LineCount * lineHeight;

    /// <summary>The Markdown broken into lines no wider than <paramref name="width"/> (unless a word is), one <paramref name="lineHeight"/> apart.</summary>
    public static RichText Layout(Ui ui, string markdown, float width, float lineHeight)
    {
        var text = new RichText(lineHeight);
        var x = 0f;
        var line = 0;

        foreach (var run in Parse(markdown))
        {
            // Room for a code box either side, a pixel clear of the text around it, and for the second copy of bold
            var padding = run.Style == TextStyle.Code ? CodePadding(ui) + ui.Px(1) : 0f;
            var bold = run.Style == TextStyle.Strong ? BoldOffset(ui) : 0f;
            var piece = new StringBuilder();
            var pieceX = x + padding;

            void EndPiece()
            {
                var shown = piece.ToString().TrimEnd();
                if (shown.Length > 0)
                {
                    var pieceWidth = ui.MeasureText(shown).X + bold;
                    text.pieces.Add(new Piece(shown, run.Style, run.Url, new Vector2(pieceX, line * lineHeight), pieceWidth));
                }

                x = pieceX + (piece.Length > 0 ? ui.MeasureText(piece.ToString()).X + bold : 0) + padding;
                piece.Clear();
            }

            foreach (var word in Words(run.Text))
            {
                // A word that doesn't fit goes on a new line, unless the line is empty
                var candidate = piece.ToString() + word.TrimEnd();
                if (pieceX + ui.MeasureText(candidate).X + bold + padding > width && (piece.Length > 0 || x > 0))
                {
                    EndPiece();
                    line++;
                    x = 0;
                    pieceX = padding;
                    if (word.Trim().Length == 0)
                        continue;
                }

                piece.Append(word);
            }

            EndPiece();
        }

        text.LineCount = line + 1;
        return text;
    }

    /// <summary>
    /// Draws the text with its top left corner at <paramref name="topLeft"/>. A link under the cursor is underlined and
    /// shows its address, and a click on it calls <paramref name="openLink"/>.
    /// </summary>
    public void Draw(Ui ui, Vector2 topLeft, TextColors colors, Action<string> openLink)
    {
        foreach (var piece in pieces)
        {
            var color = colors.Of(piece.Style);
            var at = topLeft + piece.Offset;
            var box = new RectangleF(at.X, at.Y, piece.Width, lineHeight);
            if (piece.Style == TextStyle.Code)
            {
                var padding = CodePadding(ui);
                ui.Fill(new RectangleF(box.X - padding, box.Y + ui.Px(2), box.Width + 2 * padding, box.Height - ui.Px(3)), Theme.Pane);
            }
            else if (piece.Style == TextStyle.Link && ui.IsHovered(box))
            {
                color = Theme.TextBright;
                ui.Fill(new RectangleF(box.X, box.Bottom - ui.Px(4), box.Width, Math.Max(1f, (float)Math.Round(ui.Px(1)))), color);
                ui.Hint(piece.Url);
                if (MyInput.Static.IsNewLeftMousePressed())
                    openLink?.Invoke(piece.Url);
            }

            // The font's line box has more room above the letters than below, so centring it leaves them low
            var position = new Vector2(at.X, box.Center.Y - ui.Px(1));
            ui.Label(position, piece.Text, color, MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_CENTER);
            if (piece.Style == TextStyle.Strong)
                ui.Label(position + new Vector2(BoldOffset(ui), 0), piece.Text, color, MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_CENTER);
        }
    }

    private static float CodePadding(Ui ui) => ui.Px(3);

    private static float BoldOffset(Ui ui) => Math.Max(1f, (float)Math.Round(ui.Px(0.75f)));

    /// <summary>Each word with the spaces after it; spaces at the start come as a word of their own.</summary>
    private static IEnumerable<string> Words(string text)
    {
        var start = 0;
        for (var i = 1; i <= text.Length; i++)
        {
            if (i == text.Length || (text[i] != ' ' && text[i - 1] == ' '))
            {
                yield return text.Substring(start, i - start);
                start = i;
            }
        }
    }

    /// <summary>The inline formatting as runs of one style each.</summary>
    private static List<Run> Parse(string markdown)
    {
        var runs = new List<Run>();
        var plain = new StringBuilder();
        var strong = false;
        char? emphasis = null;

        void Flush()
        {
            if (plain.Length > 0)
                runs.Add(new Run(plain.ToString(), strong ? TextStyle.Strong : TextStyle.Plain));
            plain.Clear();
        }

        var i = 0;
        while (i < markdown.Length)
        {
            var c = markdown[i];

            if (c == '\\' && i + 1 < markdown.Length && IsEscapable(markdown[i + 1]))
            {
                plain.Append(markdown[i + 1]);
                i += 2;
                continue;
            }

            if (c == '`')
            {
                var end = markdown.IndexOf('`', i + 1);
                if (end > i + 1)
                {
                    Flush();
                    runs.Add(new Run(markdown.Substring(i + 1, end - i - 1), TextStyle.Code));
                    i = end + 1;
                    continue;
                }
            }

            if (c == '[' && TryLink(markdown, i, out var label, out var url, out var next))
            {
                Flush();
                runs.Add(new Run(label, TextStyle.Link, url));
                i = next;
                continue;
            }

            if (c == '<')
            {
                var end = markdown.IndexOf('>', i + 1);
                var inside = end > i ? markdown.Substring(i + 1, end - i - 1) : "";
                if (inside.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || inside.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                {
                    Flush();
                    runs.Add(new Run(inside, TextStyle.Link, inside));
                    i = end + 1;
                    continue;
                }
            }

            if ((c == '*' || c == '_') && i + 1 < markdown.Length && markdown[i + 1] == c
                && (strong || markdown.IndexOf(markdown.Substring(i, 2), i + 2, StringComparison.Ordinal) > i + 2))
            {
                Flush();
                strong = !strong;
                i += 2;
                continue;
            }

            // Emphasis markers are dropped: one opens before a word and closes after it, so an underscore inside a
            // word (snake_case) or a lone star stays
            if (c == '*' || c == '_')
            {
                var afterWord = i > 0 && char.IsLetterOrDigit(markdown[i - 1]);
                var afterSpace = i == 0 || char.IsWhiteSpace(markdown[i - 1]);
                var beforeWord = i + 1 < markdown.Length && char.IsLetterOrDigit(markdown[i + 1]);
                if (emphasis == c && !afterSpace && !beforeWord)
                {
                    emphasis = null;
                    i++;
                    continue;
                }

                if (emphasis == null && beforeWord && !afterWord && HasCloser(markdown, i, c))
                {
                    emphasis = c;
                    i++;
                    continue;
                }
            }

            plain.Append(c);
            i++;
        }

        Flush();
        return runs;
    }

    /// <summary>A marker after <paramref name="opener"/> that closes it: after a non-space, not before a word.</summary>
    private static bool HasCloser(string text, int opener, char marker)
    {
        for (var i = opener + 2; i < text.Length; i++)
        {
            if (text[i] == marker && !char.IsWhiteSpace(text[i - 1]) && (i + 1 == text.Length || !char.IsLetterOrDigit(text[i + 1])))
                return true;
        }

        return false;
    }

    private static bool IsEscapable(char c) => "\\`*_{}[]()<>#+-.!|".IndexOf(c) >= 0;

    /// <summary>A <c>[label](url)</c> starting at <paramref name="start"/>.</summary>
    private static bool TryLink(string text, int start, out string label, out string url, out int next)
    {
        label = url = null;
        next = start;
        var close = text.IndexOf("](", start, StringComparison.Ordinal);
        if (close < 0 || text.IndexOf('\n', start, close - start) >= 0)
            return false;

        var end = text.IndexOf(')', close + 2);
        if (end < 0)
            return false;

        label = text.Substring(start + 1, close - start - 1);
        url = text.Substring(close + 2, end - close - 2).Trim();
        next = end + 1;
        return label.Length > 0 && url.Length > 0;
    }
}
