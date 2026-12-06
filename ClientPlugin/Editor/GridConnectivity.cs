using System.Collections.Generic;
using System.Linq;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Cube;
using VRage.Game;
using VRageMath;

namespace ClientPlugin.Editor;

/// <summary>A connected piece of a grid, and whether it has a block that can stand alone (pieces without one are removed by the game).</summary>
public sealed record GridPiece(List<MySlimBlock> Blocks, bool StandsAlone);

/// <summary>
/// Which blocks of a grid hold together, by the game's rule: blocks are connected through mount points on the faces
/// they share, and a loose piece without any block that can stand alone is removed.
/// </summary>
public static class GridConnectivity
{
    private static readonly Vector3I[] Directions = { Vector3I.Right, Vector3I.Left, Vector3I.Up, Vector3I.Down, Vector3I.Backward, Vector3I.Forward };

    /// <summary>The pieces the grid is in now, largest first.</summary>
    public static List<GridPiece> Pieces(MyCubeGrid grid)
    {
        var pieces = new UnionFind(grid);
        for (var i = 0; i < pieces.Blocks.Count; i++)
        {
            foreach (var neighbour in pieces.Blocks[i].Neighbours)
            {
                if (pieces.Index.TryGetValue(neighbour, out var j))
                    pieces.Union(i, j);
            }
        }

        return pieces.Groups().OrderByDescending(piece => piece.Blocks.Count).ToList();
    }

    /// <summary>
    /// How many separate pieces the grid has with the <paramref name="moving"/> blocks at the transform. Blocks that
    /// keep their places relative to each other keep the connections the game already found; only moved blocks
    /// against blocks that stay are checked. <paramref name="lost"/> counts the blocks in pieces without any block
    /// that can stand alone, which the game removes.
    /// </summary>
    public static int CountPieces(MyCubeGrid grid, HashSet<MySlimBlock> moving, MatrixI transform, out int lost)
    {
        var pieces = new UnionFind(grid);
        for (var i = 0; i < pieces.Blocks.Count; i++)
        {
            var moved = moving.Contains(pieces.Blocks[i]);
            foreach (var neighbour in pieces.Blocks[i].Neighbours)
            {
                if (moving.Contains(neighbour) == moved && pieces.Index.TryGetValue(neighbour, out var j))
                    pieces.Union(i, j);
            }
        }

        foreach (var block in moving)
        {
            if (!pieces.Index.TryGetValue(block, out var self))
                continue;

            var definition = block.BlockDefinition;
            var mountPoints = definition.GetBuildProgressModelMountPoints(block.BuildLevelRatio);
            var orientation = MatrixI.Transform(ref block.Orientation, ref transform);
            var position = Vector3I.Transform(block.Position, transform);
            var box = CellTransform.Apply(transform, CellBox.Of(block));

            foreach (var direction in Directions)
            {
                var normal = direction;
                foreach (var cell in CellBox.FaceCells(box, direction))
                {
                    var other = grid.GetCubeBlock(cell + direction);
                    if (other == null || moving.Contains(other) || pieces.Find(pieces.Index[other]) == pieces.Find(self))
                        continue;

                    var otherMountPoints = other.BlockDefinition.GetBuildProgressModelMountPoints(other.BuildLevelRatio);
                    if (MyCubeGrid.CheckMountPointsForSide(definition, mountPoints, ref orientation, ref position, ref normal,
                            other.BlockDefinition, otherMountPoints, ref other.Orientation, ref other.Position))
                        pieces.Union(self, pieces.Index[other]);
                }
            }
        }

        var groups = pieces.Groups();
        lost = groups.Where(piece => !piece.StandsAlone).Sum(piece => piece.Blocks.Count);
        return groups.Count;
    }

