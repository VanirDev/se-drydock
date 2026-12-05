using System;
using ClientPlugin.UI;
using VRageMath;

namespace ClientPlugin.Editor;

public enum GizmoMode
{
    Move,
    Rotate,
}

/// <summary>
/// The move and rotate handles on the selection, in the grid's axes: arrows and plane squares move in whole cells,
/// rings turn in quarter turns. Drawn in screen space at a constant size, on top of the ship.
/// </summary>
public sealed class TransformGizmo
{
    private const float ArrowPixels = 110f;
    private const float RingPixels = 95f;
    private const float PickPixels = 9f;
    private const int RingSegments = 64;

    public static readonly Color[] AxisColors = { new Color(235, 75, 75), new Color(110, 215, 80), new Color(75, 140, 245) };
    private static readonly Color HoverColor = new Color(255, 220, 80);
    private static readonly string[] AxisNames = { "X", "Y", "Z" };

    // Layout for the current frame
    private Vector3D origin;
    private readonly Vector3D[] axes = new Vector3D[3];
    private double gridSize;
    private double arrowLength;
    private double ringRadius;
    private float scale = 1f;

    // Dragging
    private Handle dragHandle = Handle.None;
    private Vector3D dragOrigin;
    private double dragStart;
    private Vector3D dragPlaneStart;
    private Vector3D dragRingStart;
    private int lastTurns;
    private Vector3I lastCells;

    public enum Handle
    {
        None,
        AxisX,
        AxisY,
        AxisZ,
        PlaneYZ,
        PlaneXZ,
        PlaneXY,
        RingX,
        RingY,
        RingZ,
    }

    public Handle Hovered { get; private set; } = Handle.None;

    public bool IsDragging => dragHandle != Handle.None;

    public Handle Dragging => dragHandle;

    /// <summary>Places the gizmo for this frame: at <paramref name="center"/>, along the axes of the grid's world matrix.</summary>
    public void Layout(Vector3D center, MatrixD gridWorld, float gridCellSize, float uiScale)
    {
        origin = center;
        axes[0] = Vector3D.Normalize(gridWorld.Right);
        axes[1] = Vector3D.Normalize(gridWorld.Up);
        axes[2] = Vector3D.Normalize(gridWorld.Backward);
        gridSize = gridCellSize;
        scale = uiScale;

        var perPixel = Screen3D.WorldPerPixel(center);
        arrowLength = ArrowPixels * uiScale * perPixel;
        ringRadius = RingPixels * uiScale * perPixel;
    }

    public void UpdateHover(GizmoMode mode, Vector2 mouse, bool mouseAvailable)
    {
        Hovered = mouseAvailable && !IsDragging ? HitTest(mode, mouse) : Handle.None;
    }

    private Handle HitTest(GizmoMode mode, Vector2 mouse)
    {
        var best = Handle.None;
        var bestDistance = PickPixels * scale;

        if (mode == GizmoMode.Move)
        {
            // Plane squares win inside their area
            for (var i = 0; i < 3; i++)
            {
                if (PointInQuad(mouse, PlaneQuad(i)))
                    return Handle.PlaneYZ + i;
            }

            for (var i = 0; i < 3; i++)
            {
                if (!Screen3D.TryProjectSegment(origin, origin + axes[i] * arrowLength, out var a, out var b))
                    continue;

                var distance = Screen3D.DistanceToSegment(mouse, a, b);
                if (distance < bestDistance)
                {
                    bestDistance = distance;
                    best = Handle.AxisX + i;
                }
            }

            return best;
        }

        for (var i = 0; i < 3; i++)
        {
            Vector2? previous = null;
            for (var s = 0; s <= RingSegments; s++)
            {
                if (!Screen3D.TryProject(RingPoint(i, s * MathHelper.TwoPi / RingSegments), out var point))
                {
                    previous = null;
                    continue;
                }

                if (previous.HasValue)
                {
                    var distance = Screen3D.DistanceToSegment(mouse, previous.Value, point);
                    if (distance < bestDistance)
                    {
                        bestDistance = distance;
                        best = Handle.RingX + i;
                    }
                }

                previous = point;
            }
        }

        return best;
    }

    private Vector3D RingPoint(int axis, double angle)
    {
        var u = axes[(axis + 1) % 3];
        var v = axes[(axis + 2) % 3];
        return origin + (u * Math.Cos(angle) + v * Math.Sin(angle)) * ringRadius;
    }

