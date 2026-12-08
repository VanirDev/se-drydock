using System;
using System.Collections.Generic;
using System.Linq;
using ClientPlugin.UI;
using Sandbox.Game.Entities.Cube;
using Sandbox.Game.World;
using VRage.Game;
using VRage.Utils;
using VRageMath;
using VRageRender;

namespace ClientPlugin.Editor;

/// <summary>
/// Overlays on the world: outlines as lines on the screen, like the rest of the editor's UI, and faces and planes
/// drawn into the world with billboards. Call these from the editor screen's draw, before its panels, with
/// <see cref="Ui"/> set; the game submits the billboards after all screens have drawn.
/// </summary>
public static partial class Overlay
{
    private static readonly MyStringId LineMaterial = MyStringId.GetOrCompute("Square");

    // The welder's target highlight colour (MyWelder, MyRenderComponentEngineerTool.DrawHighlight)
    private static readonly Color HoverColor = Color.Green * 0.75f;
    private static readonly MyStringId SelectionMaterial = MyStringId.GetOrCompute("GizmoDrawLineWhite");
    private static readonly Color SelectionColor = new Color(80, 190, 255) * 0.9f;

    /// <summary>The editor's UI, which draws the outlines. Nothing is outlined while it is not set.</summary>
    public static Ui Ui { get; set; }

    // As wide as the line around a move's target
    private static float LineThickness => Math.Max(1f, 1.5f * Ui.Scale);

    // How opaque a line is where blocks are in front of it, or at the back of a box. Sprites are not premultiplied,
    // so a colour times a factor also darkens it
    private const float BehindAlpha = 0.4f;

    /// <summary>
    /// Selections bigger than this get one box around the selected blocks of each grid instead of their shell
    /// (<see cref="DrawShell"/>).
    /// </summary>
    private const int MaxSelectionOutlines = 3000;

    private static readonly Color ObstructionColor = new Color(255, 60, 50);

    private static readonly Color FindColor = new Color(255, 240, 120);

    /// <summary>
    /// A block to find among others (the eyedropper's block): as <see cref="DrawFindShell"/> draws blocks.
    /// </summary>
    public static void DrawFindHighlight(MySlimBlock block) => DrawFindShell(new[] { block });

    private static float FindPulse => 0.8f + 0.2f * (float)Math.Sin(Sandbox.MySandboxGame.TotalGamePlayTimeInMilliseconds * 0.008);

    /// <summary>Blocks in the way of a move: one red shell around them.</summary>
    public static void DrawObstructions(IEnumerable<MySlimBlock> blocks) => DrawShell(blocks, ObstructionColor, halo: true);

    /// <summary>
    /// The selection: one box around each grid selected as a whole, and the shell of the other selected blocks (with
    /// the rest of their subassemblies, which go along) in the selection colour, and of their symmetric copies in the
    /// symmetric colour. With <paramref name="tint"/>, the faces are tinted as well as outlined.
    /// </summary>
    public static void DrawSelection(Editor.Selection selection, bool tint)
    {
        var wholeGrids = selection.WholeGrids();
        foreach (var grid in wholeGrids)
            DrawGridBox(grid, hovered: false);

        var split = selection.Symmetric();
        DrawSelection(wholeGrids.Count == 0 ? split.Leads : split.Leads.Where(block => !wholeGrids.Contains(block.CubeGrid)).ToList(),
            tint ? SelectionColor * 0.3f : null);
        DrawSymmetric(wholeGrids.Count == 0 ? split.Followers : split.Followers.Where(block => !wholeGrids.Contains(block.CubeGrid)),
            tint ? SymmetricColor * 0.2f : null);
    }

    private static readonly Color GridHoverColor = new Color(90, 220, 110) * 0.8f;

