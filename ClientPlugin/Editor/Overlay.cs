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
/// Overlays on the world: outlines as lines on the screen (<see cref="ScreenLines"/>), like the rest of the editor's
/// UI, and faces and planes drawn into the world with billboards. Call these from the editor screen's draw, before it
/// draws the lines and its panels; the game submits the billboards after all screens have drawn.
/// </summary>
public static partial class Overlay
{
    private static readonly MyStringId LineMaterial = MyStringId.GetOrCompute("Square");

    // The welder's target highlight colour (MyWelder, MyRenderComponentEngineerTool.DrawHighlight)
    private static readonly Color HoverColor = Color.Green * 0.75f;
    private static readonly MyStringId SelectionMaterial = MyStringId.GetOrCompute("GizmoDrawLineWhite");
    private static readonly Color SelectionColor = new Color(80, 190, 255) * 0.9f;

    /// <summary>
    /// Selections bigger than this get one box around the selected blocks of each grid instead of their shell
    /// (<see cref="DrawShell"/>).
    /// </summary>
    private const int MaxSelectionOutlines = 3000;

    private static readonly Color ObstructionColor = new Color(255, 60, 50);

    private static readonly Color FindColor = new Color(255, 240, 120);

    /// <summary>
    /// A block to find among others (the eyedropper's block): a pale yellow shell, wider than a hover's and pulsing,
    /// with dark edges, so it reads on any paint without covering it.
    /// </summary>
    public static void DrawFindHighlight(ScreenLines lines, MySlimBlock block) =>
        DrawShell(lines, new[] { block }, FindColor * FindPulse, null, 1.5f, halo: true);

    /// <summary>
    /// Blocks found among others (a colour in use in the paint panel): outlined as the selection is, in pale yellow,
    /// see-through by <paramref name="opacity"/> so the outline can fade out.
    /// </summary>
    public static void DrawFound(ScreenLines lines, IReadOnlyCollection<MySlimBlock> blocks, float opacity)
    {
        using (lines.Fade(opacity))
            DrawSelection(lines, blocks, FindColor * 0.9f, null);
    }

    private static float FindPulse => 0.8f + 0.2f * (float)Math.Sin(Sandbox.MySandboxGame.TotalGamePlayTimeInMilliseconds * 0.008);

    /// <summary>Blocks in the way of a move: one red shell around them.</summary>
    public static void DrawObstructions(ScreenLines lines, IEnumerable<MySlimBlock> blocks) => DrawShell(lines, blocks, ObstructionColor, halo: true);

    /// <summary>
    /// The selection: one box around each grid selected as a whole, and the shell of the other selected blocks (with
    /// the rest of their subassemblies, which go along) in the selection colour, and of their symmetric copies in the
    /// symmetric colour. With <paramref name="tint"/>, the faces are tinted as well as outlined.
    /// </summary>
    public static void DrawSelection(ScreenLines lines, Editor.Selection selection, bool tint)
    {
        var wholeGrids = selection.WholeGrids();
        foreach (var grid in wholeGrids)
            DrawGridBox(lines, grid, hovered: false);

        var split = selection.Symmetric();
        DrawSelection(lines, wholeGrids.Count == 0 ? split.Leads : split.Leads.Where(block => !wholeGrids.Contains(block.CubeGrid)).ToList(),
            SelectionColor, tint ? SelectionColor * 0.3f : null);
        DrawSelection(lines, (wholeGrids.Count == 0 ? split.Followers : split.Followers.Where(block => !wholeGrids.Contains(block.CubeGrid)))
            .Take(MaxSelectionOutlines + 1).ToList(), SymmetricColor, tint ? SymmetricColor * 0.2f : null);
    }

    private static readonly Color GridHoverColor = new Color(90, 220, 110) * 0.8f;

    /// <summary>A box around a whole grid: in the selection colour, or the hover colour.</summary>
    public static void DrawGridBox(ScreenLines lines, Sandbox.Game.Entities.MyCubeGrid grid, bool hovered) =>
        DrawGridBox(lines, grid, hovered ? GridHoverColor : SelectionColor);

