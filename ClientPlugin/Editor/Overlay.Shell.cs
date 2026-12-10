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

    // How far off the blocks' faces the tint is drawn, in cells
    private const float ShellLift = 0.03f;

    // A solid fill that stays fully visible right up to the faces it is drawn on: the game's Square fades out near
    // surfaces like soft particles, and the shell is only a few centimetres off the blocks
    private static readonly MyStringId ShellMaterial = MyStringId.GetOrCompute("DrydockShellLine");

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
    /// neighbours' outlines draw its edges too). The edges are lines on the screen where the camera sees one of the
    /// faces they join. With a <paramref name="halo"/> they have dark edges, so they read on blocks of their own
    /// colour, and are faint where the camera sees neither face.
    /// </summary>
    public static void DrawShell(ScreenLines lines, IEnumerable<MySlimBlock> blocks, Color line, Color? tint = null, float widthScale = 1f, bool halo = false)
    {
        foreach (var shell in BlockShells.Get(null, blocks, MakeShells))
            shell.AddTo(lines, line, tint, widthScale, halo);
    }

    /// <summary>The shell of cells of the grid, as <see cref="DrawShell"/> draws blocks.</summary>
    public static void DrawCellShell(ScreenLines lines, MyCubeGrid grid, ICollection<Vector3I> cells, Color line, Color? tint = null, float widthScale = 1f,
        bool halo = false)
    {
        if (cells.Count == 0 || grid == null || grid.MarkedForClose)
            return;

        foreach (var shell in CellShells.Get(grid, cells, set => new List<Shell> { new Shell(grid, set) }))
            shell.AddTo(lines, line, tint, widthScale, halo);
    }

    /// <summary>Lets go of the shells kept from frame to frame, and the grids and blocks they hold.</summary>
    public static void ForgetShells()
    {
        BlockShells.Clear();
        CellShells.Clear();
    }

    private static readonly ShellCache<MySlimBlock> BlockShells = new ShellCache<MySlimBlock>();
    private static readonly ShellCache<Vector3I> CellShells = new ShellCache<Vector3I>();

    private static List<Shell> MakeShells(HashSet<MySlimBlock> blocks)
    {
        var shells = new List<Shell>();
        foreach (var group in blocks.GroupBy(block => block.CubeGrid))
        {
            if (group.Key == null || group.Key.MarkedForClose)
                continue;

            var cells = new HashSet<Vector3I>();
            foreach (var block in group)
            {
                foreach (var cell in CellBox.Cells(CellBox.Of(block)))
                    cells.Add(cell);
            }

            shells.Add(new Shell(group.Key, cells));
        }

        return shells;
    }

    /// <summary>
    /// The shell of cells of a grid, kept from frame to frame: its faces and edges, which of them the camera sees
    /// until the camera moves against the grid, and where its lines are in the world until the grid moves.
    /// </summary>
    private sealed class Shell
    {
        private readonly MyCubeGrid grid;
        private readonly int revision;

        // Cells no block is in (a ghost's), which hide what is behind them as blocks do, and the bounds of all the cells
        private readonly HashSet<Vector3I> unbuilt;
        private readonly Vector3I min;
        private readonly Vector3I max;

        // The faces that face away from the other cells, and the edge on each of their four sides, -1 where the face
        // goes on flat into the next one
        private readonly Vector3I[] faceCells;
        private readonly Vector3I[] faceSides;
        private readonly int[] faceEdges;

        // The edges (in cells, along a positive axis) and the edge each goes on into in a straight line at either
        // end, -1 where it ends or another edge meets it there
        private readonly Vector3D[] middles;
        private readonly Vector3I[] alongs;
        private readonly int[] nexts;
        private readonly int[] previous;

        // The faces as few rectangles as cover them, for the tint, in cells
        private readonly (Vector3D Center, Vector3D HalfU, Vector3D HalfV)[] patches;

        // Where the camera was (in cells) when the edges it sees were worked out, and the runs of edges seen alike
        private bool sighted;
        private Vector3D? sightedFrom;
        private readonly bool[] edgeSeen;
        private readonly List<(Vector3D From, Vector3D To)> seenRuns = new List<(Vector3D From, Vector3D To)>();
        private readonly List<(Vector3D From, Vector3D To)> hiddenRuns = new List<(Vector3D From, Vector3D To)>();

        // Where the grid was when the runs and patches were put in the world
        private bool placed;
        private MatrixD placedAt;
        private readonly List<(Vector3D From, Vector3D To)> seen = new List<(Vector3D From, Vector3D To)>();
        private readonly List<(Vector3D From, Vector3D To)> hidden = new List<(Vector3D From, Vector3D To)>();
        private readonly MyQuadD[] quads;
        private readonly Vector3D[] quadCenters;

        public Shell(MyCubeGrid grid, HashSet<Vector3I> cells)
        {
            this.grid = grid;
            revision = GridRevisions.Of(grid);

            var occupancy = Occupancy.Of(grid);
            min = occupancy.Min;
            max = occupancy.Max;
            foreach (var cell in cells)
            {
                min = Vector3I.Min(min, cell);
                max = Vector3I.Max(max, cell);
                if (!occupancy.Contains(cell))
                    (unbuilt ??= new HashSet<Vector3I>()).Add(cell);
            }

            var faces = new List<(Vector3I Cell, Vector3I Side)>();
            var edgesOfFaces = new List<int>();
            var edgeAt = new Dictionary<Vector3I, int>();
            var middleList = new List<Vector3D>();
            var alongList = new List<Vector3I>();
            foreach (var cell in cells)
            {
                foreach (var side in Sides)
                {
                    if (cells.Contains(cell + side))
                        continue;

                    faces.Add((cell, side));
                    var (u, v) = Tangents(side);
                    foreach (var toward in new[] { u, -u, v, -v })
                    {
                        // A seam between two faces of the same flat patch is no edge
                        if (cells.Contains(cell + toward) && !cells.Contains(cell + toward + side))
                        {
                            edgesOfFaces.Add(-1);
                            continue;
                        }

                        // Each edge once, by twice its middle
                        var key = cell * 2 + side + toward;
                        if (!edgeAt.TryGetValue(key, out var edge))
                        {
                            edge = middleList.Count;
                            edgeAt[key] = edge;
                            middleList.Add((Vector3D)cell + (Vector3D)(Vector3)(side + toward) * 0.5);
                            alongList.Add(toward == u || toward == -u ? v : u);
                        }

                        edgesOfFaces.Add(edge);
                    }
                }
            }

            faceCells = faces.Select(face => face.Cell).ToArray();
            faceSides = faces.Select(face => face.Side).ToArray();
            faceEdges = edgesOfFaces.ToArray();
            middles = middleList.ToArray();
            alongs = alongList.ToArray();

            // How many edges end at each corner, by twice its position
            var ends = new Dictionary<Vector3I, int>();
            foreach (var pair in edgeAt)
            {
                var along = alongs[pair.Value];
                foreach (var end in new[] { pair.Key - along, pair.Key + along })
                    ends[end] = ends.TryGetValue(end, out var count) ? count + 1 : 1;
            }

            nexts = new int[middles.Length];
            previous = new int[middles.Length];
            foreach (var pair in edgeAt)
            {
                var along = alongs[pair.Value];
                nexts[pair.Value] = ends[pair.Key + along] == 2 && edgeAt.TryGetValue(pair.Key + along * 2, out var next) ? next : -1;
                previous[pair.Value] = ends[pair.Key - along] == 2 && edgeAt.TryGetValue(pair.Key - along * 2, out var last) ? last : -1;
            }

            edgeSeen = new bool[middles.Length];
            patches = Patches(faces);
            quads = new MyQuadD[patches.Length];
            quadCenters = new Vector3D[patches.Length];
        }

        /// <summary>The grid is open and has had no block added or removed since the shell was made.</summary>
        public bool IsCurrent => !grid.MarkedForClose && GridRevisions.Of(grid) == revision;

        /// <summary>
        /// Adds the lines the camera sees now, and with a <paramref name="halo"/> the others faint. With a
        /// <paramref name="tint"/> the faces are tinted.
        /// </summary>
        public void AddTo(ScreenLines lines, Color line, Color? tint, float widthScale, bool halo)
        {
            var world = WorldOf(grid);
            var size = grid.GridSize;
            var worldToCells = MatrixD.Invert(world) * MatrixD.CreateScale(1.0 / size);
            var camera = MySector.MainCamera?.Position;
            Vector3D? eye = camera.HasValue ? Vector3D.Transform(camera.Value, worldToCells) : null;

            if (!sighted || !Nullable.Equals(eye, sightedFrom))
            {
                See(new CellSight(Occupancy.Of(grid), unbuilt, min, max, worldToCells, eye));
                sighted = true;
                sightedFrom = eye;
                placed = false;
            }

            if (!placed || !world.Equals(placedAt))
            {
                Place(world, size);
                placed = true;
                placedAt = world;
            }

            lines.Add(seen, line, widthScale, halo);
            if (halo)
                lines.AddFaint(hidden, line, widthScale);

            if (!tint.HasValue)
                return;

            var color = tint.Value.ToVector4();
            var material = EnsureShellMaterial();
            for (var i = 0; i < quads.Length; i++)
                MyTransparentGeometry.AddQuad(material, ref quads[i], color, ref quadCenters[i]);
        }

        /// <summary>Which edges the sight sees (an edge where it sees a face the edge joins), as runs of edges seen alike.</summary>
        private void See(CellSight sight)
        {
            Array.Clear(edgeSeen, 0, edgeSeen.Length);
            for (var face = 0; face < faceCells.Length; face++)
            {
                if (!sight.Sees(faceCells[face], faceSides[face]))
                    continue;

                for (var i = face * 4; i < face * 4 + 4; i++)
                {
                    if (faceEdges[i] >= 0)
                        edgeSeen[faceEdges[i]] = true;
                }
            }

            seenRuns.Clear();
            hiddenRuns.Clear();
            for (var edge = 0; edge < middles.Length; edge++)
            {
                var seenAlike = edgeSeen[edge];
                if (previous[edge] >= 0 && edgeSeen[previous[edge]] == seenAlike)
                    continue;

                var last = edge;
                while (nexts[last] >= 0 && edgeSeen[nexts[last]] == seenAlike)
                    last = nexts[last];

                var half = (Vector3D)(Vector3)alongs[edge] * 0.5;
                (seenAlike ? seenRuns : hiddenRuns).Add((middles[edge] - half, middles[last] + half));
            }
        }

        private void Place(MatrixD world, float size)
        {
            seen.Clear();
            foreach (var (from, to) in seenRuns)
                seen.Add((ToWorld(world, size, from), ToWorld(world, size, to)));

            hidden.Clear();
            foreach (var (from, to) in hiddenRuns)
                hidden.Add((ToWorld(world, size, from), ToWorld(world, size, to)));

            for (var i = 0; i < patches.Length; i++)
            {
                var (center, halfU, halfV) = patches[i];
                quads[i] = new MyQuadD
                {
                    Point0 = ToWorld(world, size, center - halfU - halfV),
                    Point1 = ToWorld(world, size, center + halfU - halfV),
                    Point2 = ToWorld(world, size, center + halfU + halfV),
                    Point3 = ToWorld(world, size, center - halfU + halfV),
                };
                quadCenters[i] = ToWorld(world, size, center);
            }
        }

        /// <summary>
        /// The faces, lifted off the blocks, as rectangles each covering faces next to each other in one plane: a
        /// face's row along the plane, then as many rows above it as are as wide.
        /// </summary>
        private static (Vector3D Center, Vector3D HalfU, Vector3D HalfV)[] Patches(List<(Vector3I Cell, Vector3I Side)> faces)
        {
            var patches = new List<(Vector3D Center, Vector3D HalfU, Vector3D HalfV)>();
            foreach (var group in faces.GroupBy(face => face.Side, face => face.Cell))
            {
                var side = group.Key;
                var (u, v) = Tangents(side);
                var left = new HashSet<Vector3I>(group);
                foreach (var start in group.OrderBy(cell => Dot(cell, side)).ThenBy(cell => Dot(cell, v)).ThenBy(cell => Dot(cell, u)))
                {
                    if (!left.Contains(start))
                        continue;

                    var width = 1;
                    while (left.Contains(start + u * width))
                        width++;

                    var height = 1;
                    while (Enumerable.Range(0, width).All(i => left.Contains(start + u * i + v * height)))
                        height++;

                    for (var i = 0; i < width; i++)
                    {
                        for (var j = 0; j < height; j++)
                            left.Remove(start + u * i + v * j);
                    }

                    var center = (Vector3D)start + (Vector3D)(Vector3)u * ((width - 1) / 2.0) + (Vector3D)(Vector3)v * ((height - 1) / 2.0) +
                                 (Vector3D)(Vector3)side * (0.5 + ShellLift);
                    patches.Add((center, (Vector3D)(Vector3)u * (width / 2.0), (Vector3D)(Vector3)v * (height / 2.0)));
                }
            }

            return patches.ToArray();
        }

        private static int Dot(Vector3I a, Vector3I b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;
    }

    /// <summary>Where blocks will go: the symmetric colour.</summary>
    public static readonly Color GhostColor = new Color(60, 255, 215);

    /// <summary>What will be removed, or a copy that won't fit.</summary>
    public static readonly Color RemovalColor = new Color(255, 60, 50);

    /// <summary>
    /// A see-through ghost of blocks to come: the shell of their cells, with tinted faces, and with a
    /// <paramref name="halo"/> (<see cref="DrawShell"/>) unless the ghost is big.
    /// </summary>
    public static void DrawGhost(ScreenLines lines, MyCubeGrid grid, ICollection<Vector3I> cells, Color color, bool halo) =>
        DrawCellShell(lines, grid, cells, color, color * 0.2f, halo: halo);

    /// <summary>A box around cells of the grid, for more cells than a ghost is drawn for.</summary>
    public static void DrawGhostBox(ScreenLines lines, MyCubeGrid grid, ICollection<Vector3I> cells, Color color)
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

        DrawGhostBox(lines, grid, new BoundingBoxI(min, max), color);
    }

    public static void DrawGhostBox(ScreenLines lines, MyCubeGrid grid, BoundingBoxI cells, Color color)
    {
        if (grid != null && !grid.MarkedForClose)
            DrawCellBox(lines, grid, cells, color, 0.05);
    }

    /// <summary>
    /// What a right click with a block in hand removes besides the block the builder outlines, in red: the symmetric
    /// copies, and the whole subassembly (with the block itself, so it reads as one shell).
    /// </summary>
    public static void DrawRemoval(ScreenLines lines, SymmetrySplit split) =>
        DrawShell(lines, (split.Leads.Count > 1 ? split.All : split.Followers).Take(MaxTargetOutlines), RemovalColor, RemovalColor * 0.2f, halo: true);

    /// <summary>Two axes along a face with the normal.</summary>
    private static (Vector3I U, Vector3I V) Tangents(Vector3I normal) =>
        normal.X != 0 ? (Vector3I.Up, Vector3I.Backward) : normal.Y != 0 ? (Vector3I.Right, Vector3I.Backward) : (Vector3I.Right, Vector3I.Up);

    private static Vector3D ToWorld(MatrixD world, float size, Vector3D cells) => Vector3D.Transform(cells * size, world);
}
