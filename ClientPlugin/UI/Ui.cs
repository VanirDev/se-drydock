using System.Text;
using Sandbox.Graphics;
using Sandbox.ModAPI;
using VRage.Input;
using VRage.Utils;
using VRageMath;

namespace ClientPlugin.UI;

/// <summary>
/// Minimal immediate mode UI drawn with the game's screen-space API (SE 1.211+).
/// Everything is in screen pixels. Call <see cref="Begin"/>, then widgets, then <see cref="End"/> once
/// per frame from the screen's draw. Widgets return their interaction result directly.
/// </summary>
public sealed class Ui
{
    // Plain white textures, the first one the game has is used for all filled shapes
    private static readonly string[] SolidCandidates = { "SquareSimple", "White", "Square" };
    private static MyStringId? solid;

    private readonly StringBuilder measureBuffer = new StringBuilder();

    private bool overUiThisFrame;
    private string tooltip;

    /// <summary>Full screen in pixels.</summary>
    public RectangleF Screen { get; private set; }

    /// <summary>Layout scale, 1 at 1080p.</summary>
    public float Scale { get; private set; } = 1f;

    public Vector2 Mouse { get; private set; }
    public bool HasMouse { get; private set; }

    /// <summary>True if the cursor was over a panel or widget in the last frame. World input should ignore the mouse then.</summary>
    public bool MouseOverUi { get; private set; }

    public float LineHeight => MeasureText("Ag").Y;

    public void Begin()
    {
        var fullscreen = MyGuiManager.GetFullscreenRectangle();
        Screen = new RectangleF(fullscreen.X, fullscreen.Y, fullscreen.Width, fullscreen.Height);
        Scale = Screen.Height / 1080f;

        HasMouse = MyScreenSpace.TryGetCursorPositionPixels(out var mouse);
        Mouse = mouse;

        overUiThisFrame = false;
        tooltip = null;
    }

    public void End()
    {
        if (tooltip != null && HasMouse)
            DrawTooltip(tooltip);

        MouseOverUi = overUiThisFrame;
    }

    public float Px(float pixelsAt1080) => pixelsAt1080 * Scale;

    public bool IsHovered(RectangleF rect) => HasMouse && rect.Contains(Mouse);

    /// <summary>A background that blocks world input under it.</summary>
    public void Panel(RectangleF rect, Color? color = null)
    {
        Fill(rect, color ?? Theme.Panel);
        if (IsHovered(rect))
            overUiThisFrame = true;
    }

    public void Fill(RectangleF rect, Color color)
    {
        MyScreenSpaceSprite.DrawPixels(GetSolid(), ToRectangle(rect), null, color);
    }

    private static MyStringId GetSolid()
    {
        if (solid.HasValue)
            return solid.Value;

        foreach (var name in SolidCandidates)
        {
            var id = MyStringId.GetOrCompute(name);
            if (MyScreenSpaceSprite.IsMaterialAvailable(id))
                return (solid = id).Value;
        }

        // Nothing found yet (definitions may still be loading), retry next time
        return MyStringId.GetOrCompute(SolidCandidates[0]);
    }

    public void Outline(RectangleF rect, Color color, float thickness = 1f)
    {
        var t = Px(thickness);
        Fill(new RectangleF(rect.X, rect.Y, rect.Width, t), color);
        Fill(new RectangleF(rect.X, rect.Bottom - t, rect.Width, t), color);
        Fill(new RectangleF(rect.X, rect.Y, t, rect.Height), color);
        Fill(new RectangleF(rect.Right - t, rect.Y, t, rect.Height), color);
    }

    public void Label(Vector2 position, string text, Color? color = null,
        MyGuiDrawAlignEnum align = MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP, float maxWidth = float.PositiveInfinity)
    {
        if (string.IsNullOrEmpty(text))
            return;

        MyScreenSpaceText.DrawPixels(Theme.Font, text, position, Theme.TextScale, color ?? Theme.Text, align, maxWidth);
    }

    public Vector2 MeasureText(string text)
    {
        measureBuffer.Clear().Append(text);
        return MyScreenSpaceText.MeasurePixels(Theme.Font, measureBuffer, Theme.TextScale);
    }

    /// <summary>Width a button needs for its label.</summary>
    public float ButtonWidth(string label) => MeasureText(label).X + Px(24);

    /// <summary>Returns true on the frame the button is clicked.</summary>
    public bool Button(RectangleF rect, string label, bool active = false, string hint = null)
    {
        var hovered = IsHovered(rect);
        if (hovered)
        {
            overUiThisFrame = true;
            if (hint != null)
                tooltip = hint;
        }

        Color background;
        if (active)
            background = Theme.ButtonActive;
        else if (hovered && MyInput.Static.IsLeftMousePressed())
            background = Theme.ButtonPressed;
        else if (hovered)
            background = Theme.ButtonHover;
        else
            background = Theme.Button;

        Fill(rect, background);
        Label(rect.Center, label, hovered || active ? Theme.TextBright : Theme.Text,
            MyGuiDrawAlignEnum.HORISONTAL_CENTER_AND_VERTICAL_CENTER);

        return hovered && MyInput.Static.IsNewLeftMousePressed();
    }

    private void DrawTooltip(string text)
    {
        var size = MeasureText(text) + new Vector2(Px(16), Px(8));
        var position = Mouse + new Vector2(Px(16), Px(20));

        // Keep it on screen
        if (position.X + size.X > Screen.Right)
            position.X = Screen.Right - size.X;
        if (position.Y + size.Y > Screen.Bottom)
            position.Y = Mouse.Y - size.Y - Px(4);

        var rect = new RectangleF(position, size);
        Fill(rect, Theme.Tooltip);
        Outline(rect, Theme.Border);
        Label(rect.Center, text, Theme.TextBright, MyGuiDrawAlignEnum.HORISONTAL_CENTER_AND_VERTICAL_CENTER);
    }

    private static Rectangle ToRectangle(RectangleF rect)
    {
        return new Rectangle((int)rect.X, (int)rect.Y, (int)(rect.Width + 0.5f), (int)(rect.Height + 0.5f));
    }
}
