using VRageMath;

namespace ClientPlugin.UI;

public static class Theme
{
    public const string Font = "White";
    public const float TextScale = 0.7f;

    public static readonly Color Panel = new Color(18, 24, 31, 225);
    public static readonly Color Border = new Color(70, 90, 110);
    public static readonly Color Tooltip = new Color(10, 14, 18, 240);
    public static readonly Color Menu = new Color(16, 21, 27, 255);

    public static readonly Color Button = new Color(36, 46, 58, 235);
    public static readonly Color ButtonHover = new Color(52, 68, 86, 245);
    public static readonly Color ButtonPressed = new Color(28, 36, 46, 245);
    public static readonly Color ButtonNew = new Color(58, 80, 98, 245);
    public static readonly Color ButtonActive = new Color(40, 110, 160, 245);

    public static readonly Color Text = new Color(190, 205, 215);
    public static readonly Color TextBright = Color.White;
    public static readonly Color TextDim = new Color(120, 135, 150);
    public static readonly Color Accent = new Color(80, 190, 255);

    // Handles in the world: the grid's X, Y and Z axes, and the handle under the cursor or being dragged
    public static readonly Color[] AxisColors = { new Color(235, 75, 75), new Color(110, 215, 80), new Color(75, 140, 245) };
    public static readonly Color HandleActive = new Color(255, 220, 80);

    // What an action would do: fine, with a side effect to confirm, not possible
    public static readonly Color Good = new Color(90, 220, 110);
    public static readonly Color Warning = new Color(255, 160, 40);
    public static readonly Color Bad = new Color(255, 70, 60);

    // Subassemblies in the world and in the grids panel
    public static readonly Color Subassembly = new Color(200, 120, 255);
}
