using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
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

    // The dark edges along a line with a halo
    private static readonly Color HaloColor = new Color(0, 0, 0, 150);

    // A solid fill that stays fully visible right up to the faces it is drawn on: the game's Square fades out near
    // surfaces like soft particles, and the shell is only a few centimetres off the blocks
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
    /// neighbours' outlines draw its edges too). The edges are lines on the screen, only where the camera sees one
    /// of the faces they join, and with <paramref name="faintHidden"/> faint where it sees neither. With a
    /// <paramref name="halo"/> the seen lines have dark edges, so they read on blocks of their own colour.
    /// </summary>
    public static void DrawShell(IEnumerable<MySlimBlock> blocks, Color line, Color? tint = null, float widthScale = 1f, bool halo = false,
        bool faintHidden = false)
    {
        ShellSeen.Clear();
        ShellHidden.Clear();
        AddShellLines(blocks, tint, ShellSeen, faintHidden ? ShellHidden : null);

        if (faintHidden)
            DrawLines(ShellHidden, Faint(line), widthScale);
        DrawLines(ShellSeen, line, widthScale, halo);
    }

    /// <summary>The shell of cells of the grid, as <see cref="DrawShell"/> draws blocks.</summary>
    public static void DrawCellShell(MyCubeGrid grid, ICollection<Vector3I> cells, Color line, Color? tint = null, float widthScale = 1f, bool halo = false)
    {
        if (cells.Count == 0 || grid == null || grid.MarkedForClose)
            return;

        ShellSeen.Clear();
        foreach (var shell in CellShells.Get(grid, cells, set => new List<Shell> { new Shell(grid, set) }))
            shell.AddTo(tint, ShellSeen, null);
        DrawLines(ShellSeen, line, widthScale, halo);
    }

    /// <summary>Lets go of the shells kept from frame to frame, and the grids and blocks they hold.</summary>
    public static void ForgetShells()
    {
        BlockShells.Clear();
        CellShells.Clear();
        ShellSeen.Clear();
        ShellHidden.Clear();
    }

    private static readonly List<(Vector3D From, Vector3D To)> ShellSeen = new List<(Vector3D From, Vector3D To)>();
    private static readonly List<(Vector3D From, Vector3D To)> ShellHidden = new List<(Vector3D From, Vector3D To)>();

    private static readonly ShellCache<MySlimBlock> BlockShells = new ShellCache<MySlimBlock>();
    private static readonly ShellCache<Vector3I> CellShells = new ShellCache<Vector3I>();

    /// <summary>
    /// The edges of the blocks' shell, per grid as <see cref="DrawShell"/> finds them: into <paramref name="seen"/> where
    /// the camera sees a face they join, and the rest into <paramref name="hidden"/> when it is given. With a
    /// <paramref name="tint"/> their outer faces are tinted.
    /// </summary>
    private static void AddShellLines(IEnumerable<MySlimBlock> blocks, Color? tint, List<(Vector3D From, Vector3D To)> seen,
        List<(Vector3D From, Vector3D To)> hidden)
    {
        foreach (var shell in BlockShells.Get(null, blocks, MakeShells))
            shell.AddTo(tint, seen, hidden);
    }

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
    /// Shells kept by what they were made of (blocks, or cells of a grid) while they are drawn, and made again once a
    /// grid they are on has a block added or removed.
    /// </summary>
    private sealed class ShellCache<T>
    {
        // Enough for everything drawn in a frame: the selection, the hovered blocks and their copies, ghosts
        private const int Capacity = 16;

        private sealed class Entry
        {
            public object Owner;
            public ulong Fingerprint;
            public HashSet<T> Items;
            public List<Shell> Shells;
            public long Used;
        }

        private readonly List<Entry> entries = new List<Entry>();
        private readonly List<T> items = new List<T>();
        private long uses;

        public List<Shell> Get(object owner, IEnumerable<T> source, Func<HashSet<T>, List<Shell>> make)
        {
            items.Clear();
            items.AddRange(source);

            // Order doesn't matter, so the items' hashes are summed, after spreading each over all the bits
            var comparer = EqualityComparer<T>.Default;
            var fingerprint = (ulong)items.Count;
            foreach (var item in items)
                fingerprint += Spread((uint)comparer.GetHashCode(item));

            Entry stale = null;
            foreach (var entry in entries)
            {
                if (entry.Owner != owner || entry.Fingerprint != fingerprint || !entry.Items.SetEquals(items))
                    continue;

                if (entry.Shells.TrueForAll(shell => shell.IsCurrent))
                {
                    entry.Used = ++uses;
                    return entry.Shells;
                }

                stale = entry;
                break;
            }

            var set = new HashSet<T>(items);
            var made = new Entry { Owner = owner, Fingerprint = fingerprint, Items = set, Shells = make(set), Used = ++uses };
            if (stale != null)
                entries.Remove(stale);
            else if (entries.Count >= Capacity)
                entries.Remove(entries.OrderBy(entry => entry.Used).First());
            entries.Add(made);
            return made.Shells;
        }

        public void Clear()
        {
            entries.Clear();
            items.Clear();
        }

        private static ulong Spread(ulong x)
        {
            x += 0x9E3779B97F4A7C15UL;
            x = (x ^ (x >> 30)) * 0xBF58476D1CE4E5B9UL;
            x = (x ^ (x >> 27)) * 0x94D049BB133111EBUL;
            return x ^ (x >> 31);
        }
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
        /// Adds the lines the camera sees now to <paramref name="seenLines"/>, and the others to
        /// <paramref name="hiddenLines"/> when it is given. With a <paramref name="tint"/> the faces are tinted.
        /// </summary>
        public void AddTo(Color? tint, List<(Vector3D From, Vector3D To)> seenLines, List<(Vector3D From, Vector3D To)> hiddenLines)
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

            seenLines.AddRange(seen);
            hiddenLines?.AddRange(hidden);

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

    /// <summary>
    /// Which cells of a grid a block is in, as bits over the blocks' bounds, kept until a block is added or removed:
    /// what <see cref="MyCubeGrid.CubeExists"/> tells, without a lookup per cell.
    /// </summary>
    private sealed class Occupancy
    {
        // Over this many cells in the bounds (a grid with blocks far apart), cells are looked up in the grid instead
        private const long MaxCells = 1 << 25;

        private static readonly ConditionalWeakTable<MyCubeGrid, Occupancy> Kept = new ConditionalWeakTable<MyCubeGrid, Occupancy>();

        private readonly MyCubeGrid grid;
        private readonly int revision;
        private readonly Vector3I size;
        private readonly ulong[] bits;

        public Vector3I Min { get; }
        public Vector3I Max { get; }

        public static Occupancy Of(MyCubeGrid grid)
        {
            var revision = GridRevisions.Of(grid);
            if (Kept.TryGetValue(grid, out var kept) && kept.revision == revision)
                return kept;

            kept = new Occupancy(grid, revision);
            Kept.Remove(grid);
            Kept.Add(grid, kept);
            return kept;
        }

        private Occupancy(MyCubeGrid grid, int revision)
        {
            this.grid = grid;
            this.revision = revision;

            var blocks = grid.GetBlocks();
            if (blocks.Count == 0)
            {
                Min = Max = grid.Min;
                return;
            }

            var min = new Vector3I(int.MaxValue);
            var max = new Vector3I(int.MinValue);
            foreach (var block in blocks)
            {
                min = Vector3I.Min(min, block.Min);
                max = Vector3I.Max(max, block.Max);
            }

            Min = min;
            Max = max;
            size = max - min + 1;
            var volume = (long)size.X * size.Y * size.Z;
            if (volume > MaxCells)
                return;

            bits = new ulong[(volume + 63) / 64];
            foreach (var block in blocks)
            {
                foreach (var cell in CellBox.Cells(CellBox.Of(block)))
                {
                    var index = Index(cell);
                    bits[index >> 6] |= 1UL << (int)(index & 63);
                }
            }
        }

        public bool Contains(Vector3I cell)
        {
            if (bits == null)
                return grid.CubeExists(cell);

            var offset = cell - Min;
            if ((uint)offset.X >= (uint)size.X || (uint)offset.Y >= (uint)size.Y || (uint)offset.Z >= (uint)size.Z)
                return false;

            var index = Index(cell);
            return (bits[index >> 6] & (1UL << (int)(index & 63))) != 0;
        }

        private long Index(Vector3I cell)
        {
            var offset = cell - Min;
            return ((long)offset.Z * size.Y + offset.Y) * size.X + offset.X;
        }
    }

    /// <summary>
    /// What of a grid the camera sees: whatever no cell of the grid is in front of, a block's or an unbuilt one of a
    /// shell. Whole cells stand for blocks, so a slope or a window hides what is behind it.
    /// </summary>
    private readonly struct CellSight
    {
        // Pieces a line is split into at most, each tested on its own
        private const int MaxPieces = 256;

        private readonly Occupancy occupancy;
        private readonly HashSet<Vector3I> unbuilt;
        private readonly MatrixD worldToCells;
        private readonly Vector3D? camera;
        private readonly Vector3I min;
        private readonly Vector3I max;

        // The cells' bounds as a box, in cells
        private readonly Vector3D low;
        private readonly Vector3D high;

        /// <summary>What of the grid's blocks the camera sees from where it is now.</summary>
        public CellSight(MyCubeGrid grid)
        {
            occupancy = Occupancy.Of(grid);
            unbuilt = null;
            worldToCells = MatrixD.Invert(WorldOf(grid)) * MatrixD.CreateScale(1.0 / grid.GridSize);
            var position = MySector.MainCamera?.Position;
            camera = position.HasValue ? Vector3D.Transform(position.Value, worldToCells) : null;
            min = occupancy.Min;
            max = occupancy.Max;
            low = (Vector3D)min - 0.5;
            high = (Vector3D)max + 0.5;
        }

        /// <param name="unbuilt">Cells no block is in that hide what is behind them too.</param>
        /// <param name="min">The least corner of the bounds of the blocks' and the unbuilt cells.</param>
        /// <param name="camera">Where the camera is, in cells.</param>
        public CellSight(Occupancy occupancy, HashSet<Vector3I> unbuilt, Vector3I min, Vector3I max, MatrixD worldToCells, Vector3D? camera)
        {
            this.occupancy = occupancy;
            this.unbuilt = unbuilt;
            this.worldToCells = worldToCells;
            this.camera = camera;
            this.min = min;
            this.max = max;
            low = (Vector3D)min - 0.5;
            high = (Vector3D)max + 0.5;
        }

        /// <summary>The face of the cell toward <paramref name="side"/> is turned to the camera with nothing in front of it.</summary>
        public bool Sees(Vector3I cell, Vector3I side)
        {
            if (!camera.HasValue)
                return true;

            var normal = (Vector3D)(Vector3)side;
            var face = (Vector3D)cell + normal * 0.5;
            return Vector3D.Dot(camera.Value - face, normal) > 0 && !IsBlocked(face + normal * 1e-4, camera.Value);
        }

        /// <summary>
        /// Adds the line in the world, about a cell at a time, to <paramref name="seen"/> where nothing is in front of
        /// it and to <paramref name="hidden"/> where the grid is, each straight stretch as one line.
        /// </summary>
        public void Split(Vector3D from, Vector3D to, List<(Vector3D From, Vector3D To)> seen, List<(Vector3D From, Vector3D To)> hidden)
        {
            if (!camera.HasValue)
            {
                seen.Add((from, to));
                return;
            }

            var a = Vector3D.Transform(from, worldToCells);
            var b = Vector3D.Transform(to, worldToCells);
            var pieces = (int)Math.Min(MaxPieces, Math.Max(1, Math.Ceiling(Vector3D.Distance(a, b))));
            var runStart = 0;
            var runHidden = IsPieceHidden(a, b, 0, pieces);
            for (var i = 1; i <= pieces; i++)
            {
                var pieceHidden = i < pieces && IsPieceHidden(a, b, i, pieces);
                if (i < pieces && pieceHidden == runHidden)
                    continue;

                (runHidden ? hidden : seen).Add((Vector3D.Lerp(from, to, (double)runStart / pieces), Vector3D.Lerp(from, to, (double)i / pieces)));
                runStart = i;
                runHidden = pieceHidden;
            }
        }

        // The piece's middle, a little toward the camera, so a line along a block's surface counts as in front of it
        private bool IsPieceHidden(Vector3D a, Vector3D b, int piece, int pieces)
        {
            var middle = Vector3D.Lerp(a, b, (piece + 0.5) / pieces);
            return IsBlocked(middle + Vector3D.Normalize(camera.Value - middle) * 1e-3, camera.Value);
        }

        /// <summary>A cell is taken on the way from <paramref name="from"/> to <paramref name="to"/> (in cells), stepping from cell to cell.</summary>
        private bool IsBlocked(Vector3D from, Vector3D to)
        {
            // Only the part of the way among the grid's cells
            var direction = to - from;
            double enter = 0, exit = 1;
            if (!Clip(from.X, direction.X, low.X, high.X, ref enter, ref exit) || !Clip(from.Y, direction.Y, low.Y, high.Y, ref enter, ref exit) ||
                !Clip(from.Z, direction.Z, low.Z, high.Z, ref enter, ref exit))
                return false;

            var entry = from + direction * enter;
            var current = Vector3I.Min(Vector3I.Max(new Vector3I((int)Math.Floor(entry.X + 0.5), (int)Math.Floor(entry.Y + 0.5), (int)Math.Floor(entry.Z + 0.5)), min), max);
            var step = new Vector3I(Math.Sign(direction.X), Math.Sign(direction.Y), Math.Sign(direction.Z));
            var next = new Vector3D(NextBoundary(from.X, current.X, step.X, direction.X), NextBoundary(from.Y, current.Y, step.Y, direction.Y),
                NextBoundary(from.Z, current.Z, step.Z, direction.Z));
            var delta = new Vector3D(step.X == 0 ? double.MaxValue : Math.Abs(1 / direction.X), step.Y == 0 ? double.MaxValue : Math.Abs(1 / direction.Y),
                step.Z == 0 ? double.MaxValue : Math.Abs(1 / direction.Z));

            for (var steps = max.X - min.X + max.Y - min.Y + max.Z - min.Z + 3; steps > 0; steps--)
            {
                if (occupancy.Contains(current) || (unbuilt != null && unbuilt.Contains(current)))
                    return true;

                if (next.X <= next.Y && next.X <= next.Z)
                {
                    if (next.X > exit)
                        return false;
                    current.X += step.X;
                    next.X += delta.X;
                }
                else if (next.Y <= next.Z)
                {
                    if (next.Y > exit)
                        return false;
                    current.Y += step.Y;
                    next.Y += delta.Y;
                }
                else
                {
                    if (next.Z > exit)
                        return false;
                    current.Z += step.Z;
                    next.Z += delta.Z;
                }
            }

            return false;
        }

        /// <summary>Narrows [enter, exit] along the way to where it is between low and high on one axis, false when nothing is left.</summary>
        private static bool Clip(double start, double along, double low, double high, ref double enter, ref double exit)
        {
            if (Math.Abs(along) < 1e-12)
                return start >= low && start <= high;

            var t0 = (low - start) / along;
            var t1 = (high - start) / along;
            enter = Math.Max(enter, Math.Min(t0, t1));
            exit = Math.Min(exit, Math.Max(t0, t1));
            return enter <= exit;
        }

        // Along the way, where it leaves the cell on one axis
        private static double NextBoundary(double from, int cell, int step, double direction) =>
            step == 0 ? double.MaxValue : (cell + 0.5 * step - from) / direction;
    }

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

    private static Vector3D ToWorld(MatrixD world, float size, Vector3D cells) => Vector3D.Transform(cells * size, world);
}
