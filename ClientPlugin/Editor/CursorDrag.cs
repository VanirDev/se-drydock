using System;
using VRage.Input;
using VRage.Utils;
using VRageMath;

namespace ClientPlugin.Editor;

/// <summary>
/// How far the mouse moves each frame during a drag that hides the cursor, without the cursor ever reaching the edge
/// of the window.
/// <para>
/// The cursor is read and moved in window pixels, the space the game moves it in: the game's mouse position is scaled
/// by its UI scale and its cursor warp is not, so the two only agree at 100%. Each frame counts from where the cursor
/// was read the frame before, never from where it was sent, so a warp that lands off target, late or not at all costs
/// at most one small step and never adds up to a drift. The cursor goes back to the middle of the window only when it
/// strays towards an edge, and back to where the drag started when the drag ends.
/// </para>
/// </summary>
public sealed class CursorDrag
{
    // How far the cursor may stray from the middle of the window, as a share of half its width or height
    private const float MaxStray = 0.5f;

    private Vector2 start;
    private Vector2 last;

    // Where the cursor was sent and has not been read since, null while no warp is under way
    private Vector2? sentTo;

    public void Begin(IMyInput input)
    {
        start = last = input.GetRawMousePosition();
        sentTo = null;
        // TEMP diagnostic for #47
        MyLog.Default.WriteLine($"{Plugin.Name} drag: begin raw={start} scaled={input.GetMousePosition()} area={input.GetMouseAreaSize()}");
    }

    /// <summary>How far the mouse moved since the last frame, in window pixels.</summary>
    public Vector2 Step(IMyInput input)
    {
        var position = input.GetRawMousePosition();
        var delta = position - last;
        if (sentTo.HasValue)
        {
            // Nearer to where the cursor was sent than to where it was: the warp landed, so the step starts there
            var sinceWarp = position - sentTo.Value;
            // TEMP diagnostic for #47
            MyLog.Default.WriteLine($"{Plugin.Name} drag: sent {sentTo.Value}, read back {position} (scaled {input.GetMousePosition()}), last {last}");
            if (sinceWarp.LengthSquared() <= delta.LengthSquared())
            {
                delta = sinceWarp;
                sentTo = null;
            }
        }

        last = position;

        var middle = input.GetMouseAreaSize() / 2;
        if (!sentTo.HasValue && Strays(position - middle, middle))
        {
            var target = new Vector2((int)middle.X, (int)middle.Y);
            input.SetMousePosition((int)target.X, (int)target.Y);
            sentTo = target;
        }

        return delta;
    }

    /// <summary>Puts the cursor back where the drag started.</summary>
    public void End(IMyInput input) => input.SetMousePosition((int)start.X, (int)start.Y);

    private static bool Strays(Vector2 offset, Vector2 halfSize) =>
        Math.Abs(offset.X) > halfSize.X * MaxStray || Math.Abs(offset.Y) > halfSize.Y * MaxStray;
}
