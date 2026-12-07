using System;
using System.Collections.Generic;
using System.Linq;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Cube;
using Sandbox.Game.World;
using VRage.Game;
using VRageMath;
using VRageRender;

namespace ClientPlugin.Editor;

public static partial class Overlay
{
    private static readonly Vector3I[] Sides = { Vector3I.Right, Vector3I.Left, Vector3I.Up, Vector3I.Down, Vector3I.Backward, Vector3I.Forward };

    // How far off the blocks' faces the shell is drawn, in cells
    private const float ShellLift = 0.03f;

    /// <summary>
    /// Blocks drawn as one shell per grid: the edges where the surface they make up ends or turns a corner, and, with
    /// a <paramref name="tint"/>, their faces that face away from the other blocks. Blocks next to each other read as
    /// one region and a block left out among them shows as a gap, which an outline around each block hides (its
    /// neighbours' outlines draw its edges too).
    /// </summary>
    public static void DrawShell(IEnumerable<MySlimBlock> blocks, Color line, Color? tint = null, float widthScale = 1f)
    {
        foreach (var group in blocks.GroupBy(block => block.CubeGrid))
        {
            if (group.Key != null && !group.Key.MarkedForClose)
                DrawShell(group.Key, group, line, tint, widthScale);
        }
    }

    private static void DrawShell(MyCubeGrid grid, IEnumerable<MySlimBlock> blocks, Color line, Color? tint, float widthScale)
    {
        var cells = new HashSet<Vector3I>();
        foreach (var block in blocks)
        {
            foreach (var cell in CellBox.Cells(CellBox.Of(block)))
                cells.Add(cell);
        }

        DrawCellShell(grid, cells, line, tint, widthScale);
    }

    /// <summary>The shell of cells of the grid, as <see cref="DrawShell(IEnumerable{MySlimBlock}, Color, Color?, float)"/> draws blocks.</summary>
    public static void DrawCellShell(MyCubeGrid grid, ICollection<Vector3I> cells, Color line, Color? tint = null, float widthScale = 1f)
    {
        if (cells.Count == 0 || grid == null || grid.MarkedForClose)
            return;

        var frame = new GridFrame(grid);
        var size = grid.GridSize;
        var minWidth = (grid.GridSizeEnum == MyCubeSize.Large ? 0.06f : 0.03f) * widthScale;
        var camera = MySector.MainCamera?.Position;
        var edges = new HashSet<Vector3I>();

        foreach (var cell in cells)
        {
            foreach (var side in Sides)
            {
                if (cells.Contains(cell + side))
                    continue;

                var (u, v) = Tangents(side);
                var face = (Vector3D)cell + (Vector3D)(Vector3)side * (0.5 + ShellLift);
                if (tint.HasValue)
                    AddFace(frame, size, face, u, v, tint.Value);

                foreach (var toward in new[] { u, -u, v, -v })
                {
                    // A seam between two faces of the same flat patch is no edge
                    var flatNeighbour = cells.Contains(cell + toward);
                    if (flatNeighbour && !cells.Contains(cell + toward + side))
                        continue;

                    // Each edge once, by twice its middle (cell units)
                    if (!edges.Add(cell * 2 + side + toward))
                        continue;

                    var along = toward == u || toward == -u ? v : u;
                    var middle = face + (Vector3D)(Vector3)toward * (flatNeighbour ? 0.5 : 0.5 + ShellLift);
                    AddEdge(frame, size, middle, along, line, minWidth, widthScale, camera);
                }
            }
        }
    }

    /// <summary>Where blocks will go: the symmetric colour.</summary>
    public static readonly Color GhostColor = new Color(60, 255, 215);

    /// <summary>What will be removed, or a copy that won't fit.</summary>
    public static readonly Color RemovalColor = new Color(255, 60, 50);

    /// <summary>A see-through ghost of blocks to come: the shell of their cells, with tinted faces.</summary>
    public static void DrawGhost(MyCubeGrid grid, ICollection<Vector3I> cells, Color color) => DrawCellShell(grid, cells, color * 0.8f, color * 0.16f);

    /// <summary>A box around cells of the grid, for more cells than a ghost is drawn for.</summary>
    public static void DrawGhostBox(MyCubeGrid grid, ICollection<Vector3I> cells, Color color)
    {
        if (cells.Count == 0 || grid == null || grid.MarkedForClose)
            return;

        var min = cells.First();
        var max = min;
        foreach (var cell in cells)
        {
            min = Vector3I.Min(min, cell);
            max = Vector3I.Max(max, cell);
        }

        DrawGhostBox(grid, new BoundingBoxI(min, max), color);
    }

    public static void DrawGhostBox(MyCubeGrid grid, BoundingBoxI cells, Color color)
    {
        if (grid != null && !grid.MarkedForClose)
            DrawCellBox(grid, cells, color, 0.05);
    }

    /// <summary>What a right click with a block in hand removes besides the block the builder outlines: in red.</summary>
    public static void DrawRemoval(SymmetrySplit split) =>
        DrawShell(split.All.Take(MaxTargetOutlines), RemovalColor * 0.9f, RemovalColor * 0.14f);

    /// <summary>Two axes along a face with the normal.</summary>
    private static (Vector3I U, Vector3I V) Tangents(Vector3I normal) =>
        normal.X != 0 ? (Vector3I.Up, Vector3I.Backward) : normal.Y != 0 ? (Vector3I.Right, Vector3I.Backward) : (Vector3I.Right, Vector3I.Up);

    private static Vector3D ToWorld(GridFrame frame, float size, Vector3D cells) => Vector3D.Transform(cells * size, frame.World);

    private static void AddFace(GridFrame frame, float size, Vector3D center, Vector3I u, Vector3I v, Color color)
    {
        var halfU = (Vector3D)(Vector3)u * 0.5;
        var halfV = (Vector3D)(Vector3)v * 0.5;
        var quad = new MyQuadD
        {
            Point0 = ToWorld(frame, size, center - halfU - halfV),
            Point1 = ToWorld(frame, size, center + halfU - halfV),
            Point2 = ToWorld(frame, size, center + halfU + halfV),
            Point3 = ToWorld(frame, size, center - halfU + halfV),
        };
        var position = ToWorld(frame, size, center);
        MyTransparentGeometry.AddQuad(LineMaterial, ref quad, color.ToVector4(), ref position);
    }

    private static void AddEdge(GridFrame frame, float size, Vector3D middle, Vector3I along, Color color, float minWidth, float widthScale, Vector3D? camera)
    {
        var direction = (Vector3)Vector3D.Normalize(Vector3D.TransformNormal((Vector3D)(Vector3)along, frame.World));
        var start = ToWorld(frame, size, middle - (Vector3D)(Vector3)along * 0.5);
        var width = minWidth;
        if (camera.HasValue)
            width = Math.Max(minWidth, (float)Vector3D.Distance(camera.Value, start) * 0.0025f * widthScale);

        // Lengthened by the line's width, so lines meeting at a corner close it
        start -= direction * (width / 2);
        var length = size + width;
        if (frame.RenderObjectId == uint.MaxValue)
        {
            MyTransparentGeometry.AddLineBillboard(SelectionMaterial, color.ToVector4(), start, direction, length, width);
            return;
        }

        var worldToLocal = frame.WorldToLocal;
        MyTransparentGeometry.AddLineBillboard(SelectionMaterial, color.ToVector4(), start, frame.RenderObjectId, ref worldToLocal, direction, length, width);
    }
}