    /// <summary>A box around a whole grid: in the selection colour, or the hover colour.</summary>
    public static void DrawGridBox(Sandbox.Game.Entities.MyCubeGrid grid, bool hovered)
    {
        var size = grid.GridSize;
        var box = new BoundingBoxD((Vector3D)grid.Min * size - size / 2, (Vector3D)grid.Max * size + size / 2);
        DrawBox(grid, grid.PositionComp.WorldMatrixRef, box, hovered ? GridHoverColor : SelectionColor);
    }

    private static readonly Color SymmetricColor = new Color(60, 255, 215);

    /// <summary>The shell, in its own colour, of the symmetric copies that go along with the selection.</summary>
    private static void DrawSymmetric(IEnumerable<MySlimBlock> blocks, Color? tint)
    {
        var list = blocks.Take(MaxSelectionOutlines + 1).ToList();
        if (list.Count > MaxSelectionOutlines)
            DrawSelectionBounds(list, SymmetricColor);
        else
            DrawShell(list, SymmetricColor, tint, halo: list.Count <= MaxTargetOutlines,
                faintHidden: list.Count <= MaxTargetOutlines);
    }

    /// <summary>
    /// Blocks to find among others (a colour in use in the paint panel): a pale yellow shell, wider than a hover's and
    /// pulsing, with dark edges, so it reads on any paint without covering it.
    /// </summary>
    public static void DrawFindShell(IEnumerable<MySlimBlock> blocks) => DrawShell(blocks.Take(MaxTargetOutlines), FindColor * FindPulse, null, 1.5f, halo: true);

    // A large target (a big subassembly, a wide paint brush) is shown by its first blocks and its boxes. Selections
    // bigger than this lose their outlines' dark edges and faint hidden edges, which would cover the blocks
    private const int MaxTargetOutlines = 400;

    /// <summary>
    /// What an action on the hovered blocks acts on (<see cref="Targets"/>), drawn the same in every tool: the blocks
    /// in the hover colour, their symmetric copies in the symmetric colour, and a box around each subassembly.
    /// </summary>
    public static void DrawTarget(SymmetrySplit split)
    {
        var leads = new List<(Vector3D From, Vector3D To)>();
        var leadsHidden = new List<(Vector3D From, Vector3D To)>();
        AddShellLines(split.Leads.Take(MaxTargetOutlines), null, leads, leadsHidden);
        var copies = new List<(Vector3D From, Vector3D To)>();
        var copiesHidden = new List<(Vector3D From, Vector3D To)>();
        AddShellLines(split.Followers.Take(MaxTargetOutlines), null, copies, copiesHidden);

        // The edges the camera can't see faint, like a box's, and first, so the seen ones draw over them
        DrawLines(leadsHidden, Faint(HoverColor));
        DrawLines(copiesHidden, Faint(SymmetricColor));
        DrawLines(leads, HoverColor, halo: true);
        DrawLines(copies, SymmetricColor, halo: true);

        // The subassemblies among them that act as single blocks, each with the members it has there
        var boxes = new Dictionary<Subassembly, (Sandbox.Game.Entities.MyCubeGrid Grid, BoundingBoxI Box)>();
        foreach (var block in split.All)
        {
            var subassembly = SubassemblyScope.UnitOf(block);
            if (subassembly == null)
                continue;

            var box = CellBox.Of(block);
            boxes[subassembly] = boxes.TryGetValue(subassembly, out var existing) ? (existing.Grid, existing.Box.Include(ref box)) : (block.CubeGrid, box);
        }

        foreach (var (grid, box) in boxes.Values)
            DrawCellBox(grid, box);
    }