    /// <summary>The square for moving in the plane across axis <paramref name="normalAxis"/>, as screen points.</summary>
    private Vector2[] PlaneQuad(int normalAxis)
    {
        var u = axes[(normalAxis + 1) % 3] * arrowLength;
        var v = axes[(normalAxis + 2) % 3] * arrowLength;
        var world = new[]
        {
            origin + u * 0.25 + v * 0.25,
            origin + u * 0.5 + v * 0.25,
            origin + u * 0.5 + v * 0.5,
            origin + u * 0.25 + v * 0.5,
        };

        var result = new Vector2[4];
        for (var i = 0; i < 4; i++)
        {
            if (!Screen3D.TryProject(world[i], out result[i]))
                return null;
        }

        return result;
    }

    private static bool PointInQuad(Vector2 point, Vector2[] quad)
    {
        if (quad == null)
            return false;

        // Same side of all four edges (either winding)
        var sign = 0;
        for (var i = 0; i < 4; i++)
        {
            var a = quad[i];
            var b = quad[(i + 1) % 4];
            var cross = (b.X - a.X) * (point.Y - a.Y) - (b.Y - a.Y) * (point.X - a.X);
            var side = Math.Sign(cross);
            if (side == 0)
                continue;
            if (sign == 0)
                sign = side;
            else if (side != sign)
                return false;
        }

        return true;
    }

    #region Dragging

    /// <summary>Starts dragging the hovered handle, false if no handle is hovered or the ray is unusable.</summary>
    public bool BeginDrag(RayD ray)
    {
        var handle = Hovered;
        if (handle == Handle.None)
            return false;

        dragOrigin = origin;
        lastCells = Vector3I.Zero;
        lastTurns = 0;

        if (handle >= Handle.AxisX && handle <= Handle.AxisZ)
        {
            if (!Screen3D.ClosestOnLine(origin, axes[handle - Handle.AxisX], ray, out dragStart))
                return false;
        }
        else if (handle >= Handle.PlaneYZ && handle <= Handle.PlaneXY)
        {
            if (!Screen3D.IntersectPlane(origin, axes[handle - Handle.PlaneYZ], ray, out dragPlaneStart))
                return false;
        }
        else
        {
            if (!Screen3D.IntersectPlane(origin, axes[handle - Handle.RingX], ray, out var hit))
                return false;
            dragRingStart = hit - origin;
        }

        dragHandle = handle;
        return true;
    }

    public void EndDrag() => dragHandle = Handle.None;

    /// <summary>Whole cells moved since the drag started, along the grid's axes.</summary>
    public Vector3I DragCells(RayD ray)
    {
        if (dragHandle >= Handle.AxisX && dragHandle <= Handle.AxisZ)
        {
            var axis = dragHandle - Handle.AxisX;
            if (Screen3D.ClosestOnLine(dragOrigin, axes[axis], ray, out var s))
            {
                var cells = (int)Math.Round((s - dragStart) / gridSize);
                lastCells = axis == 0 ? new Vector3I(cells, 0, 0) : axis == 1 ? new Vector3I(0, cells, 0) : new Vector3I(0, 0, cells);
            }
        }
        else if (dragHandle >= Handle.PlaneYZ && dragHandle <= Handle.PlaneXY)
        {
            var normal = dragHandle - Handle.PlaneYZ;
            if (Screen3D.IntersectPlane(dragOrigin, axes[normal], ray, out var hit))
            {
                var delta = hit - dragPlaneStart;
                var result = Vector3I.Zero;
                for (var i = 0; i < 3; i++)
                {
                    if (i != normal)
                        result[i] = (int)Math.Round(Vector3D.Dot(delta, axes[i]) / gridSize);
                }

                lastCells = result;
            }
        }

        return lastCells;
    }

    /// <summary>Quarter turns since the drag started, and the ring's axis.</summary>
    public int DragTurns(RayD ray, out int axis)
    {
        axis = Math.Max(0, dragHandle - Handle.RingX);
        if (dragHandle < Handle.RingX)
            return 0;

        var normal = axes[axis];
        if (Screen3D.IntersectPlane(dragOrigin, normal, ray, out var hit))
        {
            var current = hit - dragOrigin;
            var angle = Math.Atan2(Vector3D.Dot(Vector3D.Cross(dragRingStart, current), normal), Vector3D.Dot(dragRingStart, current));
            lastTurns = (int)Math.Round(angle / MathHelper.PiOver2);
        }

        return lastTurns;
    }

    #endregion

    #region Drawing

    public void Draw(Ui ui, GizmoMode mode)
    {
        var thickness = Math.Max(2f, 3f * scale);
        if (mode == GizmoMode.Move)
            DrawMove(ui, thickness);
        else
            DrawRotate(ui, thickness);
    }

    private Color HandleColor(Handle handle, int axis, float alpha = 1f)
    {
        var active = dragHandle == handle || (dragHandle == Handle.None && Hovered == handle);
        return (active ? HoverColor : AxisColors[axis]) * alpha;
    }

