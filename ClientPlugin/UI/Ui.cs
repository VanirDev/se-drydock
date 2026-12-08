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
    private Vector2? tooltipAt;
    private string focusedId;
    private readonly System.Collections.Generic.Dictionary<string, TextFieldState> textFields = new System.Collections.Generic.Dictionary<string, TextFieldState>();
    private RectangleF? clip;

    // Popups (menus) are drawn after everything else, so the area they covered last frame is kept out of reach of
    // the widgets drawn before them
    private RectangleF? popupLastFrame;
    private RectangleF? popupThisFrame;
    private bool drawingPopup;

    // The slider being dragged
    private string activeSlider;

    // Drag and drop: a widget offers a payload on mouse down, it becomes a drag once the mouse moves
    private object dragPayload;
    private string[] dragIcons;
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
        tooltipAt = null;
        clip = null;
        popupLastFrame = popupThisFrame;
        popupThisFrame = null;
        drawingPopup = false;

        if (activeSlider != null && !MyInput.Static.IsLeftMousePressed())
            activeSlider = null;

        UpdateDrag();
    }

    public void End()
    {
        if (dragging && HasMouse)
        {
            // Everything under a dragged item is out of reach of the world
            overUiThisFrame = true;
            var size = Px(48);
            TextureLayers(new RectangleF(Mouse.X - size / 2, Mouse.Y - size / 2, size, size), dragIcons, Color.White * 0.8f);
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

    /// <summary>A one pixel line at 1080p, scaled and in whole pixels.</summary>
    private float Hairline => Math.Max(1f, (float)Math.Round(Px(1)));

    /// <summary>
    /// Mouse wheel movement this frame in notches. When the game window regains focus the wheel reports
    /// everything since its last reset in one frame (tens of notches), such jumps are ignored.
    /// </summary>
    public static float WheelNotches
    {
        get
        {
            var delta = MyInput.Static.DeltaMouseScrollWheelValue();
            return Math.Abs(delta) > 120 * 5 ? 0 : delta / 120f;
        }
    }

    public bool IsHovered(RectangleF rect) =>
        HasMouse && rect.Contains(Mouse) && (!clip.HasValue || clip.Value.Contains(Mouse)) &&
        (drawingPopup || !popupLastFrame.HasValue || !popupLastFrame.Value.Contains(Mouse));

    /// <summary>True if the cursor is over a popup drawn this frame or the last one.</summary>
    public bool IsOverPopup => HasMouse && ((popupThisFrame?.Contains(Mouse) ?? false) || (popupLastFrame?.Contains(Mouse) ?? false));

    /// <summary>
    /// Starts drawing a popup panel on top of everything drawn so far. Widgets drawn before it in later frames don't
    /// react where it covers them. Dispose the result when the popup's widgets are drawn.
    /// </summary>
    public PopupScope Popup(RectangleF rect)
    {
        drawingPopup = true;
        popupThisFrame = popupThisFrame.HasValue ? Union(popupThisFrame.Value, rect) : rect;
        Panel(rect, Theme.Menu);
        Outline(rect, Theme.Border);
        return new PopupScope(this);
    }

    public readonly struct PopupScope : IDisposable
    {
        private readonly Ui ui;

        public PopupScope(Ui ui)
        {
            this.ui = ui;
        }

        public void Dispose()
        {
            ui.drawingPopup = false;
        }
    }

    private static RectangleF Union(RectangleF a, RectangleF b)
    {
        var left = Math.Min(a.X, b.X);
        var top = Math.Min(a.Y, b.Y);
        return new RectangleF(left, top, Math.Max(a.Right, b.Right) - left, Math.Max(a.Bottom, b.Bottom) - top);
    }

    public void ClearFocus() => focusedId = null;

    /// <summary>The text box with this id has the keyboard.</summary>
    public bool IsFocused(string id) => focusedId == id;

    public void Hint(string text)
    {
        tooltip = text;
        tooltipAt = null;
    }

    /// <summary>Marks an area drawn by something else (e.g. a game control) as UI, so world input ignores the mouse there.</summary>
    public void Block(RectangleF rect)
    {
        if (IsHovered(rect))
            overUiThisFrame = true;
    }

    #region Drawing primitives

    /// <summary>A background with a hairline border that blocks world input under it.</summary>
    public void Panel(RectangleF rect, Color? color = null)
    {
        Fill(rect, color ?? Theme.Panel);
        Outline(rect, Theme.Border);
        if (IsHovered(rect))
            overUiThisFrame = true;
    }

    /// <summary>A thin horizontal separator centred on <paramref name="y"/>.</summary>
    public void Divider(float centerX, float y, float width)
    {
        Fill(new RectangleF(centerX - width / 2, (float)Math.Round(y), width, Hairline), Theme.Border);
    }

    /// <summary>A thin vertical separator at <paramref name="x"/>, centred on <paramref name="centerY"/>.</summary>
    public void VerticalDivider(float x, float centerY, float height)
    {
        Fill(new RectangleF((float)Math.Round(x), centerY - height / 2, Hairline, height), Theme.Border);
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

    /// <summary>
    /// A region of a texture at its own size, one texel to a pixel, with its top left corner on a pixel near
    /// <paramref name="topLeft"/> that the sprite renderer can store (see <see cref="ToRectangle"/>), so it is never
    /// scaled.
    /// </summary>
    public void Image(MyStringId material, Vector2 topLeft, Rectangle source, Color color)
    {
        var destination = new Rectangle(HalfCeiling((int)Math.Round(topLeft.X)), HalfCeiling((int)Math.Round(topLeft.Y)), source.Width, source.Height);
        MyScreenSpaceSprite.DrawPixels(material, destination, source, color);
    }

    /// <summary>A straight line between two points, <paramref name="thickness"/> in pixels (not scaled).</summary>
    public void Line(Vector2 from, Vector2 to, Color color, float thickness, bool joined = false)
    {
        var delta = to - from;
        var length = delta.Length();

        // Segments of a curve overlap a little, so their square ends leave no gaps where they meet at an angle
        if (joined)
            length += thickness;
        if (!(length >= 0.5f) || float.IsInfinity(length))
            return;

        var center = (from + to) / 2;
        var destination = new Rectangle((int)Math.Round(center.X - length / 2), (int)Math.Round(center.Y - thickness / 2),
            Math.Max(1, (int)Math.Round(length)), Math.Max(1, (int)Math.Round(thickness)));
        MyScreenSpaceSprite.DrawPixels(GetSolid(), destination, null, color, (float)Math.Atan2(delta.Y, delta.X));
    }

    /// <summary>A filled square centred on a point, turned by <paramref name="rotation"/> radians.</summary>
    public void Square(Vector2 center, float size, Color color, float rotation = 0f)
    {
        var destination = new Rectangle((int)Math.Round(center.X - size / 2), (int)Math.Round(center.Y - size / 2),
            Math.Max(1, (int)Math.Round(size)), Math.Max(1, (int)Math.Round(size)));
        MyScreenSpaceSprite.DrawPixels(GetSolid(), destination, null, color, rotation);
    }

    /// <summary>A filled triangle pointing from <paramref name="baseCenter"/> to <paramref name="tip"/>, made of strips.</summary>
    public void Arrowhead(Vector2 baseCenter, Vector2 tip, float halfWidth, Color color)
    {
        var axis = tip - baseCenter;
        var length = axis.Length();
        if (length < 1f)
            return;

        var side = new Vector2(-axis.Y, axis.X) / length;
        const int strips = 8;
        var thickness = length / strips + 1f;
        for (var i = 0; i < strips; i++)
        {
            var t = (i + 0.5f) / strips;
            var center = baseCenter + axis * t;
            var half = halfWidth * (1 - t);
            Line(center - side * half, center + side * half, color, thickness);
        }
    }

    /// <summary>A border inside the rectangle, <paramref name="thickness"/> scaled and in whole pixels, so its sides are alike.</summary>
    public void Outline(RectangleF rect, Color color, float thickness = 1f)
    {
        var t = Math.Max(1f, (float)Math.Round(Px(thickness)));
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

    /// <summary>
    /// A section label: small, upper case and letter spaced, dim unless coloured. Cut short with dots past
    /// <paramref name="maxWidth"/>. Returns its width.
    /// </summary>
    public float Caption(Vector2 position, string text, Color? color = null,
        MyGuiDrawAlignEnum align = MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_CENTER, float maxWidth = float.PositiveInfinity)
    {
        if (string.IsNullOrEmpty(text))
            return 0;

        text = text.ToUpperInvariant();
        var tracking = Px(1.4f);
        var width = CaptionWidth(text);
        var shown = text.Length;
        if (width > maxWidth)
        {
            var dots = CaptionWidth("...");
            width = dots;
            for (shown = 0; shown < text.Length; shown++)
            {
                var next = CharWidth(text[shown]) + tracking;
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
            x += CharWidth(text[i]) + tracking;
        }

        if (shown < text.Length)
            MyScreenSpaceText.DrawPixels(Theme.Font, "...", new Vector2(x, position.Y), Theme.CaptionScale, tint, vertical, float.PositiveInfinity);

        return width;
    }

    /// <summary>Width of a <see cref="Caption"/>.</summary>
    public float CaptionWidth(string text)
    {
        if (string.IsNullOrEmpty(text))
            return 0;

        var width = 0f;
        foreach (var c in text.ToUpperInvariant())
            width += CharWidth(c);
        return width + (text.Length - 1) * Px(1.4f);
    }

    private readonly System.Collections.Generic.Dictionary<char, float> charWidths = new System.Collections.Generic.Dictionary<char, float>();
    private float charWidthsScreenHeight;
    private static readonly System.Collections.Generic.Dictionary<char, string> CharStrings = new System.Collections.Generic.Dictionary<char, string>();

    private float CharWidth(char c)
    {
        if (charWidthsScreenHeight != Screen.Height)
        {
            charWidths.Clear();
            charWidthsScreenHeight = Screen.Height;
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
            var wheel = WheelNotches;
            if (wheel != 0)
                offset -= wheel * step;
        }

        offset = MathHelper.Clamp(offset, 0, max);

        if (max > 0)
        {
            var width = Px(3);
            var track = new RectangleF(viewport.Right - width, viewport.Y, width, viewport.Height);
            var thumbHeight = Math.Max(Px(20), viewport.Height * viewport.Height / contentHeight);
            var thumbY = track.Y + (track.Height - thumbHeight) * (offset / max);
            Fill(track, Theme.Pane);
            Fill(new RectangleF(track.X, thumbY, width, thumbHeight), IsHovered(viewport) ? Theme.AccentDim : Theme.BorderHover);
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
    public void OfferDrag(object payload, string[] icons)
    {
        if (dragPayload != null)
            return;

        dragPayload = payload;
        dragIcons = icons;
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

    /// <summary>A bordered button. Returns true on the frame it is clicked.</summary>
    public bool Button(RectangleF rect, string label, bool active = false, string hint = null)
    {
        var hovered = Interact(rect, hint);
        Fill(rect, ButtonColor(hovered, active));
        Outline(rect, active ? Theme.AccentDim : hovered ? Theme.BorderHover : Theme.Border);
        Label(rect.Center, label, hovered || active ? Theme.TextBright : Theme.Text,
            MyGuiDrawAlignEnum.HORISONTAL_CENTER_AND_VERTICAL_CENTER);

        return hovered && MyInput.Static.IsNewLeftMousePressed();
    }

    /// <summary>
    /// A borderless button for a bar of tools: filled only when hovered, and with an accent line along its bottom
    /// while active. Returns true on the frame it is clicked.
    /// </summary>
    public bool ToolButton(RectangleF rect, string label, bool active = false, string hint = null)
    {
        var hovered = Interact(rect, hint);
        if (active || hovered)
            Fill(rect, hovered && MyInput.Static.IsLeftMousePressed() ? Theme.ButtonPressed : active ? Theme.ButtonActive : Theme.ButtonHover);
        if (active)
            Fill(new RectangleF(rect.X, rect.Bottom - Px(2), rect.Width, Px(2)), Theme.Accent);
        if (label != null)
            Label(rect.Center, label, active || hovered ? Theme.TextBright : Theme.Text, MyGuiDrawAlignEnum.HORISONTAL_CENTER_AND_VERTICAL_CENTER);

        return hovered && MyInput.Static.IsNewLeftMousePressed();
    }

    /// <summary>
    /// A square icon button: filled when hovered or active, and with an accent line along its bottom edge while
    /// active unless <paramref name="accent"/> is false (a menu's button while its menu is open). Its tooltip's top
    /// left corner is <paramref name="hintAt"/>, so it can open clear of the bar it sits in. Draw its icon afterwards
    /// in the colour from <paramref name="iconColor"/>. Returns true on the frame it is clicked.
    /// </summary>
    public bool IconButton(RectangleF rect, bool active, string hint, Vector2 hintAt, out Color iconColor, bool accent = true)
    {
        var hovered = Interact(rect, hint, hintAt);
        if (active || hovered)
            Fill(rect, hovered && MyInput.Static.IsLeftMousePressed() ? Theme.ButtonPressed : active ? Theme.ButtonActive : Theme.ButtonHover);
        if (active && accent)
            Fill(new RectangleF(rect.X, rect.Bottom - Px(2), rect.Width, Px(2)), Theme.Accent);

        iconColor = active || hovered ? Theme.TextBright : Theme.Text;
        return hovered && MyInput.Static.IsNewLeftMousePressed();
    }

    /// <summary>Width a <see cref="ToolButton"/> needs for its label.</summary>
    public float ToolButtonWidth(string label) => MeasureText(label).X + Px(20);

    /// <summary>
    /// A horizontal slider with its label on the left and the value on the right. Click or drag on the track to set
    /// it. Returns the new value.
    /// </summary>
    public float Slider(string id, RectangleF rect, string label, float value, float min, float max, string format, string hint = null)
    {
        var track = SliderTrack(id, rect, label, ref value, min, max, hint, out var hovered, out var fraction);
        var bar = new RectangleF(track.X, track.Center.Y - Px(1.5f), track.Width, Px(3));
        Fill(bar, Theme.ButtonActive);
        Fill(new RectangleF(bar.X, bar.Y, bar.Width * fraction, bar.Height), Theme.Accent);
        var knob = new Vector2(Px(4), Px(14));
        Fill(new RectangleF(bar.X + bar.Width * fraction - knob.X / 2, track.Center.Y - knob.Y / 2, knob.X, knob.Y),
            hovered || activeSlider == id ? Theme.TextBright : Theme.Text);

        Label(new Vector2(rect.Right, rect.Center.Y), value.ToString(format), Theme.Text, MyGuiDrawAlignEnum.HORISONTAL_RIGHT_AND_VERTICAL_CENTER);
        return value;
    }

    /// <summary>
    /// A slider whose track shows the colour each value gives (<paramref name="colorAt"/>, from 0 to 1 along the
    /// track), like the colour picker's hue bar, with <paramref name="text"/> for the value. Returns the new value.
    /// </summary>
    public float ColorSlider(string id, RectangleF rect, string label, float value, float min, float max, Func<float, string> text, Func<float, Color> colorAt,
        string hint = null)
    {
        var track = SliderTrack(id, rect, label, ref value, min, max, hint, out var hovered, out var fraction);
        var bar = new RectangleF(track.X, track.Center.Y - Px(7), track.Width, Px(14));
        const int segments = 32;
        for (var i = 0; i < segments; i++)
        {
            var from = bar.X + bar.Width * i / segments;
            var to = bar.X + bar.Width * (i + 1) / segments;
            Fill(new RectangleF(from, bar.Y, to - from + 1, bar.Height), colorAt((i + 0.5f) / segments));
        }

        Outline(bar, Theme.Border);
        var x = bar.X + bar.Width * fraction;
        var marker = new RectangleF(x - Px(3), bar.Y - Px(4), Px(6), bar.Height + Px(8));
        Fill(marker, Color.Black * 0.8f);
        Fill(new RectangleF(marker.X + Px(1.5f), marker.Y + Px(1.5f), marker.Width - Px(3), marker.Height - Px(3)),
            hovered || activeSlider == id ? Theme.TextBright : Theme.Text);

        Label(new Vector2(rect.Right, rect.Center.Y), text(value), Theme.Text, MyGuiDrawAlignEnum.HORISONTAL_RIGHT_AND_VERTICAL_CENTER);
        return value;
    }

    /// <summary>The slider with this id is being dragged.</summary>
    public bool IsSliding(string id) => activeSlider == id;

    /// <summary>The label, and the track a slider's value follows while it is dragged.</summary>
    private RectangleF SliderTrack(string id, RectangleF rect, string label, ref float value, float min, float max, string hint, out bool hovered, out float fraction)
    {
        var labelWidth = Px(90);
        var valueWidth = Px(56);
        Label(new Vector2(rect.X, rect.Center.Y), label, Theme.Text, MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_CENTER);

        var track = new RectangleF(rect.X + labelWidth, rect.Y, rect.Width - labelWidth - valueWidth, rect.Height);
        hovered = Interact(track, hint);
        if (hovered && MyInput.Static.IsNewLeftMousePressed())
            activeSlider = id;

        if (activeSlider == id && HasMouse && track.Width > 0)
            value = min + MathHelper.Clamp((Mouse.X - track.X) / track.Width, 0f, 1f) * (max - min);

        fraction = max > min ? MathHelper.Clamp((value - min) / (max - min), 0f, 1f) : 0f;
        return track;
    }

    /// <summary>A check box with a label. Returns the new value.</summary>
    public bool Checkbox(RectangleF rect, string label, bool value, string hint = null)
    {
        var hovered = Interact(rect, hint);
        var box = Px(14);
        var boxRect = new RectangleF(rect.X, rect.Center.Y - box / 2, box, box);
        Fill(boxRect, hovered ? Theme.ButtonHover : Theme.Button);
        Outline(boxRect, value ? Theme.AccentDim : hovered ? Theme.BorderHover : Theme.Border);
        if (value)
            Fill(new RectangleF(boxRect.X + Px(3), boxRect.Y + Px(3), box - Px(6), box - Px(6)), Theme.Accent);

        Label(new Vector2(boxRect.Right + Px(8), rect.Center.Y), label, hovered ? Theme.TextBright : Theme.Text,
            MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_CENTER);

        return hovered && MyInput.Static.IsNewLeftMousePressed() ? !value : value;
    }

    /// <summary>A list row with a left aligned label, optionally with the game's "new content" marker. Returns true when clicked.</summary>
    public bool ListItem(RectangleF rect, string label, bool selected, bool isNew = false)
    {
        var hovered = Interact(rect, null);
        if (selected || hovered)
            Fill(rect, selected ? Theme.ButtonActive : Theme.ButtonHover);
        if (selected)
            Fill(new RectangleF(rect.X, rect.Y, Px(2), rect.Height), Theme.Accent);

        Label(new Vector2(rect.X + Px(8), rect.Center.Y), label, selected || hovered ? Theme.TextBright : Theme.Text,
            MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_CENTER, rect.Width - Px(12));

        if (isNew)
        {
            // As MyGuiControlListbox draws it: a corner marker at the right of the row, over the row's fill
            var markerHeight = rect.Height / 3f;
            var markerWidth = rect.Height / 4f;
            TextureLayers(new RectangleF(rect.Right - markerWidth, rect.Y + rect.Height / 4f, markerWidth, markerHeight),
                new[] { "Textures\\GUI\\Controls\\GMenu_group_new.dds" }, Color.White);
        }

        return hovered && MyInput.Static.IsNewLeftMousePressed();
    }

    /// <summary>Draws game textures by path, in order, like the game draws a grid item's icon layers.</summary>
    public void TextureLayers(RectangleF rect, string[] textures, Color color)
    {
        if (textures == null)
            return;

        var destination = ToRectangle(rect);
        foreach (var texture in textures)
        {
            if (!string.IsNullOrEmpty(texture))
                MyGuiManager.DrawSpriteBatch(texture, destination, color, ignoreBounds: false, waitTillLoaded: false);
        }
    }

    /// <summary>
    /// A tile like the G menu's: icon layers, the variant marker at the top right and a DLC icon at the bottom right
    /// (placed as MyGuiControlGrid places them). Disabled tiles are dimmed but still report presses.
    /// Returns true on the frame the tile is pressed.
    /// </summary>
    public bool TextureTile(RectangleF rect, string[] icons, string subIcon, string cornerIcon, bool enabled, bool selected, string hint,
        bool isNew = false)
    {
        var hovered = Interact(rect, hint);
        Fill(rect, isNew && !hovered ? Theme.ButtonNew : ButtonColor(hovered, false));

        var tint = enabled ? Color.White : Color.White * 0.35f;
        TextureLayers(rect, icons, tint);

        var size = rect.Width / 3;
        if (!string.IsNullOrEmpty(subIcon))
        {
            var right = rect.X + rect.Width * 8 / 9;
            var bottom = rect.Y + rect.Height * 4 / 9;
            TextureLayers(new RectangleF(right - size, bottom - size, size, size), new[] { subIcon }, tint);
        }

        if (!string.IsNullOrEmpty(cornerIcon))
        {
            var cornerSize = rect.Width / 3.5f;
            TextureLayers(new RectangleF(rect.Right - cornerSize, rect.Bottom - cornerSize, cornerSize, cornerSize), new[] { cornerIcon }, tint);
        }

        if (selected)
            Outline(rect, Theme.Accent, 2);
        else if (hovered || (dragging && HasMouse && rect.Contains(Mouse)))
            Outline(rect, Theme.BorderHover);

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
            Outline(rect, Theme.BorderHover);

        return hovered && MyInput.Static.IsNewLeftMousePressed();
    }

    /// <summary>
    /// Single line text input with the game's textbox editing: caret, selection (Shift, mouse drag, double click,
    /// Ctrl + A), key repeat, word jumps and deletes with Ctrl, clipboard, and an X button to clear it.
    /// Click to focus, click elsewhere or Esc to leave. Returns true if the text changed this frame.
    /// </summary>
    public bool TextBox(string id, RectangleF rect, StringBuilder text, string placeholder)
    {
        if (!textFields.TryGetValue(id, out var state))
            textFields[id] = state = new TextFieldState();

        var input = MyInput.Static;
        var hovered = Interact(rect, null);
        var clearRect = new RectangleF(rect.Right - rect.Height, rect.Y, rect.Height, rect.Height);
        var showClear = text.Length > 0;
        var textX = rect.X + Px(8);
        var textWidth = rect.Width - Px(16) - (showClear ? clearRect.Width : 0);
        var changed = false;
        state.Clamp(text);

        if (input.IsNewLeftMousePressed())
        {
            if (showClear && IsHovered(clearRect))
            {
                text.Clear();
                state.Caret = state.Anchor = 0;
                focusedId = id;
                changed = true;
            }
            else if (hovered)
            {
                var wasFocused = focusedId == id;
                focusedId = id;
                var now = MySandboxGame.TotalGamePlayTimeInMilliseconds;
                if (wasFocused && now - state.LastClickTime < 400)
                {
                    state.SelectAll(text);
                }
                else
                {
                    state.Caret = IndexAt(text, Mouse.X - textX);
                    if (!input.IsAnyShiftKeyPressed())
                        state.Anchor = state.Caret;
                    state.Dragging = true;
                }

                state.LastClickTime = now;
            }
            else if (focusedId == id)
            {
                focusedId = null;
            }
        }

        if (state.Dragging)
        {
            if (input.IsLeftMousePressed() && HasMouse)
                state.Caret = IndexAt(text, Mouse.X - textX);
            else
                state.Dragging = false;
        }

        var focused = focusedId == id;
        if (focused)
            changed |= state.HandleKeys(input, text);

        Fill(rect, focused ? Theme.ButtonPressed : Theme.Button);
        Outline(rect, focused ? Theme.AccentDim : hovered ? Theme.BorderHover : Theme.Border);

        if (text.Length == 0 && !focused)
        {
            Label(new Vector2(textX, rect.Center.Y), placeholder, Theme.TextDim, MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_CENTER);
        }
        else
        {
            var value = text.ToString();
            var caretHeight = LineHeight * 0.8f;
            if (focused && state.HasSelection)
            {
                var from = textX + MeasureText(value.Substring(0, state.SelectionStart)).X;
                var to = Math.Min(textX + MeasureText(value.Substring(0, state.SelectionEnd)).X, textX + textWidth);
                Fill(new RectangleF(from, rect.Center.Y - caretHeight / 2, Math.Max(0, to - from), caretHeight), Theme.ButtonActive);
            }

            Label(new Vector2(textX, rect.Center.Y), value, Theme.TextBright, MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_CENTER, textWidth);

            var caretVisible = MySandboxGame.TotalGamePlayTimeInMilliseconds / 500 % 2 == 0;
            if (focused && caretVisible && !state.HasSelection)
            {
                var caretX = Math.Min(textX + MeasureText(value.Substring(0, state.Caret)).X + Px(1), textX + textWidth);
                Fill(new RectangleF(caretX, rect.Center.Y - caretHeight / 2, Px(1.5f), caretHeight), Theme.TextBright);
            }
        }

        if (showClear)
        {
            var clearHovered = IsHovered(clearRect);
            if (clearHovered)
                tooltip = "Clear";
            Label(clearRect.Center, "x", clearHovered ? Theme.TextBright : Theme.TextDim, MyGuiDrawAlignEnum.HORISONTAL_CENTER_AND_VERTICAL_CENTER);
        }

        return changed;
    }

    /// <summary>Caret index closest to a horizontal offset into the text.</summary>
    private int IndexAt(StringBuilder text, float offset)
    {
        var value = text.ToString();
        var previous = 0f;
        for (var i = 1; i <= value.Length; i++)
        {
            var width = MeasureText(value.Substring(0, i)).X;
            if (offset < (previous + width) / 2)
                return i - 1;
            previous = width;
        }

        return value.Length;
    }

    #endregion

    private bool Interact(RectangleF rect, string hint, Vector2? hintAt = null)
    {
        var hovered = IsHovered(rect);
        if (hovered)
        {
            overUiThisFrame = true;
            if (hint != null)
            {
                tooltip = hint;
                tooltipAt = hintAt;
            }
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

    /// <summary>
    /// A tooltip. Several lines make a titled one: the first line is the title (a tab, then its shortcut), each
    /// further line a "key: what it does" row.
    /// </summary>
    private void DrawTooltip(string text)
    {
        if (text.IndexOf('\n') >= 0)
        {
            DrawRichTooltip(text);
            return;
        }

        var size = MeasureText(text) + new Vector2(Px(16), Px(8));
        var position = tooltipAt ?? Mouse + new Vector2(Px(16), Px(20));

        // Keep it on screen
        if (position.X + size.X > Screen.Right)
            position.X = Screen.Right - size.X;
        if (position.Y + size.Y > Screen.Bottom)
            position.Y = Mouse.Y - size.Y - Px(4);

        var rect = new RectangleF(position, size);
        Fill(rect, Theme.Tooltip);
        Outline(rect, Theme.Border);
        Label(rect.Center, text, Theme.Text, MyGuiDrawAlignEnum.HORISONTAL_CENTER_AND_VERTICAL_CENTER);
    }

    private void DrawRichTooltip(string text)
    {
        var lines = text.Split('\n');
        var title = lines[0];
        var shortcut = "";
        var tab = title.IndexOf('\t');
        if (tab >= 0)
        {
            shortcut = title.Substring(tab + 1);
            title = title.Substring(0, tab);
        }

        var rows = new (string Key, string Action)[lines.Length - 1];
        var keyWidth = 0f;
        var actionWidth = 0f;
        for (var i = 1; i < lines.Length; i++)
        {
            var split = lines[i].IndexOf(": ", StringComparison.Ordinal);
            rows[i - 1] = split < 0 ? ("", lines[i]) : (lines[i].Substring(0, split), lines[i].Substring(split + 2));
            keyWidth = Math.Max(keyWidth, MeasureText(rows[i - 1].Key).X);
            actionWidth = Math.Max(actionWidth, MeasureText(rows[i - 1].Action).X);
        }

        var padding = Px(10);
        var columnGap = keyWidth > 0 ? Px(14) : 0;
        var rowHeight = Px(20);
        var shortcutWidth = shortcut.Length > 0 ? CaptionWidth(shortcut) + Px(16) : 0;
        var width = 2 * padding + Math.Max(MeasureText(title).X + shortcutWidth, keyWidth + columnGap + actionWidth);
        var height = 2 * padding + rowHeight + Px(6) + rows.Length * rowHeight;

        var position = tooltipAt ?? Mouse + new Vector2(Px(18), Px(14));
        if (position.X + width > Screen.Right)
            position.X = tooltipAt.HasValue ? Screen.Right - width : Mouse.X - width - Px(8);
        if (position.Y + height > Screen.Bottom)
            position.Y = Screen.Bottom - height;

        var rect = new RectangleF(position.X, position.Y, width, height);
        Fill(rect, Theme.Tooltip);
        Outline(rect, Theme.Border);

        var y = rect.Y + padding + rowHeight / 2;
        Label(new Vector2(rect.X + padding, y), title, Theme.TextBright, MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_CENTER);
        if (shortcut.Length > 0)
            Caption(new Vector2(rect.Right - padding, y), shortcut, Theme.Accent, MyGuiDrawAlignEnum.HORISONTAL_RIGHT_AND_VERTICAL_CENTER);

        y += rowHeight + Px(6);
        foreach (var (key, action) in rows)
        {
            Label(new Vector2(rect.X + padding, y), key, Theme.Text, MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_CENTER);
            Label(new Vector2(rect.X + padding + keyWidth + columnGap, y), action, Theme.TextDim, MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_CENTER);
            y += rowHeight;
        }
    }

    /// <summary>
    /// Snaps the edges to pixels rather than the position and the size apart, so shapes that share an edge (a fill
    /// and its outline) end on the same pixel. Anything not empty keeps at least one pixel.
    /// </summary>
    /// <remarks>
    /// The game's sprite vertices hold the position and the size as half-precision floats, which store no odd
    /// numbers from 2048 on (and only every fourth from 4096). Such a left or top edge goes up to one they store,
    /// and the size shrinks to keep the right or bottom edge where it was (a one pixel line moves over by a pixel
    /// instead). Otherwise the renderer rounds the position either way and a box shifts a pixel away from its
    /// outline.
    /// </remarks>
    private static Rectangle ToRectangle(RectangleF rect)
    {
        var left = HalfCeiling((int)Math.Round(rect.X));
        var top = HalfCeiling((int)Math.Round(rect.Y));
        var right = Math.Max((int)Math.Round(rect.Right), rect.Width > 0 ? left + 1 : left);
        var bottom = Math.Max((int)Math.Round(rect.Bottom), rect.Height > 0 ? top + 1 : top);
        return new Rectangle(left, top, HalfCeiling(right - left), HalfCeiling(bottom - top));
    }

    private static int HalfCeiling(int value) => (int)Math.Ceiling(value / (double)HalfStep(value)) * HalfStep(value);

    /// <summary>The spacing of the whole numbers a half-precision float stores around the value: 1 below 2048, doubling at each power of two above.</summary>
    private static int HalfStep(int value)
    {
        var step = 1;
        for (var magnitude = Math.Abs(value); magnitude >= 2048; magnitude /= 2)
            step *= 2;
        return step;
    }
}
