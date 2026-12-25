using System;
using System.Collections.Generic;
using VRageMath;

namespace ClientPlugin.UI;

/// <summary>Convex polygons on the screen: the outline around a set of points, and filling it.</summary>
internal static class ConvexPolygon
{
    /// <summary>The corners of the smallest convex polygon around the points, in order around it. Sorts the points.</summary>
    public static void Hull(List<Vector2> points, List<Vector2> result)
    {
        points.Sort((a, b) => a.X != b.X ? a.X.CompareTo(b.X) : a.Y.CompareTo(b.Y));
        result.Clear();
        for (var pass = 0; pass < 2; pass++)
        {
            var start = result.Count;
            for (var i = 0; i < points.Count; i++)
            {
                var point = points[pass == 0 ? i : points.Count - 1 - i];
                while (result.Count >= start + 2 && Cross(result[result.Count - 2], result[result.Count - 1], point) <= 0)
                    result.RemoveAt(result.Count - 1);
                result.Add(point);
            }

            result.RemoveAt(result.Count - 1);
        }
    }

    /// <summary>Fills a convex polygon one row of pixels at a time (two from 2048 down, where the sprite renderer stores only even rows).</summary>
    public static void Fill(Ui ui, List<Vector2> polygon, Color color)
    {
        if (polygon.Count < 3)
            return;

        var top = float.MaxValue;
        var bottom = float.MinValue;
        foreach (var point in polygon)
        {
            top = Math.Min(top, point.Y);
            bottom = Math.Max(bottom, point.Y);
        }

        var screen = ui.Screen;
        var y = (int)Math.Round(Math.Max(top, screen.Y));
        var end = (int)Math.Round(Math.Min(bottom, screen.Bottom));
        while (y < end)
        {
            var step = PixelSnap.HalfStep(y);
            y = PixelSnap.HalfCeiling(y);
            var at = y + step / 2f;
            var left = float.MaxValue;
            var right = float.MinValue;
            for (var i = 0; i < polygon.Count; i++)
            {
                var a = polygon[i];
                var b = polygon[(i + 1) % polygon.Count];
                if ((a.Y > at) == (b.Y > at))
                    continue;

                var x = a.X + (at - a.Y) / (b.Y - a.Y) * (b.X - a.X);
                left = Math.Min(left, x);
                right = Math.Max(right, x);
            }

            if (right > left)
                ui.Fill(new RectangleF(left, y, right - left, step), color);
            y += step;
        }
    }

    private static float Cross(Vector2 o, Vector2 a, Vector2 b) => (a.X - o.X) * (b.Y - o.Y) - (a.Y - o.Y) * (b.X - o.X);
}