    private void DrawMove(Ui ui, float thickness)
    {
        // Plane squares
        for (var i = 0; i < 3; i++)
        {
            var quad = PlaneQuad(i);
            if (quad == null)
                continue;

            var handle = Handle.PlaneYZ + i;
            var active = dragHandle == handle || (dragHandle == Handle.None && Hovered == handle);
            var color = active ? HoverColor : AxisColors[i] * 0.85f;
            FillQuad(ui, quad, color * (active ? 0.6f : 0.45f));
            for (var e = 0; e < 4; e++)
                ui.Line(quad[e], quad[(e + 1) % 4], color, Math.Max(1f, thickness / 2));
        }

        // Arrows, drawn furthest first
        var order = new[] { 0, 1, 2 };
        Array.Sort(order, (a, b) => -Screen3D.Depth(origin + axes[a]).CompareTo(Screen3D.Depth(origin + axes[b])));
        foreach (var i in order)
        {
            var handle = Handle.AxisX + i;
            if (dragHandle != Handle.None && dragHandle != handle && !(dragHandle >= Handle.PlaneYZ && dragHandle - Handle.PlaneYZ != i))
                continue;

            var color = HandleColor(handle, i);
            var tip = origin + axes[i] * arrowLength;
            var headBase = origin + axes[i] * arrowLength * 0.8;
            if (!Screen3D.TryProjectSegment(origin, tip, out var a, out var b) || !Screen3D.TryProject(headBase, out var c))
                continue;

            ui.Line(a, c, color, thickness);
            ui.Arrowhead(c, b, 7f * scale, color);
            ui.Label(b + Vector2.Normalize(b - a + new Vector2(0.001f)) * 12f * scale, AxisNames[i], color,
                VRage.Utils.MyGuiDrawAlignEnum.HORISONTAL_CENTER_AND_VERTICAL_CENTER);
        }

        // While dragging an arrow, its axis as a long guide line
        if (dragHandle >= Handle.AxisX && dragHandle <= Handle.AxisZ)
        {
            var axis = axes[dragHandle - Handle.AxisX];
            var reach = arrowLength * 20;
            Screen3D.Line(ui, dragOrigin - axis * reach, dragOrigin + axis * reach, AxisColors[dragHandle - Handle.AxisX] * 0.5f, 1f);
        }

        if (Screen3D.TryProject(origin, out var center))
            ui.Square(center, 6f * scale, Color.White * 0.9f);
    }

    private void DrawRotate(Ui ui, float thickness)
    {
        for (var i = 0; i < 3; i++)
        {
            var handle = Handle.RingX + i;
            if (dragHandle != Handle.None && dragHandle != handle)
                continue;

            var color = HandleColor(handle, i);
            Vector2? previous = null;
            for (var s = 0; s <= RingSegments; s++)
            {
                var world = RingPoint(i, s * MathHelper.TwoPi / RingSegments);
                if (!Screen3D.TryProject(world, out var point))
                {
                    previous = null;
                    continue;
                }

                // The back half of the ring is fainter
                var behind = Screen3D.Depth(world) > Screen3D.Depth(origin) + ringRadius * 0.05;
                if (previous.HasValue)
                    ui.Line(previous.Value, point, behind && dragHandle == Handle.None ? color * 0.45f : color, thickness, joined: true);
                previous = point;
            }
        }

        // While turning: where the drag started and where the turn has got to
        if (dragHandle >= Handle.RingX)
        {
            var axis = dragHandle - Handle.RingX;
            var start = Vector3D.Normalize(dragRingStart);
            var rotation = MatrixD.CreateFromAxisAngle(axes[axis], lastTurns * MathHelper.PiOver2);
            var now = Vector3D.TransformNormal(start, rotation);
            Screen3D.Line(ui, origin, origin + start * ringRadius, Color.White * 0.85f, Math.Max(1.5f, thickness * 0.75f));
            Screen3D.Line(ui, origin, origin + now * ringRadius, HoverColor, thickness);
            if (Screen3D.TryProject(origin + now * ringRadius * 1.25, out var label))
                ui.Label(label, $"{lastTurns * 90}°", HoverColor, VRage.Utils.MyGuiDrawAlignEnum.HORISONTAL_CENTER_AND_VERTICAL_CENTER);
        }

        if (Screen3D.TryProject(origin, out var center))
            ui.Square(center, 6f * scale, Color.White * 0.9f);
    }

    private static void FillQuad(Ui ui, Vector2[] quad, Color color)
    {
        // Strips between two opposite edges
        const int strips = 10;
        var left = quad[3] - quad[0];
        var right = quad[2] - quad[1];
        var height = Math.Max(left.Length(), right.Length()) / strips + 1.5f;
        for (var i = 0; i < strips; i++)
        {
            var t = (i + 0.5f) / strips;
            ui.Line(quad[0] + left * t, quad[1] + right * t, color, height);
        }
    }

    #endregion
}