    /// <summary>A mirror plane of the grid: a faint slab across the grid in the axis' colour.</summary>
    public static void DrawMirrorPlane(Sandbox.Game.Entities.MyCubeGrid grid, int axis, int doubled)
    {
        var world = grid.PositionComp.WorldMatrixRef;
        var size = grid.GridSize;
        var margin = 2 * size;
        var min = (Vector3D)grid.Min * size - size / 2 - margin;
        var max = (Vector3D)grid.Max * size + size / 2 + margin;
        var at = doubled / 2.0 * size;
        var thickness = size * 0.02;
        min.SetDim(axis, at - thickness);
        max.SetDim(axis, at + thickness);

        var box = new BoundingBoxD(min, max);
        var axisColor = ClientPlugin.UI.Theme.AxisColors[axis];
        var fill = axisColor * 0.12f;
        MySimpleObjectDraw.DrawTransparentBox(ref world, ref box, ref fill, MySimpleObjectRasterizer.Solid, 1, 0.01f, LineMaterial, null);

        // The plane's edge, one line around the middle of the slab
        var first = (axis + 1) % 3;
        var second = (axis + 2) % 3;
        var corners = new Vector3D[4];
        for (var i = 0; i < 4; i++)
        {
            var local = Vector3D.Zero;
            local.SetDim(axis, at);
            local.SetDim(first, i == 1 || i == 2 ? max.GetDim(first) : min.GetDim(first));
            local.SetDim(second, i >= 2 ? max.GetDim(second) : min.GetDim(second));
            corners[i] = Vector3D.Transform(local, world);
        }

        var segments = new List<(Vector3D From, Vector3D To)>();
        for (var i = 0; i < 4; i++)
            segments.Add((corners[i], corners[(i + 1) % 4]));
        DrawGridLines(grid, segments, axisColor * 0.8f);
    }

    /// <summary>
    /// The axis of rotational symmetry: a line through the grid, and at the grid's middle a spoke towards each copy
    /// (the spokes sit inside a hull built around the axis; "Axis to selection" moves them out).
    /// </summary>
    public static void DrawRotationAxis(Sandbox.Game.Entities.MyCubeGrid grid, int axis, Vector3I centerDoubled, int order)
    {
        var world = grid.PositionComp.WorldMatrixRef;
        var size = grid.GridSize;
        var center = (Vector3D)centerDoubled / 2.0 * size;
        var direction = axis == 0 ? Vector3D.Right : axis == 1 ? Vector3D.Up : Vector3D.Backward;
        var min = (Vector3D)grid.Min * size - size * 2;
        var max = (Vector3D)grid.Max * size + size * 2;
        var from = center;
        var to = center;
        from.SetDim(axis, min.GetDim(axis));
        to.SetDim(axis, max.GetDim(axis));

        var a = Vector3D.Transform(from, world);
        var b = Vector3D.Transform(to, world);
        var color = new Color(230, 90, 230);

        // Spokes around the axis toward where the copies of a point next to it go
        var worldDirection = Vector3D.TransformNormal(direction, world);
        var side = Vector3D.CalculatePerpendicularVector(worldDirection);
        var middle = Vector3D.Transform(center, world);
        var spokes = new List<(Vector3D From, Vector3D To)>();
        for (var i = 0; i < order; i++)
        {
            var angle = MathHelper.TwoPi * i / order;
            spokes.Add((middle, middle + Vector3D.Transform(side, QuaternionD.CreateFromAxisAngle(worldDirection, angle)) * size * 2));
        }

        DrawGridLines(grid, spokes, new Color(color.ToVector3() * 0.7f));
        DrawGridLines(grid, new List<(Vector3D From, Vector3D To)> { (a, b) }, color);
    }

    /// <summary>A box around cells of a grid in the subassembly colour.</summary>
    public static void DrawCellBox(Sandbox.Game.Entities.MyCubeGrid grid, BoundingBoxI cells) =>
        DrawCellBox(grid, cells, ClientPlugin.UI.Theme.Subassembly * 0.9f, 0.12);

    /// <summary>The opened subassembly: a wider, fainter box than a picked one's, so the ones in it stand out.</summary>
    public static void DrawOpenedBox(Sandbox.Game.Entities.MyCubeGrid grid, BoundingBoxI cells) =>
        DrawCellBox(grid, cells, ClientPlugin.UI.Theme.Subassembly * 0.4f, 0.35);

