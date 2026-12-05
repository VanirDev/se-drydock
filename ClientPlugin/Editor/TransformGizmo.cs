using System;
using ClientPlugin.UI;
using VRageMath;

namespace ClientPlugin.Editor;

public enum HandleKind
{
    None,

    /// <summary>Moves along one axis.</summary>
    Arrow,

    /// <summary>Moves in the plane across one axis.</summary>
    Plane,

    /// <summary>Turns around one axis.</summary>
    Ring,
}

/// <summary>A gizmo handle: its kind and the grid axis it belongs to (0 X, 1 Y, 2 Z).</summary>
public readonly record struct GizmoHandle(HandleKind Kind, int Axis)
{
    public static readonly GizmoHandle None = new GizmoHandle(HandleKind.None, 0);

    public bool IsNone => Kind == HandleKind.None;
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

    private static readonly string[] AxisNames = { "X", "Y", "Z" };

    // Where the gizmo is
    private Vector3D origin;
    private readonly Vector3D[] axes = new Vector3D[3];
    private double gridSize;
    private float scale = 1f;

    // Dragging
    private GizmoHandle dragHandle = GizmoHandle.None;
    private Vector3D dragOrigin;
    private double dragStart;
    private Vector3D dragPlaneStart;
    private Vector3D dragRingStart;
    private int lastTurns;
    private Vector3I lastCells;

    /// <summary>Rings for turning instead of arrows and squares for moving.</summary>
    public bool RotateMode { get; set; }

    public GizmoHandle Hovered { get; private set; } = GizmoHandle.None;

    public bool IsDragging => !dragHandle.IsNone;

    // Sizes in the world for a constant size on screen, from where the camera is now
    private double ArrowLength => ArrowPixels * scale * Screen3D.WorldPerPixel(origin);

    private double RingRadius => RingPixels * scale * Screen3D.WorldPerPixel(origin);

    /// <summary>Places the gizmo at <paramref name="center"/>, along the axes of the grid's world matrix.</summary>
    public void Place(Vector3D center, MatrixD gridWorld, float gridCellSize, float uiScale)
    {
        origin = center;
        axes[0] = Vector3D.Normalize(gridWorld.Right);
        axes[1] = Vector3D.Normalize(gridWorld.Up);
        axes[2] = Vector3D.Normalize(gridWorld.Backward);
        gridSize = gridCellSize;
        scale = uiScale;
    }

    public void UpdateHover(Vector2 mouse, bool mouseAvailable)
    {
        Hovered = mouseAvailable && !IsDragging ? HitTest(mouse) : GizmoHandle.None;
    }

    private GizmoHandle HitTest(Vector2 mouse)
    {
        var best = GizmoHandle.None;
        var bestDistance = PickPixels * scale;
        var arrow = ArrowLength;

        if (!RotateMode)
        {
            // Plane squares win inside their area
            for (var i = 0; i < 3; i++)
            {
                if (PointInQuad(mouse, PlaneQuad(i)))
                    return new GizmoHandle(HandleKind.Plane, i);
            }

            for (var i = 0; i < 3; i++)
            {
                if (!Screen3D.TryProjectSegment(origin, origin + axes[i] * arrow, out var a, out var b))
                    continue;

                var distance = Screen3D.DistanceToSegment(mouse, a, b);
                if (distance < bestDistance)
                {
                    bestDistance = distance;
                    best = new GizmoHandle(HandleKind.Arrow, i);
                }
            }

            return best;
        }

        var radius = RingRadius;
        for (var i = 0; i < 3; i++)
        {
            Vector2? previous = null;
            for (var s = 0; s <= RingSegments; s++)
            {
                if (!Screen3D.TryProject(RingPoint(i, s * MathHelper.TwoPi / RingSegments, radius), out var point))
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
                        best = new GizmoHandle(HandleKind.Ring, i);
                    }
                }

                previous = point;
            }
        }

        return best;
    }

    private Vector3D RingPoint(int axis, double angle, double radius)
    {
        var u = axes[(axis + 1) % 3];
        var v = axes[(axis + 2) % 3];
        return origin + (u * Math.Cos(angle) + v * Math.Sin(angle)) * radius;
    }

    /// <summary>The square for moving in the plane across axis <paramref name="normalAxis"/>, as screen points.</summary>
    private Vector2[] PlaneQuad(int normalAxis)
    {
        var arrow = ArrowLength;
        var u = axes[(normalAxis + 1) % 3] * arrow;
        var v = axes[(normalAxis + 2) % 3] * arrow;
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
        var axis = axes[handle.Axis];
        switch (handle.Kind)
        {
            case HandleKind.Arrow:
                if (!Screen3D.ClosestOnLine(origin, axis, ray, out dragStart))
                    return false;
                break;
            case HandleKind.Plane:
                if (!Screen3D.IntersectPlane(origin, axis, ray, out dragPlaneStart))
                    return false;
                break;
            case HandleKind.Ring:
                if (!Screen3D.IntersectPlane(origin, axis, ray, out var hit))
                    return false;
                dragRingStart = hit - origin;
                break;
            default:
                return false;
        }

        dragOrigin = origin;
        lastCells = Vector3I.Zero;
        lastTurns = 0;
        dragHandle = handle;
        return true;
    }

    public void EndDrag() => dragHandle = GizmoHandle.None;

    /// <summary>
    /// The move or turn since the drag started, in whole cells or quarter turns. Turns go around the centre of
    /// <paramref name="bounds"/>, the cells being turned. Where the ray can't be used, the last result stays.
    /// </summary>
    public MatrixI DragTransform(RayD ray, BoundingBoxI bounds)
    {
        var axis = dragHandle.Axis;
        switch (dragHandle.Kind)
        {
            case HandleKind.Arrow:
                if (Screen3D.ClosestOnLine(dragOrigin, axes[axis], ray, out var s))
                {
                    lastCells = Vector3I.Zero;
                    lastCells[axis] = (int)Math.Round((s - dragStart) / gridSize);
                }

                return CellTransform.Translation(lastCells);

            case HandleKind.Plane:
                if (Screen3D.IntersectPlane(dragOrigin, axes[axis], ray, out var hit))
                {
                    var delta = hit - dragPlaneStart;
                    lastCells = Vector3I.Zero;
                    for (var i = 0; i < 3; i++)
                    {
                        if (i != axis)
                            lastCells[i] = (int)Math.Round(Vector3D.Dot(delta, axes[i]) / gridSize);
                    }
                }

                return CellTransform.Translation(lastCells);

            case HandleKind.Ring:
                var normal = axes[axis];
                if (Screen3D.IntersectPlane(dragOrigin, normal, ray, out var ringHit))
                {
                    var current = ringHit - dragOrigin;
                    var angle = Math.Atan2(Vector3D.Dot(Vector3D.Cross(dragRingStart, current), normal), Vector3D.Dot(dragRingStart, current));
                    lastTurns = (int)Math.Round(angle / MathHelper.PiOver2);
                }

                return CellTransform.Rotation(axis, lastTurns, bounds);

            default:
                return CellTransform.Identity;
        }
    }

    #endregion

    #region Drawing

    public void Draw(Ui ui)
    {
        var thickness = Math.Max(2f, 3f * scale);
        if (RotateMode)
            DrawRotate(ui, thickness);
        else
            DrawMove(ui, thickness);
    }

    /// <summary>The handle being dragged, or under the cursor when nothing is.</summary>
    private bool IsActive(GizmoHandle handle) => IsDragging ? dragHandle == handle : Hovered == handle;

    /// <summary>
    /// While dragging only the handles that show the drag: the arrow being dragged, or the two arrows of the plane
    /// being dragged in.
    /// </summary>
    private bool IsArrowShown(int axis)
    {
        return dragHandle.Kind switch
        {
            HandleKind.None => true,
            HandleKind.Arrow => dragHandle.Axis == axis,
            HandleKind.Plane => dragHandle.Axis != axis,
            _ => false,
        };
    }

    private void DrawMove(Ui ui, float thickness)
    {
        var arrow = ArrowLength;

        // Plane squares
        for (var i = 0; i < 3; i++)
        {
            var quad = PlaneQuad(i);
            if (quad == null)
                continue;

            var active = IsActive(new GizmoHandle(HandleKind.Plane, i));
            var color = active ? Theme.HandleActive : Theme.AxisColors[i] * 0.85f;
            FillQuad(ui, quad, color * (active ? 0.6f : 0.45f));
            for (var e = 0; e < 4; e++)
                ui.Line(quad[e], quad[(e + 1) % 4], color, Math.Max(1f, thickness / 2));
        }

        // Arrows, drawn furthest first
        var order = new[] { 0, 1, 2 };
        Array.Sort(order, (a, b) => -Screen3D.Depth(origin + axes[a]).CompareTo(Screen3D.Depth(origin + axes[b])));
        foreach (var i in order)
        {
            if (!IsArrowShown(i))
                continue;

            var color = IsActive(new GizmoHandle(HandleKind.Arrow, i)) ? Theme.HandleActive : Theme.AxisColors[i];
            var tip = origin + axes[i] * arrow;
            var headBase = origin + axes[i] * arrow * 0.8;
            if (!Screen3D.TryProjectSegment(origin, tip, out var a, out var b) || !Screen3D.TryProject(headBase, out var c))
                continue;

            ui.Line(a, c, color, thickness);
            ui.Arrowhead(c, b, 7f * scale, color);
            ui.Label(b + Vector2.Normalize(b - a + new Vector2(0.001f)) * 12f * scale, AxisNames[i], color,
                VRage.Utils.MyGuiDrawAlignEnum.HORISONTAL_CENTER_AND_VERTICAL_CENTER);
        }

        // While dragging an arrow, its axis as a long guide line
        if (dragHandle.Kind == HandleKind.Arrow)
        {
            var axis = axes[dragHandle.Axis];
            var reach = arrow * 20;
            Screen3D.Line(ui, dragOrigin - axis * reach, dragOrigin + axis * reach, Theme.AxisColors[dragHandle.Axis] * 0.5f, 1f);
        }

        if (Screen3D.TryProject(origin, out var center))
            ui.Square(center, 6f * scale, Color.White * 0.9f);
    }

    private void DrawRotate(Ui ui, float thickness)
    {
        var radius = RingRadius;
        for (var i = 0; i < 3; i++)
        {
            var handle = new GizmoHandle(HandleKind.Ring, i);
            if (IsDragging && dragHandle != handle)
                continue;

            var color = IsActive(handle) ? Theme.HandleActive : Theme.AxisColors[i];
            Vector2? previous = null;
            for (var s = 0; s <= RingSegments; s++)
            {
                var world = RingPoint(i, s * MathHelper.TwoPi / RingSegments, radius);
                if (!Screen3D.TryProject(world, out var point))
                {
                    previous = null;
                    continue;
                }

                // The back half of the ring is fainter
                var behind = Screen3D.Depth(world) > Screen3D.Depth(origin) + radius * 0.05;
                if (previous.HasValue)
                    ui.Line(previous.Value, point, behind && !IsDragging ? color * 0.45f : color, thickness, joined: true);
                previous = point;
            }
        }

        // While turning: where the drag started and where the turn has got to
        if (dragHandle.Kind == HandleKind.Ring)
        {
            var start = Vector3D.Normalize(dragRingStart);
            var rotation = MatrixD.CreateFromAxisAngle(axes[dragHandle.Axis], lastTurns * MathHelper.PiOver2);
            var now = Vector3D.TransformNormal(start, rotation);
            Screen3D.Line(ui, origin, origin + start * radius, Color.White * 0.85f, Math.Max(1.5f, thickness * 0.75f));
            Screen3D.Line(ui, origin, origin + now * radius, Theme.HandleActive, thickness);
            if (Screen3D.TryProject(origin + now * radius * 1.25, out var label))
                ui.Label(label, $"{lastTurns * 90}°", Theme.HandleActive, VRage.Utils.MyGuiDrawAlignEnum.HORISONTAL_CENTER_AND_VERTICAL_CENTER);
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