    public static void DrawGridBox(ScreenLines lines, Sandbox.Game.Entities.MyCubeGrid grid, Color color)
    {
        var size = grid.GridSize;
        var box = new BoundingBoxD((Vector3D)grid.Min * size - size / 2, (Vector3D)grid.Max * size + size / 2);
        DrawBox(lines, grid, grid.PositionComp.WorldMatrixRef, box, color);
    }

    private static readonly Color SymmetricColor = new Color(60, 255, 215);

    // A large target (a big subassembly, a wide paint brush) is shown by its first blocks and its boxes. Selections
    // and ghosts bigger than this lose their outlines' dark edges and faint hidden edges, which would cover the blocks
    private const int MaxTargetOutlines = 400;

    // The subassemblies among a target's blocks, each with the box around the members it has there
    private static readonly Dictionary<Subassembly, (Sandbox.Game.Entities.MyCubeGrid Grid, BoundingBoxI Box)> TargetBoxes =
        new Dictionary<Subassembly, (Sandbox.Game.Entities.MyCubeGrid, BoundingBoxI)>();

    /// <summary>
    /// What an action on the hovered blocks acts on (<see cref="Targets"/>), drawn the same in every tool: the blocks
    /// in the hover colour, their symmetric copies in the symmetric colour, and a box around each subassembly.
    /// </summary>
    public static void DrawTarget(ScreenLines lines, SymmetrySplit split)
    {
        DrawShell(lines, split.Leads.Take(MaxTargetOutlines), HoverColor, halo: true);
        DrawShell(lines, split.Followers.Take(MaxTargetOutlines), SymmetricColor, halo: true);

        TargetBoxes.Clear();
        foreach (var block in split.All)
        {
            var subassembly = SubassemblyScope.UnitOf(block);
            if (subassembly == null)
                continue;

            var box = CellBox.Of(block);
            TargetBoxes[subassembly] = TargetBoxes.TryGetValue(subassembly, out var existing) ? (existing.Grid, existing.Box.Include(ref box)) : (block.CubeGrid, box);
        }

        foreach (var (grid, box) in TargetBoxes.Values)
            DrawCellBox(lines, grid, box);
        TargetBoxes.Clear();
    }

    /// <summary>A mirror plane of the grid: a faint slab across the grid in the axis' colour.</summary>
    public static void DrawMirrorPlane(ScreenLines lines, Sandbox.Game.Entities.MyCubeGrid grid, int axis, int doubled)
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
        Vector3D Corner(int i)
        {
            var local = Vector3D.Zero;
            local.SetDim(axis, at);
            local.SetDim(first, i == 1 || i == 2 ? max.GetDim(first) : min.GetDim(first));
            local.SetDim(second, i >= 2 ? max.GetDim(second) : min.GetDim(second));
            return Vector3D.Transform(local, world);
        }

