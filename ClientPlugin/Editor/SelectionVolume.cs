using System;
using System.Collections.Generic;
using ClientPlugin.UI;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Cube;
using VRageMath;

namespace ClientPlugin.Editor;

/// <summary>
/// A box in grid cells around the selection, with a handle on each face. Dragging a face grows or shrinks the box one
/// cell at a time: blocks the box grows over are selected, blocks it no longer touches are deselected, and the
/// selection inside it stays as it was.
/// </summary>
public sealed class SelectionVolume
{
    private const float HandlePixels = 9f;
    private const float HandleOffsetPixels = 22f;
    private const float PickPixels = 12f;

    private static readonly Color BoxColor = new Color(80, 190, 255);
    private static readonly Color HoverColor = new Color(255, 220, 80);

    private readonly Selection selection;
    private int version = -1;
    private float scale = 1f;

    // Dragging a face
    private int dragFace = -1;
    private BoundingBoxI dragStartBox;
    private HashSet<MySlimBlock> dragBase;
    private Vector3D dragOrigin;
    private Vector3D dragAxis;
    private double dragStart;

    public SelectionVolume(Selection selection)
    {
        this.selection = selection;
    }

    /// <summary>The grid the box is on, null when the selection is empty or on several grids.</summary>
    public MyCubeGrid Grid { get; private set; }

    public BoundingBoxI Box { get; private set; }

    public int HoveredFace { get; private set; } = -1;

    public bool IsDragging => dragFace >= 0;

    public bool IsVisible => Grid != null && !Grid.MarkedForClose;

    /// <summary>Follows the selection: a new selection gets a box around it, the box a drag left stays.</summary>
    public void Update()
    {
        if (IsDragging || selection.Version == version)
            return;

        version = selection.Version;
        Grid = selection.TryGetBounds(out var grid, out var box) ? grid : null;
        Box = box;
    }

    public void Reset()
    {
        CancelDrag();
        version = -1;
        Grid = null;
        HoveredFace = -1;
    }

    private static int Axis(int face) => face / 2;

    private static int Sign(int face) => face % 2 == 0 ? -1 : 1;

    private Vector3D FaceCenter(int face, out Vector3D normal)
    {
        var world = Grid.WorldMatrix;
        var size = Grid.GridSize;
        var center = ((Vector3D)Box.Min + (Vector3D)Box.Max) / 2 * size;
        var half = ((Vector3D)(Box.Max - Box.Min) + Vector3D.One) / 2 * size;
        var local = Vector3D.Zero;
        local.SetDim(Axis(face), Sign(face));
        normal = Vector3D.Normalize(Vector3D.TransformNormal(local, world));
        var faceLocal = center + local * half.GetDim(Axis(face));
        return Vector3D.Transform(faceLocal, world);
    }

    private Vector3D HandlePosition(int face, out Vector3D normal)
    {
        var center = FaceCenter(face, out normal);
        return center + normal * HandleOffsetPixels * scale * Screen3D.WorldPerPixel(center);
    }

    /// <summary>
    /// Handles of faces turned away from the camera would sit on top of the box itself, where a click should select.
    /// They are left out; orbit round to reach them.
    /// </summary>
    private bool IsFaceShown(int face)
    {
        var camera = Sandbox.Game.World.MySector.MainCamera;
        if (camera == null)
            return true;

        var center = FaceCenter(face, out var normal);
        var toCamera = camera.Position - center;
        var length = toCamera.Length();
        return length < 1e-3 || Vector3D.Dot(normal, toCamera / length) > -0.15;
    }

    public void UpdateHover(Vector2 mouse, bool mouseAvailable, float uiScale)
    {
        scale = uiScale;
        HoveredFace = -1;
        if (!IsVisible || IsDragging || !mouseAvailable)
            return;

        var best = PickPixels * scale;
        for (var face = 0; face < 6; face++)
        {
            if (!IsFaceShown(face) || !Screen3D.TryProject(HandlePosition(face, out _), out var pixel))
                continue;

            var distance = Vector2.Distance(pixel, mouse);
            if (distance < best)
            {
                best = distance;
                HoveredFace = face;
            }
        }
    }

