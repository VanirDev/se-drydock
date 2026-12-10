using System;
using VRageMath;

namespace ClientPlugin.UI;

/// <summary>
/// Flat, quiet colours: translucent slate panels with hairline borders, one mint accent for what is active or
/// selected, and three steps of text brightness.
/// </summary>
public static class Theme
{
    public const string Font = "White";
    public const float TextScale = 0.7f;

    /// <summary>Small print, such as the version card.</summary>
    public const float SmallTextScale = 0.6f;

    /// <summary>Section labels: smaller, upper case and letter spaced.</summary>
    public const float CaptionScale = 0.56f;

    // Surfaces
    public static readonly Color Panel = new Color(31, 38, 44, 214);
    public static readonly Color Menu = new Color(41, 52, 59, 250);
    public static readonly Color Pane = new Color(24, 30, 35, 170);
    public static readonly Color Tooltip = new Color(27, 34, 39, 245);
    public static readonly Color Border = new Color(61, 70, 78);
    public static readonly Color BorderHover = new Color(84, 97, 106);

    // Controls
    public static readonly Color Button = new Color(35, 43, 49, 235);
    public static readonly Color ButtonHover = new Color(49, 62, 69, 245);
    public static readonly Color ButtonPressed = new Color(27, 34, 39, 245);
    public static readonly Color ButtonNew = new Color(45, 64, 70, 240);
    public static readonly Color ButtonActive = new Color(60, 76, 82, 245);

    // Text, brightest to faintest
    public static readonly Color TextBright = Color.White;
    public static readonly Color Text = new Color(226, 230, 232);
    public static readonly Color TextDim = new Color(150, 160, 166);
    public static readonly Color TextFaint = new Color(108, 118, 125);

    public static readonly Color Accent = new Color(142, 188, 206);
    public static readonly Color AccentDim = new Color(91, 115, 123);

    /// <summary>The fill of a NEW tag: a deep blue that white text reads on.</summary>
    public static readonly Color NewTag = new Color(38, 112, 196);

    // Handles in the world: the grid's X, Y and Z axes, and the handle under the cursor or being dragged
    public static readonly Color[] AxisColors = { new Color(235, 75, 75), new Color(110, 215, 80), new Color(75, 140, 245) };
    public static readonly Color HandleActive = new Color(255, 220, 80);

    // What an action would do: fine, with a side effect to confirm, not possible
    public static readonly Color Good = new Color(100, 220, 100);
    public static readonly Color Warning = new Color(255, 180, 90);
    public static readonly Color Bad = new Color(220, 120, 120);

    // Subassemblies in the world and in the grids panel
    public static readonly Color Subassembly = new Color(200, 120, 255);

    /// <summary>
    /// The colour, see-through by <paramref name="opacity"/>. Multiplying a colour scales its red, green and blue too,
    /// which sprites draw darker, not fainter.
    /// </summary>
    public static Color Fade(Color color, float opacity) => new Color(color.R, color.G, color.B, (byte)Math.Round(color.A * MathHelper.Clamp(opacity, 0f, 1f)));
}
