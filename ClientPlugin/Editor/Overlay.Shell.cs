using System;
using System.Collections.Generic;
using System.Linq;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Cube;
using Sandbox.Game.World;
using VRage.Game;
using VRage.Utils;
using VRageMath;
using VRageRender;

namespace ClientPlugin.Editor;

public static partial class Overlay
{
    private static readonly Vector3I[] Sides = { Vector3I.Right, Vector3I.Left, Vector3I.Up, Vector3I.Down, Vector3I.Backward, Vector3I.Forward };

    // How far off the blocks' faces the shell is drawn, in cells
    private const float ShellLift = 0.03f;

    // Line width per metre from the camera, so lines keep about the same width on screen
    private const float EdgeWidthPerMetre = 0.0035f;

    // The dark edges along a line with a halo
    private static readonly Color HaloColor = new Color(0, 0, 0, 150);

    // A solid line that stays fully visible right up to the faces it is drawn on: the game's line materials fade out
    // near surfaces like soft particles, and the shell is only a few centimetres off the blocks
    private static readonly MyStringId ShellMaterial = MyStringId.GetOrCompute("ShipyardShellLine");

    /// <summary>Registers <see cref="ShellMaterial"/> (a copy of the game's Square without the fading) when it is missing.</summary>
    private static MyStringId EnsureShellMaterial()
    {
        if (MyTransparentMaterials.ContainsMaterial(ShellMaterial))
            return ShellMaterial;
        if (!MyTransparentMaterials.TryGetMaterial(LineMaterial, out var square))
            return SelectionMaterial;

        var material = new MyTransparentMaterial(ShellMaterial, square.TextureType, square.Texture, square.GlossTexture, 0f,
            square.CanBeAffectedByOtherLights, square.AlphaMistingEnable, square.Color, square.ColorAdd, square.ShadowMultiplier, square.LightMultiplier,
            square.IsFlareOccluder, square.TriangleFaceCulling, square.UseAtlas, square.AlphaMistingStart, square.AlphaMistingEnd, square.AlphaSaturation,
            square.Reflectivity, square.AlphaCutout, square.TargetSize, square.Fresnel, square.ReflectionShadow, square.Gloss, square.GlossTextureAdd,
            square.SpecularColorFactor)
        {
            UVOffset = square.UVOffset,
            UVSize = square.UVSize,
        };
        MyTransparentMaterials.AddMaterial(material);
        return ShellMaterial;
    }

    /// <summary>
    /// Blocks drawn as one shell per grid: the edges where the surface they make up ends or turns a corner, and, with
    /// a <paramref name="tint"/>, their faces that face away from the other blocks. Blocks next to each other read as
    /// one region and a block left out among them shows as a gap, which an outline around each block hides (its
    /// neighbours' outlines draw its edges too). With a <paramref name="halo"/> the lines have dark edges, so they
    /// read on blocks of their own colour.
    /// </summary>
    public static void DrawShell(IEnumerable<MySlimBlock> blocks, Color line, Color? tint = null, float widthScale = 1f, bool halo = false)
    {
        foreach (var group in blocks.GroupBy(block => block.CubeGrid))
        {
            if (group.Key != null && !group.Key.MarkedForClose)
                DrawShell(group.Key, group, line, tint, widthScale, halo);
        }
    }

    private static void DrawShell(MyCubeGrid grid, IEnumerable<MySlimBlock> blocks, Color line, Color? tint, float widthScale, bool halo)
    {
        var cells = new HashSet<Vector3I>();
        foreach (var block in blocks)
        {
            foreach (var cell in CellBox.Cells(CellBox.Of(block)))
                cells.Add(cell);
        }

        DrawCellShell(grid, cells, line, tint, widthScale, halo);
    }