    public bool BeginDrag(RayD ray)
    {
        if (HoveredFace < 0)
            return false;

        var origin = HandlePosition(HoveredFace, out var normal);
        if (!Screen3D.ClosestOnLine(origin, normal, ray, out dragStart))
            return false;

        dragFace = HoveredFace;
        dragOrigin = origin;
        dragAxis = normal;
        dragStartBox = Box;
        dragBase = new HashSet<MySlimBlock>(selection.Blocks);
        return true;
    }

    public void UpdateDrag(RayD ray)
    {
        if (!IsDragging || !IsVisible || !Screen3D.ClosestOnLine(dragOrigin, dragAxis, ray, out var s))
            return;

        var steps = (int)Math.Round((s - dragStart) / Grid.GridSize);
        var axis = Axis(dragFace);
        var min = dragStartBox.Min;
        var max = dragStartBox.Max;
        if (Sign(dragFace) > 0)
            max[axis] = Math.Max(min[axis], max[axis] + steps);
        else
            min[axis] = Math.Min(max[axis], min[axis] - steps);

        var box = new BoundingBoxI(min, max);
        if (box.Min == Box.Min && box.Max == Box.Max)
            return;

        Box = box;
        ApplyToSelection();
    }

    public void EndDrag()
    {
        dragFace = -1;
        dragBase = null;
    }

    public void CancelDrag()
    {
        if (!IsDragging)
            return;

        Box = dragStartBox;
        ApplyToSelection();
        EndDrag();
    }

    private void ApplyToSelection()
    {
        var result = new List<MySlimBlock>();
        foreach (var block in Grid.GetBlocks())
        {
            var blockBox = new BoundingBoxI(block.Min, block.Max);
            if (!Overlaps(blockBox, Box))
                continue;

            // Kept if it was selected, added if the box grew over it
            var inside = Intersection(blockBox, Box);
            if (dragBase.Contains(block) || !Contains(dragStartBox, inside))
                result.Add(block);
        }

        selection.Set(result);
        version = selection.Version;
    }

    private static bool Overlaps(BoundingBoxI a, BoundingBoxI b)
    {
        return a.Min.X <= b.Max.X && a.Max.X >= b.Min.X && a.Min.Y <= b.Max.Y && a.Max.Y >= b.Min.Y && a.Min.Z <= b.Max.Z && a.Max.Z >= b.Min.Z;
    }

    private static bool Contains(BoundingBoxI outer, BoundingBoxI inner)
    {
        return inner.Min.X >= outer.Min.X && inner.Min.Y >= outer.Min.Y && inner.Min.Z >= outer.Min.Z &&
               inner.Max.X <= outer.Max.X && inner.Max.Y <= outer.Max.Y && inner.Max.Z <= outer.Max.Z;
    }

    private static BoundingBoxI Intersection(BoundingBoxI a, BoundingBoxI b)
    {
        return new BoundingBoxI(Vector3I.Max(a.Min, b.Min), Vector3I.Min(a.Max, b.Max));
    }

    public void Draw(Ui ui)
    {
        if (!IsVisible)
            return;

        var size = Grid.GridSize;
        var margin = 0.04 * size;
        var local = new BoundingBoxD((Vector3D)Box.Min * size - size / 2 - margin, (Vector3D)Box.Max * size + size / 2 + margin);
        var thickness = Math.Max(1f, 1.5f * scale);
        Screen3D.Box(ui, Grid.WorldMatrix, local, BoxColor * (IsDragging ? 1f : 0.7f), thickness);

        for (var face = 0; face < 6; face++)
        {
            if (face != dragFace && !IsFaceShown(face))
                continue;

            var handle = HandlePosition(face, out _);
            var faceCenter = FaceCenter(face, out _);
            var active = face == dragFace || (!IsDragging && face == HoveredFace);
            var color = active ? HoverColor : TransformGizmo.AxisColors[Axis(face)];
            if (IsDragging && !active)
                color *= 0.4f;

            Screen3D.Line(ui, faceCenter, handle, color, thickness);
            if (Screen3D.TryProject(handle, out var pixel))
                ui.Square(pixel, HandlePixels * scale * (active ? 1.3f : 1f), color, MathHelper.PiOver4);
        }

        if (IsDragging && Screen3D.TryProject(HandlePosition(dragFace, out _), out var labelAt))
        {
            var cells = Box.Max - Box.Min + Vector3I.One;
            ui.Label(labelAt + new Vector2(14, -14) * scale, $"{cells.X} x {cells.Y} x {cells.Z}", HoverColor);
        }
    }
}
