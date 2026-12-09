using System;
using Sandbox.Game.Entities;
using VRageMath;

namespace ClientPlugin.Editor;

/// <summary>
/// The grid shown while the keys move the orbit pivot: lines in the plane through the pivot square to the orbit's up
/// axis, on the cell edges of the grid being edited (or every 2.5 m of the world without one), so they stay put while
/// the pivot moves over them. They fade out towards the edge of a disc around the pivot.
/// </summary>
public static class MotionGrid
{
    // The disc's radius, as a part of the camera's distance from the pivot
    private const double RadiusFactor = 0.7;

    // About this many lines cross the disc's radius at most, the spacing grows in steps of 1, 2, 5, 10... cells
    private const double MaxLinesPerRadius = 14;

    // Each line is drawn in pieces, each with the opacity of its middle
    private const int Pieces = 12;

    private const float WidthScale = 0.8f;

    private static readonly Color LightLine = new Color(225, 232, 240);
    private static readonly Color DarkLine = new Color(40, 46, 54);

    public static void Draw(ScreenLines lines, OrbitCamera camera, MyCubeGrid grid, float opacity)
    {
        var frame = camera.Frame;
        var u = frame.Right;
        var v = frame.Backward;
        var pivot = camera.Pivot;
        var radius = Math.Max(camera.Distance * RadiusFactor, 1.0);

        // The cell edges of the grid: half a cell off its origin, along its axes (the orbit frame's axes are some of them)
        var cell = grid != null && !grid.MarkedForClose ? grid.GridSize : 2.5;
        var origin = grid != null && !grid.MarkedForClose ? grid.PositionComp.WorldMatrixRef.Translation : Vector3D.Zero;
        var spacing = cell * SpacingSteps(radius / cell);
        var edge = origin + (u + v) * (cell / 2);

        // The pivot in the plane's coordinates, measured from a line crossing
        var offset = pivot - edge;
        var pu = Vector3D.Dot(offset, u);
        var pv = Vector3D.Dot(offset, v);
        var center = pivot - u * pu - v * pv;

        var color = Config.Current.Background == SceneBackground.White ? DarkLine : LightLine;
        DrawFamily(lines, center, u, v, pu, pv, spacing, radius, color, opacity);
        DrawFamily(lines, center, v, u, pv, pu, spacing, radius, color, opacity);
    }

    /// <summary>How many cells apart the lines are: 1, 2, 5, 10, 20, 50... so no more than about <see cref="MaxLinesPerRadius"/> fit the radius.</summary>
    private static double SpacingSteps(double radiusInCells)
    {
        var step = 1.0;
        while (radiusInCells / step > MaxLinesPerRadius)
        {
            var digit = Math.Round(step / Math.Pow(10, Math.Floor(Math.Log10(step))));
            step *= digit == 2 ? 2.5 : 2;
        }

        return step;
    }

    /// <summary>
    /// The lines across <paramref name="across"/>, one every <paramref name="spacing"/> along it, each running along
    /// <paramref name="along"/> through the disc. <paramref name="center"/> is a line crossing in the plane,
    /// (<paramref name="pa"/>, <paramref name="pb"/>) the pivot's position from it.
    /// </summary>
    private static void DrawFamily(ScreenLines lines, Vector3D center, Vector3D across, Vector3D along, double pa, double pb, double spacing,
        double radius, Color color, float opacity)
    {
        var first = (int)Math.Ceiling((pa - radius) / spacing);
        var last = (int)Math.Floor((pa + radius) / spacing);
        for (var i = first; i <= last; i++)
        {
            var a = i * spacing;
            var distance = a - pa;
            var halfLength = Math.Sqrt(Math.Max(0, radius * radius - distance * distance));
            if (halfLength <= 0)
                continue;

            var start = pb - halfLength;
            var pieceLength = 2 * halfLength / Pieces;
            for (var p = 0; p < Pieces; p++)
            {
                var from = start + p * pieceLength;
                var middle = from + pieceLength / 2 - pb;
                var fade = 1 - Math.Sqrt(distance * distance + middle * middle) / radius;
                if (fade <= 0)
                    continue;

                var alpha = (float)(fade * fade) * opacity * 0.8f;
                lines.Add(center + across * a + along * from, center + across * a + along * (from + pieceLength), new Color(color, alpha), WidthScale);
            }
        }
    }
}