        var sight = CellSight.Of(grid);
        for (var i = 0; i < 4; i++)
            sight.Split(Corner(i), Corner((i + 1) % 4), lines, axisColor * 0.8f);
    }

    /// <summary>
    /// The axis of rotational symmetry: a line through the grid, and at the grid's middle a spoke towards each copy
    /// (the spokes sit inside a hull built around the axis; "Axis to selection" moves them out).
    /// </summary>
    public static void DrawRotationAxis(ScreenLines lines, Sandbox.Game.Entities.MyCubeGrid grid, int axis, Vector3I centerDoubled, int order)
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
        var sight = CellSight.Of(grid);
        for (var i = 0; i < order; i++)
        {
            var angle = MathHelper.TwoPi * i / order;
            sight.Split(middle, middle + Vector3D.Transform(side, QuaternionD.CreateFromAxisAngle(worldDirection, angle)) * size * 2, lines,
                new Color(color.ToVector3() * 0.7f));
        }

        sight.Split(a, b, lines, color);
    }

    /// <summary>A box around cells of a grid in the subassembly colour.</summary>
    public static void DrawCellBox(ScreenLines lines, Sandbox.Game.Entities.MyCubeGrid grid, BoundingBoxI cells) =>
        DrawCellBox(lines, grid, cells, ClientPlugin.UI.Theme.Subassembly * 0.9f, 0.12);

    /// <summary>The opened subassembly: a wider, fainter box than a picked one's, so the ones in it stand out.</summary>
    public static void DrawOpenedBox(ScreenLines lines, Sandbox.Game.Entities.MyCubeGrid grid, BoundingBoxI cells) =>
        DrawCellBox(lines, grid, cells, ClientPlugin.UI.Theme.Subassembly * 0.4f, 0.35);

    private static void DrawCellBox(ScreenLines lines, Sandbox.Game.Entities.MyCubeGrid grid, BoundingBoxI cells, Color color, double marginCells)
    {
        var size = grid.GridSize;
        var margin = size * marginCells;
        var box = new BoundingBoxD((Vector3D)cells.Min * size - size / 2 - margin, (Vector3D)cells.Max * size + size / 2 + margin);
        DrawBox(lines, grid, grid.PositionComp.WorldMatrixRef, box, color);
    }

    /// <summary>
    /// Selected blocks, or their symmetric copies: their shell in <paramref name="color"/>, or for very many one box per
    /// grid around them.
    /// </summary>
    private static void DrawSelection(ScreenLines lines, IReadOnlyCollection<MySlimBlock> blocks, Color color, Color? tint)
    {
        if (blocks.Count > MaxSelectionOutlines)
            DrawSelectionBounds(lines, blocks, color);
        else
            DrawShell(lines, blocks, color, tint, halo: blocks.Count <= MaxTargetOutlines);
    }

    /// <summary>
    /// See-through ghosts of blocks to come, as selections are drawn: the shell of each set of cells that
    /// <paramref name="fits"/> in the ghost colour and of the <paramref name="blocked"/> cells in red, with tinted faces;
    /// or for more than <paramref name="maxShellCells"/> cells in all, a box around each.
    /// </summary>
    public static void DrawGhosts(ScreenLines lines, Sandbox.Game.Entities.MyCubeGrid grid, IReadOnlyList<HashSet<Vector3I>> fits,
        HashSet<Vector3I> blocked, int maxShellCells)
    {
        var count = blocked.Count;
        foreach (var cells in fits)
            count += cells.Count;

        if (count > maxShellCells)
        {
            foreach (var cells in fits)
                DrawGhostBox(lines, grid, cells, GhostColor);
            DrawGhostBox(lines, grid, blocked, RemovalColor);
            return;
        }

        var halo = count <= MaxTargetOutlines;
        foreach (var cells in fits)
            DrawCellShell(lines, grid, cells, GhostColor, GhostColor * 0.2f, halo: halo);
        DrawCellShell(lines, grid, blocked, RemovalColor, RemovalColor * 0.2f, halo: halo);
    }

    /// <summary>One box per grid around the blocks, in grid space.</summary>
    private static void DrawSelectionBounds(ScreenLines lines, IEnumerable<MySlimBlock> blocks, Color color)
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
            DrawBox(lines, grid, world, new BoundingBoxD((Vector3D)pair.Value.Min - half, (Vector3D)pair.Value.Max + half), color);
        }
    }

    /// <summary>Where the grid is drawn this frame.</summary>
    private static MatrixD WorldOf(Sandbox.Game.Entities.MyCubeGrid grid) => grid.Physics?.GetWorldMatrix() ?? grid.WorldMatrix;

    /// <summary>
    /// The edges of a box on the grid, in <paramref name="world"/> space: faint at the back of the box, so it reads as
    /// a volume, and where the grid's blocks are in front of them, so it doesn't cover them.
    /// </summary>
    public static void DrawBox(ScreenLines lines, Sandbox.Game.Entities.MyCubeGrid grid, MatrixD world, BoundingBoxD box, Color color)
    {
        var camera = MySector.MainCamera;
        if (camera == null)
            return;

        Vector3D Corner(int i) =>
            Vector3D.Transform(new Vector3D((i & 1) == 0 ? box.Min.X : box.Max.X, (i & 2) == 0 ? box.Min.Y : box.Max.Y, (i & 4) == 0 ? box.Min.Z : box.Max.Z), world);

        // Which faces the camera sees, a bit each by axis * 2 + (0 for the min face, 1 for the max face)
        var facing = 0;
        for (var face = 0; face < 6; face++)
        {
            var axis = face / 2;
            var normal = Vector3D.Zero;
            normal.SetDim(axis, face % 2 == 0 ? -1 : 1);
            var center = box.Center;
            center.SetDim(axis, face % 2 == 0 ? box.Min.GetDim(axis) : box.Max.GetDim(axis));
            if (Vector3D.Dot(Vector3D.TransformNormal(normal, world), camera.Position - Vector3D.Transform(center, world)) > 0)
                facing |= 1 << face;
        }

        // An edge is at the front when one of the two faces it joins is seen
        var sight = CellSight.Of(grid);
        for (var i = 0; i < 8; i++)
        {
            for (var bit = 1; bit < 8; bit <<= 1)
            {
                if ((i & bit) != 0)
                    continue;

                var seen = false;
                for (var axis = 0; axis < 3; axis++)
                    seen |= 1 << axis != bit && (facing & (1 << (axis * 2 + ((i >> axis) & 1)))) != 0;
                if (seen)
                    sight.Split(Corner(i), Corner(i | bit), lines, color);
                else
                    lines.AddFaint(Corner(i), Corner(i | bit), color);
            }
        }
    }

    /// <summary>The edges of a box in the world that isn't on a grid.</summary>
    public static void DrawLooseBox(ScreenLines lines, MatrixD world, BoundingBoxD box, Color color)
    {
        for (var i = 0; i < 8; i++)
        {
            for (var bit = 1; bit < 8; bit <<= 1)
            {
                if ((i & bit) == 0)
                    lines.Add(Vector3D.Transform(Corner(i), world), Vector3D.Transform(Corner(i | bit), world), color);
            }
        }

        Vector3D Corner(int i) => new Vector3D((i & 1) == 0 ? box.Min.X : box.Max.X, (i & 2) == 0 ? box.Min.Y : box.Max.Y, (i & 4) == 0 ? box.Min.Z : box.Max.Z);
    }

    /// <summary>
    /// Axis triad at the orbit pivot: red = right (X), green = up (Y), blue = backward (Z). Drawn in screen space, so
    /// it stays on top of the ship and whatever else is in front of the pivot; the nearest axis last.
    /// </summary>
    public static void DrawPivot(Ui ui, OrbitCamera camera)
    {
        var length = camera.Distance * 0.04;
        var thickness = Math.Max(1.5f, ui.Px(1.5f));
        var frame = camera.Frame;
        var pivot = camera.Pivot;

        var axes = new (Vector3D Axis, Color Color)[]
        {
            (frame.Right, new Color(230, 70, 70)),
            (frame.Up, new Color(90, 210, 90)),
            (frame.Backward, new Color(80, 130, 240)),
        };
        foreach (var (axis, color) in axes.OrderByDescending(a => Screen3D.Depth(pivot + a.Axis * length)))
            Screen3D.Line(ui, pivot, pivot + axis * length, color, thickness);
    }

    /// <summary>The colour of the light direction's line and sun.</summary>
    public static readonly Color LightColor = new Color(255, 210, 90);

    /// <summary>A line from the pivot towards the light. Returns where it ends.</summary>
    public static Vector3D DrawLightDirection(OrbitCamera camera, Vector3D towardsLight)
    {
        var length = (float)(camera.Distance * 0.25);
        var thickness = (float)(camera.Distance * 0.002);
        DrawAxis(camera.Pivot, towardsLight, length, thickness, LightColor);
        return camera.Pivot + towardsLight * length;
    }

    private static void DrawAxis(Vector3D origin, Vector3D direction, float length, float thickness, Color color)
    {
        MyTransparentGeometry.AddLineBillboard(LineMaterial, color.ToVector4(), origin, (Vector3)direction, length,
            thickness, MyBillboard.BlendTypeEnum.PostPP);
    }
}
