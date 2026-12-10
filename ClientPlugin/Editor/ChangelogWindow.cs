using System;
using System.Diagnostics;
using System.Globalization;
using ClientPlugin.UI;
using Sandbox.Graphics.GUI;
using VRage.Input;
using VRage.Utils;
using VRageMath;

namespace ClientPlugin.Editor;

/// <summary>
/// The changelog in a modal window over the editor, opened by clicking the <see cref="VersionCard"/>, which it draws
/// too. Esc, the close buttons or a click outside the window close it. While the changelog is unread the card's band
/// of light crosses it shortly after the editor opens, then every half minute.
/// </summary>
public sealed class ChangelogWindow
{
    private const string Url = "https://github.com/VanirDev/se-drydock";
    private const string UrlText = "github.com/VanirDev/se-drydock";

    private const double FirstSweepMs = 1500;
    private const double SweepEveryMs = 30000;
    private const double SweepMs = 700;

    private readonly Ui ui;
    private readonly Stopwatch sinceOpened = Stopwatch.StartNew();
    private readonly RowList rows = new RowList();
    private float builtScale;
    private float scroll;

    // The newest release is tagged NEW in the window when it was unread as the window opened
    private bool tagNewest;

    public ChangelogWindow(Ui ui)
    {
        this.ui = ui;
        Changelog.EditorOpened();
    }

    public bool IsOpen { get; private set; }

    /// <summary>Closes the window. False if it wasn't open.</summary>
    public bool Close()
    {
        if (!IsOpen)
            return false;

        IsOpen = false;
        return true;
    }

    /// <summary>The version card, and the window over everything else when it is open.</summary>
    public void Draw(float margin)
    {
        var sweep = (sinceOpened.Elapsed.TotalMilliseconds - FirstSweepMs) % SweepEveryMs / SweepMs;
        var clicked = VersionCard.Draw(ui, margin, (float)sweep);
        if (IsOpen)
            DrawWindow();

        // After the window, so the click that opens it isn't also a click outside it
        if (clicked && !IsOpen)
        {
            tagNewest = Changelog.IsUnread;
            Changelog.MarkRead();
            scroll = 0;
            IsOpen = true;
        }
    }

    private void DrawWindow()
    {
        var padding = ui.Px(14);
        var headerHeight = ui.Px(40);
        var footerHeight = ui.Px(36);
        var width = Math.Min(ui.Px(560), ui.Screen.Width - 2 * padding);
        if (builtScale != ui.Scale)
            Build(width - 2 * padding);

        // The rows, with a little room above and more below
        var contentHeight = ui.Px(4) + rows.Height + padding;
        // The body starts with the header's divider, so it is a pixel taller than what shows in it
        var maxHeight = Math.Min(ui.Px(720), ui.Screen.Height - 2 * headerHeight);
        var bodyHeight = Math.Max(0, Math.Min(contentHeight + ui.Px(1), maxHeight - headerHeight - footerHeight));
        var size = new Vector2(width, headerHeight + bodyHeight + footerHeight);
        var rect = new RectangleF(ui.Screen.Center - size / 2, size);
        var clickedOutside = MyInput.Static.IsNewLeftMousePressed() && ui.HasMouse && !rect.Contains(ui.Mouse);

        using (ui.Modal(rect))
        {
            var header = new RectangleF(rect.X, rect.Y, rect.Width, headerHeight);
            var body = new RectangleF(rect.X, header.Bottom, rect.Width, bodyHeight);
            var footer = new RectangleF(rect.X, body.Bottom, rect.Width, footerHeight);

            DrawHeader(header, padding);
            ui.HorizontalDivider(rect.Center.X, body.Y, rect.Width);
            ui.HorizontalDivider(rect.Center.X, footer.Y, rect.Width);

            var viewport = new RectangleF(body.X + ui.Px(1), body.Y + ui.Px(1), body.Width - ui.Px(2), body.Height - ui.Px(1));
            scroll = ui.Scroll(viewport, scroll, contentHeight, ui.Px(40));
            using (ui.Clip(viewport))
                rows.Draw(new RectangleF(body.X + padding, body.Y + ui.Px(4) - scroll, body.Width - 2 * padding, rows.Height));

            DrawFooter(footer, padding);
        }

        if (clickedOutside)
            Close();
    }

    private void DrawHeader(RectangleF header, float padding)
    {
        var x = header.X + padding;
        ui.Label(new Vector2(x, header.Center.Y - ui.Px(1)), Plugin.Name, Theme.TextBright, MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_CENTER);
        x += ui.MeasureText(Plugin.Name).X + ui.Px(10);
        ui.Caption(new Vector2(x, header.Center.Y), "What's new");

        var button = ui.Px(28);
        var close = new RectangleF(header.Right - ui.Px(6) - button, header.Center.Y - button / 2, button, button);
        if (ui.ToolButton(close, Icon.Close, false, "Close (Esc)", new Vector2(close.X, close.Bottom + ui.Px(4)), accent: false))
            Close();
    }

