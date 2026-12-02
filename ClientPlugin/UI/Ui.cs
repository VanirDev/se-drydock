using System;
using System.Text;
using Sandbox;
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
    private string focusedId;
    private RectangleF? clip;

    // Drag and drop: a widget offers a payload on mouse down, it becomes a drag once the mouse moves
    private object dragPayload;
    private MyStringId dragIcon;
    private Vector2 dragStart;
    private bool dragging;
    private object droppedPayload;
    private object clickedPayload;

    /// <summary>Full screen in pixels.</summary>
    public RectangleF Screen { get; private set; }

    /// <summary>Layout scale, 1 at 1080p.</summary>
    public float Scale { get; private set; } = 1f;

    public Vector2 Mouse { get; private set; }
    public bool HasMouse { get; private set; }

    /// <summary>True if the cursor was over a panel or widget in the last frame. World input should ignore the mouse then.</summary>
    public bool MouseOverUi { get; private set; }

    /// <summary>True while a text box has keyboard focus. Hotkeys and world input should ignore the keyboard then.</summary>
    public bool KeyboardCaptured => focusedId != null;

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
        clip = null;

        UpdateDrag();
    }

    public void End()
    {
        if (dragging && HasMouse)
        {
            // Everything under a dragged item is out of reach of the world
            overUiThisFrame = true;
            var size = Px(48);
            Sprite(new RectangleF(Mouse.X - size / 2, Mouse.Y - size / 2, size, size), dragIcon, Color.White * 0.8f);
        }
        else if (tooltip != null && HasMouse)
        {
            DrawTooltip(tooltip);
        }

        droppedPayload = null;
        clickedPayload = null;

        MouseOverUi = overUiThisFrame;
    }

    public float Px(float pixelsAt1080) => pixelsAt1080 * Scale;

    public bool IsHovered(RectangleF rect) => HasMouse && rect.Contains(Mouse) && (!clip.HasValue || clip.Value.Contains(Mouse));

    public void ClearFocus() => focusedId = null;

    public void Hint(string text) => tooltip = text;

    /// <summary>Marks an area drawn by something else (e.g. a game control) as UI, so world input ignores the mouse there.</summary>
    public void Block(RectangleF rect)
    {
        if (IsHovered(rect))
            overUiThisFrame = true;
    }

    #region Drawing primitives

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

    public void Sprite(RectangleF rect, MyStringId material, Color color)
    {
        MyScreenSpaceSprite.DrawPixels(material, ToRectangle(rect), null, color);
    }

    public static bool IsSpriteAvailable(MyStringId material) => MyScreenSpaceSprite.IsMaterialAvailable(material);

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

    #endregion

    #region Clipping and scrolling

    /// <summary>
    /// Clips drawing and hit testing to the rectangle until disposed.
    /// Use as <c>using (ui.Clip(rect)) { ... }</c>, do not nest.
    /// </summary>
    public ClipScope Clip(RectangleF rect)
    {
        var scissor = MyScreenSpace.UsingScissorRectanglePixels(ToRectangle(rect));
        clip = rect;
        return new ClipScope(this, scissor);
    }

    public readonly struct ClipScope : IDisposable
    {
        private readonly Ui ui;
        private readonly MyScreenSpace.MyScissorScope scissor;

        internal ClipScope(Ui ui, MyScreenSpace.MyScissorScope scissor)
        {
            this.ui = ui;
            this.scissor = scissor;
        }

        public void Dispose()
        {
            scissor.Dispose();
            ui.clip = null;
        }
    }

    /// <summary>
    /// Scrolls a viewport with the mouse wheel while hovered and draws a scroll bar.
    /// Returns the clamped offset to store for the next frame.
    /// </summary>
    public float Scroll(RectangleF viewport, float offset, float contentHeight, float step)
    {
        var max = Math.Max(0, contentHeight - viewport.Height);

        // Ctrl + wheel belongs to the editor (block variants)
        if (IsHovered(viewport) && !MyInput.Static.IsAnyCtrlKeyPressed())
        {
            var wheel = MyInput.Static.DeltaMouseScrollWheelValue();
            if (wheel != 0)
                offset -= wheel / 120f * step;
        }

        offset = MathHelper.Clamp(offset, 0, max);

        if (max > 0)
        {
            var width = Px(4);
            var track = new RectangleF(viewport.Right - width, viewport.Y, width, viewport.Height);
            var thumbHeight = Math.Max(Px(20), viewport.Height * viewport.Height / contentHeight);
            var thumbY = track.Y + (track.Height - thumbHeight) * (offset / max);
            Fill(track, Theme.Button);
            Fill(new RectangleF(track.X, thumbY, width, thumbHeight), Theme.Border);
        }

        return offset;
    }

    #endregion

    #region Drag and drop

    /// <summary>True while an offered payload is being dragged.</summary>
    public bool IsDragging => dragging;

    /// <summary>
    /// Offers a payload for dragging, call it on the frame the item is pressed. Releasing without moving
    /// counts as a click, see <see cref="WasClicked"/>, otherwise it can be dropped, see <see cref="TakeDrop"/>.
    /// </summary>
    public void OfferDrag(object payload, MyStringId icon)
    {
        if (dragPayload != null)
            return;

        dragPayload = payload;
        dragIcon = icon;
        dragStart = Mouse;
        dragging = false;
    }

    /// <summary>True on the frame the payload was released without being dragged.</summary>
    public bool WasClicked(object payload) => clickedPayload != null && Equals(clickedPayload, payload);

    /// <summary>Returns the payload dropped onto the target this frame, or null.</summary>
    public object TakeDrop(RectangleF target)
    {
        if (droppedPayload == null || !HasMouse || !target.Contains(Mouse))
            return null;

        var payload = droppedPayload;
        droppedPayload = null;
        return payload;
    }

    private void UpdateDrag()
    {
        if (dragPayload == null)
            return;

        if (!MyInput.Static.IsLeftMousePressed())
        {
            if (dragging)
                droppedPayload = dragPayload;
            else
                clickedPayload = dragPayload;

            dragPayload = null;
            dragging = false;
            return;
        }

        if (!dragging && HasMouse && Vector2.Distance(Mouse, dragStart) > Px(6))
            dragging = true;
    }

    #endregion

    #region Widgets

    /// <summary>Width a button needs for its label.</summary>
    public float ButtonWidth(string label) => MeasureText(label).X + Px(24);

    /// <summary>Returns true on the frame the button is clicked.</summary>
    public bool Button(RectangleF rect, string label, bool active = false, string hint = null)
    {
        var hovered = Interact(rect, hint);
        Fill(rect, ButtonColor(hovered, active));
        Label(rect.Center, label, hovered || active ? Theme.TextBright : Theme.Text,
            MyGuiDrawAlignEnum.HORISONTAL_CENTER_AND_VERTICAL_CENTER);

        return hovered && MyInput.Static.IsNewLeftMousePressed();
    }

    /// <summary>A list row with a left aligned label. Returns true when clicked.</summary>
    public bool ListItem(RectangleF rect, string label, bool selected)
    {
        var hovered = Interact(rect, null);
        if (selected || hovered)
            Fill(rect, selected ? Theme.ButtonActive : Theme.ButtonHover);

        Label(new Vector2(rect.X + Px(8), rect.Center.Y), label, selected || hovered ? Theme.TextBright : Theme.Text,
            MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_CENTER, rect.Width - Px(12));

        return hovered && MyInput.Static.IsNewLeftMousePressed();
    }

    /// <summary>
    /// A square icon tile. Falls back to the hint text if the icon can't be drawn. Disabled tiles are dimmed
    /// but still report clicks, empty tiles draw no icon. Returns true on the frame the tile is pressed.
    /// </summary>
    public bool IconButton(RectangleF rect, MyStringId icon, bool selected, string hint, bool enabled = true, bool empty = false)
    {
        var hovered = Interact(rect, hint);
        Fill(rect, ButtonColor(hovered, false));

        if (!empty)
        {
            var inset = Px(3);
            var iconRect = new RectangleF(rect.X + inset, rect.Y + inset, rect.Width - 2 * inset, rect.Height - 2 * inset);
            var tint = enabled ? Color.White : Color.White * 0.3f;
            if (icon != MyStringId.NullOrEmpty && IsSpriteAvailable(icon))
                Sprite(iconRect, icon, tint);
            else
                Label(rect.Center, Abbreviate(hint), Theme.TextDim, MyGuiDrawAlignEnum.HORISONTAL_CENTER_AND_VERTICAL_CENTER, rect.Width);
        }

        if (selected)
            Outline(rect, Theme.Accent, 2);
        else if (hovered || (dragging && HasMouse && rect.Contains(Mouse)))
            Outline(rect, Theme.Border);

        return hovered && MyInput.Static.IsNewLeftMousePressed();
    }

    /// <summary>
    /// Single line text input. Click to focus, click elsewhere or Esc to leave.
    /// Returns true if the text changed this frame.
    /// </summary>
    public bool TextBox(string id, RectangleF rect, StringBuilder text, string placeholder)
    {
        var hovered = Interact(rect, null);
        var input = MyInput.Static;

        if (input.IsNewLeftMousePressed())
        {
            if (hovered)
                focusedId = id;
            else if (focusedId == id)
                focusedId = null;
        }

        var focused = focusedId == id;
        var changed = false;

        if (focused)
        {
            var typed = input.TextInput;
            for (var i = 0; i < typed.Count; i++)
            {
                var c = typed[i];
                if (char.IsControl(c))
                    continue;

                text.Append(c);
                changed = true;
            }

            if (input.IsNewKeyPressed(MyKeys.Back) && text.Length > 0)
            {
                text.Length--;
                changed = true;
            }
        }

        Fill(rect, focused ? Theme.ButtonPressed : Theme.Button);
        Outline(rect, focused ? Theme.Accent : hovered ? Theme.Border : Theme.Button);

        var textPosition = new Vector2(rect.X + Px(8), rect.Center.Y);
        if (text.Length == 0 && !focused)
        {
            Label(textPosition, placeholder, Theme.TextDim, MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_CENTER);
        }
        else
        {
            var value = text.ToString();
            Label(textPosition, value, Theme.TextBright, MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_CENTER, rect.Width - Px(16));

            var caretVisible = MySandboxGame.TotalGamePlayTimeInMilliseconds / 500 % 2 == 0;
            if (focused && caretVisible)
            {
                var caretX = Math.Min(textPosition.X + MeasureText(value).X + Px(1), rect.Right - Px(6));
                var caretHeight = LineHeight * 0.8f;
                Fill(new RectangleF(caretX, rect.Center.Y - caretHeight / 2, Px(1.5f), caretHeight), Theme.TextBright);
            }
        }

        return changed;
    }

    #endregion

    private bool Interact(RectangleF rect, string hint)
    {
        var hovered = IsHovered(rect);
        if (hovered)
        {
            overUiThisFrame = true;
            if (hint != null)
                tooltip = hint;
        }

        return hovered;
    }

    private static Color ButtonColor(bool hovered, bool active)
    {
        if (active)
            return Theme.ButtonActive;
        if (hovered && MyInput.Static.IsLeftMousePressed())
            return Theme.ButtonPressed;
        return hovered ? Theme.ButtonHover : Theme.Button;
    }

    private static string Abbreviate(string text)
    {
        if (string.IsNullOrEmpty(text))
            return "?";

        var result = new StringBuilder(3);
        foreach (var word in text.Split(' '))
        {
            if (word.Length > 0 && char.IsLetterOrDigit(word[0]))
                result.Append(char.ToUpperInvariant(word[0]));
            if (result.Length == 3)
                break;
        }

        return result.Length > 0 ? result.ToString() : "?";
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
