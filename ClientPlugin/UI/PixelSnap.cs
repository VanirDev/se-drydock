using System;
using VRageMath;

namespace ClientPlugin.UI;

/// <summary>Screen rectangles on whole pixels that the game's sprite renderer draws where they are.</summary>
internal static class PixelSnap
{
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
    public static Rectangle ToRectangle(RectangleF rect)
    {
        var left = HalfCeiling((int)Math.Round(rect.X));
        var top = HalfCeiling((int)Math.Round(rect.Y));
        var right = Math.Max((int)Math.Round(rect.Right), rect.Width > 0 ? left + 1 : left);
        var bottom = Math.Max((int)Math.Round(rect.Bottom), rect.Height > 0 ? top + 1 : top);
        return new Rectangle(left, top, HalfCeiling(right - left), HalfCeiling(bottom - top));
    }

    /// <summary>The pixel at or after <paramref name="value"/> that a half-precision float stores.</summary>
    public static int HalfCeiling(int value) => (int)Math.Ceiling(value / (double)HalfStep(value)) * HalfStep(value);

    /// <summary>The spacing of the whole numbers a half-precision float stores around the value: 1 below 2048, doubling at each power of two above.</summary>
    private static int HalfStep(int value)
    {
        var step = 1;
        for (var magnitude = Math.Abs(value); magnitude >= 2048; magnitude /= 2)
            step *= 2;
        return step;
    }
}