    private void DrawFooter(RectangleF footer, float padding)
    {
        // The repository's page
        var text = ui.MeasureText(UrlText, Theme.SmallTextScale);
        var iconSize = ui.Px(14);
        var link = new RectangleF(footer.X + padding, footer.Center.Y - ui.Px(10), text.X + ui.Px(4) + iconSize, ui.Px(20));
        var hovered = ui.IsHovered(link);
        var color = hovered ? Theme.TextBright : Theme.Accent;
        ui.Label(new Vector2(link.X, link.Center.Y - ui.Px(1)), UrlText, color, MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_CENTER,
            scale: Theme.SmallTextScale);
        Icons.Draw(ui, Icon.ExternalLink, new RectangleF(link.Right - iconSize, link.Center.Y - iconSize / 2 - ui.Px(1), iconSize, iconSize), color);
        if (hovered)
        {
            ui.Fill(new RectangleF(link.X, link.Center.Y + text.Y / 2 - ui.Px(2), text.X, Math.Max(1f, (float)Math.Round(ui.Px(1)))), color);
            ui.Hint("Open in the Steam overlay or your browser");
            if (MyInput.Static.IsNewLeftMousePressed())
                OpenUrl(Url);
        }

        var label = "Close";
        var buttonWidth = ui.ButtonWidth(label);
        var button = new RectangleF(footer.Right - padding - buttonWidth, footer.Center.Y - ui.Px(12), buttonWidth, ui.Px(24));
        if (ui.Button(button, label))
            Close();
    }

    private static readonly TextColors NewestColors = new TextColors(Theme.Text, Theme.TextBright, Theme.Accent, Theme.Accent);
    private static readonly TextColors OlderColors = new TextColors(Theme.TextDim, Theme.Text, Theme.AccentDim, Theme.Accent);

    private const string Missing =
        "This install has no changelog: Pulsar 2.4 or newer brings it along with the plugin. Read it [on GitHub](" + Changelog.OnlineUrl + ").";

    /// <summary>The releases as rows <paramref name="width"/> wide, again whenever the UI's scale changes.</summary>
    private void Build(float width)
    {
        rows.Clear();
        builtScale = ui.Scale;
        var lineHeight = ui.LineHeight;
        var indent = ui.Px(14);

        if (Changelog.Releases.Count == 0)
        {
            AddText(Missing, 0, width, lineHeight, NewestColors);
            return;
        }

        for (var i = 0; i < Changelog.Releases.Count; i++)
        {
            var release = Changelog.Releases[i];
            var newest = i == 0;
            var colors = newest ? NewestColors : OlderColors;
            if (!newest)
                rows.Add(ui.Px(12)).Add(ui.Px(1), row => ui.HorizontalDivider(row.Center.X, row.Y, row.Width));

            rows.Add(ui.Px(12)).Add(ui.Px(24), row => DrawHeading(row, release, newest, newest && tagNewest));
            foreach (var block in release.Blocks)
            {
                switch (block.Type)
                {
                    case ChangelogBlock.Kind.Section:
                        rows.Add(ui.Px(8)).Add(ui.Px(18), row => ui.Caption(new Vector2(row.X, row.Center.Y), block.Text));
                        break;

                    case ChangelogBlock.Kind.Item:
                    {
                        var left = indent * block.Depth;
                        var bullet = newest ? Theme.Accent : Theme.AccentDim;
                        var text = RichText.Layout(ui, block.Text, width - left - indent, lineHeight);
                        rows.Add(text.Height, row =>
                        {
                            DrawBullet(new Vector2(row.X + left, row.Y), lineHeight, block.Depth, bullet);
                            text.Draw(ui, new Vector2(row.X + left + indent, row.Y), colors, OpenUrl);
                        });
                        break;
                    }

                    case ChangelogBlock.Kind.Paragraph:
                        rows.Add(ui.Px(4));
                        AddText(block.Text, 0, width, lineHeight, colors);
                        rows.Add(ui.Px(4));
                        break;
                }
            }
        }
    }

    private void AddText(string markdown, float left, float width, float lineHeight, TextColors colors)
    {
        var text = RichText.Layout(ui, markdown, width - left, lineHeight);
        rows.Add(text.Height, row => text.Draw(ui, new Vector2(row.X + left, row.Y), colors, OpenUrl));
    }

    private void DrawHeading(RectangleF row, Release release, bool newest, bool tagNew)
    {
        var version = $"v{release.Version}";
        ui.Label(new Vector2(row.X, row.Center.Y - ui.Px(1)), version, newest ? Theme.TextBright : Theme.Text,
            MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_CENTER);
        if (tagNew)
            ui.Chip(new Vector2(row.X + ui.MeasureText(version).X + ui.Px(8), row.Center.Y), "NEW", Theme.Accent);

        if (release.Date is { } date)
            ui.Label(new Vector2(row.Right, row.Center.Y - ui.Px(1)), date.ToString("d MMM yyyy", CultureInfo.InvariantCulture), Theme.TextFaint,
                MyGuiDrawAlignEnum.HORISONTAL_RIGHT_AND_VERTICAL_CENTER, scale: Theme.SmallTextScale);
    }

    /// <summary>A list item's bullet in its first line: a square, hollow for a nested item.</summary>
    private void DrawBullet(Vector2 topLeft, float lineHeight, int depth, Color color)
    {
        var size = ui.Px(4);
        var square = new RectangleF(topLeft.X + ui.Px(3), topLeft.Y + lineHeight / 2 - size / 2, size, size);
        if (depth == 0)
            ui.Fill(square, color);
        else
            ui.Outline(square, color);
    }

    /// <summary>A web page in the Steam overlay or the browser, after the game asks.</summary>
    private static void OpenUrl(string url) => MyGuiSandbox.OpenUrl(url, UrlOpenMode.SteamOrExternalWithConfirm);
}