    private static void DrawCellBox(Sandbox.Game.Entities.MyCubeGrid grid, BoundingBoxI cells, Color color, double marginCells)
    {
        var size = grid.GridSize;
        var margin = size * marginCells;
        var box = new BoundingBoxD((Vector3D)cells.Min * size - size / 2 - margin, (Vector3D)cells.Max * size + size / 2 + margin);
        DrawBox(grid, grid.PositionComp.WorldMatrixRef, box, color);
    }

    /// <summary>The shell of the blocks in the selection colour.</summary>
    private static void DrawSelection(IReadOnlyCollection<MySlimBlock> blocks, Color? tint)
    {
        if (blocks.Count > MaxSelectionOutlines)
            DrawSelectionBounds(blocks, SelectionColor);
        else
            DrawShell(blocks, SelectionColor, tint, halo: blocks.Count <= MaxTargetOutlines, faintHidden: blocks.Count <= MaxTargetOutlines);
    }

    /// <summary>One box per grid around the blocks, in grid space.</summary>
    private static void DrawSelectionBounds(IEnumerable<MySlimBlock> blocks, Color color)
    {
        var bounds = new Dictionary<Sandbox.Game.Entities.MyCubeGrid, BoundingBoxI>();
        foreach (var block in blocks)
        {
            var box = new BoundingBoxI(block.Min, block.Max);
            bounds[block.CubeGrid] = bounds.TryGetValue(block.CubeGrid, out var existing) ? existing.Include(ref box) : box;
        }

        foreach (var pair in bounds)
        {
            var grid = pair.Key;
            var world = MatrixD.CreateScale(grid.GridSize) * WorldOf(grid);
            var half = new Vector3D(0.5);
            DrawBox(grid, world, new BoundingBoxD((Vector3D)pair.Value.Min - half, (Vector3D)pair.Value.Max + half), color);
        }
    }

    /// <summary>Where the grid is drawn this frame.</summary>
    private static MatrixD WorldOf(Sandbox.Game.Entities.MyCubeGrid grid) => grid.Physics?.GetWorldMatrix() ?? grid.WorldMatrix;

    /// <summary>
    /// The edges of a box on the grid, in <paramref name="world"/> space: faint at the back of the box, so it reads as
    /// a volume, and where the grid's blocks are in front of them, so it doesn't cover them.
    /// </summary>
    private static void DrawBox(Sandbox.Game.Entities.MyCubeGrid grid, MatrixD world, BoundingBoxD box, Color color)
    {
        var camera = MySector.MainCamera;
        if (Ui == null || camera == null)
            return;

        var corners = new Vector3D[8];
        for (var i = 0; i < 8; i++)
        {
            var local = new Vector3D((i & 1) == 0 ? box.Min.X : box.Max.X, (i & 2) == 0 ? box.Min.Y : box.Max.Y, (i & 4) == 0 ? box.Min.Z : box.Max.Z);
            corners[i] = Vector3D.Transform(local, world);
        }

        // Which faces the camera sees, by axis * 2 + (0 for the min face, 1 for the max face)
        var facing = new bool[6];
        for (var face = 0; face < 6; face++)
        {
            var axis = face / 2;
            var normal = Vector3D.Zero;
            normal.SetDim(axis, face % 2 == 0 ? -1 : 1);
            var center = box.Center;
            center.SetDim(axis, face % 2 == 0 ? box.Min.GetDim(axis) : box.Max.GetDim(axis));
            facing[face] = Vector3D.Dot(Vector3D.TransformNormal(normal, world), camera.Position - Vector3D.Transform(center, world)) > 0;
        }

        // An edge is at the front when one of the two faces it joins is seen
        var front = new List<(Vector3D From, Vector3D To)>();
        var back = new List<(Vector3D From, Vector3D To)>();
        for (var i = 0; i < 8; i++)
        {
            for (var bit = 1; bit < 8; bit <<= 1)
            {
                if ((i & bit) != 0)
                    continue;

                var seen = false;
                for (var axis = 0; axis < 3; axis++)
                    seen |= 1 << axis != bit && facing[axis * 2 + ((i >> axis) & 1)];
                (seen ? front : back).Add((corners[i], corners[i | bit]));
            }
        }

        DrawGridLines(grid, front, color, back);
    }