    /// <summary>The shell of cells of the grid, as <see cref="DrawShell(IEnumerable{MySlimBlock}, Color, Color?, float, bool)"/> draws blocks.</summary>
    public static void DrawCellShell(MyCubeGrid grid, ICollection<Vector3I> cells, Color line, Color? tint = null, float widthScale = 1f, bool halo = false)
    {
        if (cells.Count == 0 || grid == null || grid.MarkedForClose)
            return;

        var frame = new GridFrame(grid);
        var size = grid.GridSize;
        var minWidth = (grid.GridSizeEnum == MyCubeSize.Large ? 0.06f : 0.03f) * widthScale;
        var camera = MySector.MainCamera?.Position;

        // Each edge once, by twice its middle (cell units)
        var edges = new Dictionary<Vector3I, (Vector3D Middle, Vector3I Along)>();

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

                    var key = cell * 2 + side + toward;
                    if (edges.ContainsKey(key))
                        continue;

                    var along = toward == u || toward == -u ? v : u;
                    edges[key] = (face + (Vector3D)(Vector3)toward * (flatNeighbour ? 0.5 : 0.5 + ShellLift), along);
                }
            }
        }

        // How many edges end at each corner, by twice its position
        var ends = new Dictionary<Vector3I, int>();
        foreach (var edge in edges)
        {
            foreach (var end in new[] { edge.Key - edge.Value.Along, edge.Key + edge.Value.Along })
                ends[end] = ends.TryGetValue(end, out var count) ? count + 1 : 1;
        }

        foreach (var edge in edges)
        {
            var (middle, along) = edge.Value;
            var before = Continues(edges, ends, edge.Key, middle, -along);
            var after = Continues(edges, ends, edge.Key, middle, along);
            AddEdge(frame, size, middle, along, line, minWidth, widthScale, camera, halo, before, after);
        }
    }

    /// <summary>The edge goes on in a straight line past its end toward <paramref name="along"/>, and nothing else meets it there.</summary>
    private static bool Continues(Dictionary<Vector3I, (Vector3D Middle, Vector3I Along)> edges, Dictionary<Vector3I, int> ends, Vector3I key, Vector3D middle,
        Vector3I along) =>
        ends[key + along] == 2 && edges.TryGetValue(key + along * 2, out var next) &&
        Vector3D.DistanceSquared(next.Middle, middle + (Vector3D)(Vector3)along) < 1e-6;

    /// <summary>Where blocks will go: the symmetric colour.</summary>
    public static readonly Color GhostColor = new Color(60, 255, 215);

    /// <summary>What will be removed, or a copy that won't fit.</summary>
    public static readonly Color RemovalColor = new Color(255, 60, 50);

    /// <summary>A see-through ghost of blocks to come: the shell of their cells, with tinted faces.</summary>
    public static void DrawGhost(MyCubeGrid grid, ICollection<Vector3I> cells, Color color) => DrawCellShell(grid, cells, color, color * 0.2f, halo: true);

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

    /// <summary>
    /// What a right click with a block in hand removes besides the block the builder outlines, in red: the symmetric
    /// copies, and the whole subassembly (with the block itself, so it reads as one shell).
    /// </summary>
    public static void DrawRemoval(SymmetrySplit split) =>
        DrawShell((split.Leads.Count > 1 ? split.All : split.Followers).Take(MaxTargetOutlines), RemovalColor, RemovalColor * 0.2f, halo: true);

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
        MyTransparentGeometry.AddQuad(EnsureShellMaterial(), ref quad, color.ToVector4(), ref position);
    }

    /// <summary>
    /// One cell long edge. <paramref name="before"/> and <paramref name="after"/> tell that the line goes on in a
    /// straight line at that end, where it and its dark edges end exactly at the cell, so the next cell's line
    /// neither overlaps nor leaves a gap.
    /// </summary>
    private static void AddEdge(GridFrame frame, float size, Vector3D middle, Vector3I along, Color color, float minWidth, float widthScale, Vector3D? camera,
        bool halo, bool before, bool after)
    {
        var direction = (Vector3)Vector3D.Normalize(Vector3D.TransformNormal((Vector3D)(Vector3)along, frame.World));
        var start = ToWorld(frame, size, middle - (Vector3D)(Vector3)along * 0.5);
        var width = minWidth;
        if (camera.HasValue)
            width = Math.Max(minWidth, (float)Vector3D.Distance(camera.Value, start) * EdgeWidthPerMetre * widthScale);

        // Lengthened by half the line's width at a corner, so the lines meeting there close it
        var material = EnsureShellMaterial();
        var extendStart = before ? 0 : width / 2;
        AddLine(frame, material, color, start - direction * extendStart, direction, size + extendStart + (after ? 0 : width / 2), width);

        // Dark edges on both sides, stopping short of the corners so they don't cover the lines meeting there
        var trimStart = before ? 0 : width;
        var length = size - trimStart - (after ? 0 : width);
        if (!halo || !camera.HasValue || length <= width)
            return;

        var side = Vector3.Cross(direction, (Vector3)Vector3D.Normalize(camera.Value - start));
        if (side.LengthSquared() < 1e-6f)
            return;

        side.Normalize();
        var flank = width * 0.6f;
        var offset = side * (width + flank) / 2;
        AddLine(frame, material, HaloColor, start + direction * trimStart + offset, direction, length, flank);
        AddLine(frame, material, HaloColor, start + direction * trimStart - offset, direction, length, flank);
    }

    /// <summary>A line billboard, attached to the grid's render object when it has one, so it does not lag behind a moving grid.</summary>
    private static void AddLine(GridFrame frame, MyStringId material, Color color, Vector3D start, Vector3 direction, float length, float width)
    {
        if (frame.RenderObjectId == uint.MaxValue)
        {
            MyTransparentGeometry.AddLineBillboard(material, color.ToVector4(), start, direction, length, width);
            return;
        }

        var worldToLocal = frame.WorldToLocal;
        MyTransparentGeometry.AddLineBillboard(material, color.ToVector4(), start, frame.RenderObjectId, ref worldToLocal, direction, length, width);
    }
}
