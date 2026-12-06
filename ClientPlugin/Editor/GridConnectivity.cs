using System;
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
        var pieces = new UnionFind(grid.GetBlocks().ToList());
        pieces.JoinNeighbours();
        return pieces.Groups().OrderByDescending(piece => piece.Blocks.Count).ToList();
    }

    /// <summary>
    /// How many separate pieces the grid has with the <paramref name="moving"/> blocks at the transform. Blocks that
    /// keep their places relative to each other keep the connections the game already found; only moved blocks
    /// against blocks that stay are checked. <paramref name="lost"/> counts the blocks in pieces without any block
    /// that can stand alone, which the game removes.
    /// </summary>
    public static int CountPieces(MyCubeGrid grid, HashSet<MySlimBlock> moving, MatrixI transform, out int lost) =>
        CountPieces(grid, moving, _ => transform, out lost);

    /// <summary>The same, each moving block at its own transform (blocks and their symmetric copies).</summary>
    public static int CountPieces(MyCubeGrid grid, HashSet<MySlimBlock> moving, Func<MySlimBlock, MatrixI> transformOf, out int lost)
    {
        // Moving blocks stay together only if they move alike
        var pieces = new UnionFind(grid.GetBlocks().ToList());
        pieces.JoinNeighbours((block, neighbour) => moving.Contains(block)
            ? moving.Contains(neighbour) && CellTransform.Equals(transformOf(block), transformOf(neighbour))
            : !moving.Contains(neighbour));

        // Where the moving blocks land: blocks that move differently (a block and its symmetric copy) can end up
        // against each other there. The cells they leave are empty.
        var landed = new Dictionary<Vector3I, MySlimBlock>();
        foreach (var block in moving)
        {
            foreach (var cell in CellBox.Cells(CellTransform.Apply(transformOf(block), CellBox.Of(block))))
                landed[cell] = block;
        }

        (MySlimBlock, MatrixI)? At(Vector3I cell)
        {
            if (landed.TryGetValue(cell, out var movedHere))
                return (movedHere, transformOf(movedHere));

            var staying = grid.GetCubeBlock(cell);
            return staying == null || moving.Contains(staying) ? null : (staying, CellTransform.Identity);
        }

        foreach (var block in moving)
        {
            if (!pieces.Index.TryGetValue(block, out var self))
                continue;

            // Blocks already in the same piece need no check
            var connected = Connections(block, transformOf(block), At, other => pieces.Find(pieces.Index[other]) == pieces.Find(self));
            foreach (var other in connected)
                pieces.Union(self, pieces.Index[other]);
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
        // The copy holds together like the blocks it copies
        var copy = new UnionFind(blocks);
        copy.JoinNeighbours();

        var attached = new HashSet<MySlimBlock>(blocks.Where(block => Connections(block, transform, cell => InPlace(grid, cell), skip: null).Any()));
        var loose = copy.Groups().Where(piece => !piece.Blocks.Any(attached.Contains)).ToList();
        lost = loose.Where(piece => !piece.StandsAlone).Sum(piece => piece.Blocks.Count);
        return loose.Count;
    }

    /// <summary>The grid's block at the cell, where it is.</summary>
    private static (MySlimBlock, MatrixI)? InPlace(MyCubeGrid grid, Vector3I cell) =>
        grid.GetCubeBlock(cell) is { } block ? (block, CellTransform.Identity) : null;

    /// <summary>
    /// The blocks the block, at the transform, would be connected to through mount points on the faces they share,
    /// apart from those <paramref name="skip"/> leaves out. <paramref name="at"/> gives the block at a cell with the
    /// transform it is at. Found lazily, one at a time.
    /// </summary>
    private static IEnumerable<MySlimBlock> Connections(MySlimBlock block, MatrixI transform, Func<Vector3I, (MySlimBlock Block, MatrixI Transform)?> at,
        Func<MySlimBlock, bool> skip)
    {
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
                var found = at(cell + direction);
                if (found == null)
                    continue;

                // A copy can touch the very block it copies, so that one counts too
                var (other, otherTransform) = found.Value;
                if (skip?.Invoke(other) == true)
                    continue;

                var otherOrientation = MatrixI.Transform(ref other.Orientation, ref otherTransform);
                var otherPosition = Vector3I.Transform(other.Position, otherTransform);
                var otherMountPoints = other.BlockDefinition.GetBuildProgressModelMountPoints(other.BuildLevelRatio);
                if (MyCubeGrid.CheckMountPointsForSide(definition, mountPoints, ref orientation, ref position, ref normal,
                        other.BlockDefinition, otherMountPoints, ref otherOrientation, ref otherPosition))
                    yield return other;
            }
        }
    }

    /// <summary>Blocks, joined into pieces as connections are found.</summary>
    private sealed class UnionFind
    {
        public readonly List<MySlimBlock> Blocks;
        public readonly Dictionary<MySlimBlock, int> Index;
        private readonly int[] parent;

        public UnionFind(List<MySlimBlock> blocks)
        {
            Blocks = blocks;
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

        /// <summary>Joins the blocks the game already found connected (their neighbours), where <paramref name="joins"/> allows.</summary>
        public void JoinNeighbours(Func<MySlimBlock, MySlimBlock, bool> joins = null)
        {
            for (var i = 0; i < Blocks.Count; i++)
            {
                foreach (var neighbour in Blocks[i].Neighbours)
                {
                    if (Index.TryGetValue(neighbour, out var j) && (joins == null || joins(Blocks[i], neighbour)))
                        Union(i, j);
                }
            }
        }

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