    /// <summary>
    /// Lines on the grid: in <paramref name="color"/> where the camera sees them, faint where the grid's blocks are in
    /// front of them, and faint all along the <paramref name="faint"/> ones.
    /// </summary>
    private static void DrawGridLines(Sandbox.Game.Entities.MyCubeGrid grid, List<(Vector3D From, Vector3D To)> lines, Color color,
        List<(Vector3D From, Vector3D To)> faint = null)
    {
        if (Ui == null)
            return;

        var sight = new CellSight(grid);
        var seen = new List<(Vector3D From, Vector3D To)>();
        var hidden = faint ?? new List<(Vector3D From, Vector3D To)>();
        foreach (var (from, to) in lines)
            sight.Split(from, to, seen, hidden);

        DrawLines(hidden, Faint(color));
        DrawLines(seen, color);
    }

    private static Color Faint(Color color) => new Color(color, color.A / 255f * BehindAlpha);

    private static readonly List<(Vector2 From, Vector2 To)> Projected = new List<(Vector2 From, Vector2 To)>();

    /// <summary>
    /// Lines on the screen, with <paramref name="halo"/> a pixel of dark edge on each side, all the edges first so
    /// none covers another line's colour. The lines run on half their width past their ends, closing the corners.
    /// </summary>
    private static void DrawLines(List<(Vector3D From, Vector3D To)> lines, Color color, float widthScale = 1f, bool halo = false)
    {
        if (Ui == null)
            return;

        var projected = Projected;
        projected.Clear();
        foreach (var (from, to) in lines)
        {
            if (Screen3D.TryProjectSegment(from, to, out var a, out var b))
                projected.Add((a, b));
        }

        var thickness = LineThickness * widthScale;
        if (halo)
        {
            var edge = Math.Max(1f, (float)Math.Round(Ui.Px(1)));
            foreach (var (from, to) in projected)
                Ui.Line(from, to, HaloColor, thickness + 2 * edge, joined: true);
        }

        foreach (var (from, to) in projected)
            Ui.Line(from, to, color, thickness, joined: true);
    }

    /// <summary>Axis triad at the orbit pivot: red = right (X), green = up (Y), blue = backward (Z).</summary>
    public static void DrawPivot(OrbitCamera camera)
    {
        var length = (float)(camera.Distance * 0.04);
        var thickness = (float)(camera.Distance * 0.0015);
        var frame = camera.Frame;

        DrawAxis(camera.Pivot, frame.Right, length, thickness, new Color(230, 70, 70));
        DrawAxis(camera.Pivot, frame.Up, length, thickness, new Color(90, 210, 90));
        DrawAxis(camera.Pivot, frame.Backward, length, thickness, new Color(80, 130, 240));
    }

    /// <summary>A line from the pivot towards the light, with a dot at its end.</summary>
    public static void DrawLightDirection(OrbitCamera camera, Vector3D towardsLight)
    {
        var length = (float)(camera.Distance * 0.25);
        var thickness = (float)(camera.Distance * 0.002);
        var color = new Color(255, 210, 90);
        DrawAxis(camera.Pivot, towardsLight, length, thickness, color);
        MyTransparentGeometry.AddPointBillboard(LineMaterial, color.ToVector4(), camera.Pivot + towardsLight * length, thickness * 4, 0,
            blendType: MyBillboard.BlendTypeEnum.PostPP);
    }

    private static void DrawAxis(Vector3D origin, Vector3D direction, float length, float thickness, Color color)
    {
        MyTransparentGeometry.AddLineBillboard(LineMaterial, color.ToVector4(), origin, (Vector3)direction, length,
            thickness, MyBillboard.BlendTypeEnum.PostPP);
    }
}
