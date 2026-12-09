using System;
using System.Reflection;
using ClientPlugin.UI;
using VRage.Utils;
using VRageMath;

namespace ClientPlugin.Editor;

/// <summary>A small card at the bottom right of the editor with the plugin's name and version.</summary>
public static class VersionCard
{
    private static readonly string Text = $"{Plugin.Name} v{VersionText()}";

    /// <summary>Major.minor.patch of the plugin's assembly (Version.Build.props).</summary>
    private static string VersionText()
    {
        var version = Assembly.GetExecutingAssembly().GetName().Version;
        return version == null ? "?" : $"{version.Major}.{version.Minor}.{Math.Max(0, version.Build)}";
    }

    /// <summary>Where the card goes: the bottom right corner, inside the margin.</summary>
    public static RectangleF Area(Ui ui, float margin)
    {
        var padding = ui.Px(8);
        var size = ui.MeasureText(Text, Theme.SmallTextScale);
        var width = size.X + 2 * padding;
        var height = ui.Px(22);
        return new RectangleF(ui.Screen.Right - margin - width, ui.Screen.Bottom - margin - height, width, height);
    }

    public static void Draw(Ui ui, float margin)
    {
        var rect = Area(ui, margin);
        ui.Panel(rect);
        // The font's line box has more room above the letters than below, so centring it leaves them low; the
        // measured width ends with the last letter's spacing, so centring it leaves them a pixel right
        ui.Label(new Vector2(rect.Center.X - ui.Px(0.75f), rect.Center.Y - ui.Px(1)), Text, Theme.TextDim,
            MyGuiDrawAlignEnum.HORISONTAL_CENTER_AND_VERTICAL_CENTER, scale: Theme.SmallTextScale);
    }
}