    /// <summary>
    /// How many pieces a copy of the <paramref name="blocks"/> at the transform would be in that don't hold on to the
    /// grid (the blocks themselves stay where they are). <paramref name="lost"/> counts the copied blocks in such
    /// pieces without any block that can stand alone.
    /// </summary>
    public static int LooseCopyPieces(MyCubeGrid grid, List<MySlimBlock> blocks, MatrixI transform, out int lost)
    {
        var index = new Dictionary<MySlimBlock, int>(blocks.Count);
        for (var i = 0; i < blocks.Count; i++)
            index[blocks[i]] = i;

        var parent = Enumerable.Range(0, blocks.Count).ToArray();
        int Find(int i)
        {
            while (parent[i] != i)
                i = parent[i] = parent[parent[i]];
            return i;
        }

        // The copy holds together like the blocks it copies
        for (var i = 0; i < blocks.Count; i++)
        {
            foreach (var neighbour in blocks[i].Neighbours)
            {
                if (index.TryGetValue(neighbour, out var j))
                    parent[Find(i)] = Find(j);
            }
        }

        var attached = new HashSet<int>();
        for (var i = 0; i < blocks.Count; i++)
        {
            if (attached.Contains(Find(i)))
                continue;

            var block = blocks[i];
            var definition = block.BlockDefinition;
            var mountPoints = definition.GetBuildProgressModelMountPoints(block.BuildLevelRatio);
            var orientation = MatrixI.Transform(ref block.Orientation, ref transform);
            var position = Vector3I.Transform(block.Position, transform);
            var box = CellTransform.Apply(transform, CellBox.Of(block));
            if (TouchesGrid(grid, definition, mountPoints, orientation, position, box))
                attached.Add(Find(i));
        }

        var loose = new HashSet<int>();
        var standAlone = new HashSet<int>();
        for (var i = 0; i < blocks.Count; i++)
        {
            var root = Find(i);
            if (attached.Contains(root))
                continue;

            loose.Add(root);
            if (blocks[i].BlockDefinition.IsStandAlone)
                standAlone.Add(root);
        }

        lost = Enumerable.Range(0, blocks.Count).Count(i => loose.Contains(Find(i)) && !standAlone.Contains(Find(i)));
        return loose.Count;
    }

    /// <summary>A block at the orientation and position would be connected to a block of the grid next to it.</summary>
    private static bool TouchesGrid(MyCubeGrid grid, Sandbox.Definitions.MyCubeBlockDefinition definition, Sandbox.Definitions.MyCubeBlockDefinition.MountPoint[] mountPoints,
        MyBlockOrientation orientation, Vector3I position, BoundingBoxI box)
    {
        foreach (var direction in Directions)
        {
            var normal = direction;
            foreach (var cell in CellBox.FaceCells(box, direction))
            {
                var other = grid.GetCubeBlock(cell + direction);
                if (other == null)
                    continue;

                var otherMountPoints = other.BlockDefinition.GetBuildProgressModelMountPoints(other.BuildLevelRatio);
                if (MyCubeGrid.CheckMountPointsForSide(definition, mountPoints, ref orientation, ref position, ref normal,
                        other.BlockDefinition, otherMountPoints, ref other.Orientation, ref other.Position))
                    return true;
            }
        }

        return false;
    }

    /// <summary>The grid's blocks, joined into pieces as connections are found.</summary>
    private sealed class UnionFind
    {
        public readonly List<MySlimBlock> Blocks;
        public readonly Dictionary<MySlimBlock, int> Index;
        private readonly int[] parent;

        public UnionFind(MyCubeGrid grid)
        {
            Blocks = grid.GetBlocks().ToList();
            Index = new Dictionary<MySlimBlock, int>(Blocks.Count);
            parent = new int[Blocks.Count];
            for (var i = 0; i < Blocks.Count; i++)
            {
                Index[Blocks[i]] = i;
                parent[i] = i;
            }
        }

        public int Find(int i)
        {
            while (parent[i] != i)
                i = parent[i] = parent[parent[i]];
            return i;
        }

        public void Union(int a, int b) => parent[Find(a)] = Find(b);

        public List<GridPiece> Groups()
        {
            var groups = new Dictionary<int, GridPiece>();
            for (var i = 0; i < Blocks.Count; i++)
            {
                var root = Find(i);
                if (!groups.TryGetValue(root, out var piece))
                    groups[root] = piece = new GridPiece(new List<MySlimBlock>(), false);

                piece.Blocks.Add(Blocks[i]);
                if (!piece.StandsAlone && Blocks[i].BlockDefinition.IsStandAlone)
                    groups[root] = piece with { StandsAlone = true };
            }

            return groups.Values.ToList();
        }
    }
}
