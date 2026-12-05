using System.Collections.Generic;
using System.Linq;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Cube;
using VRageMath;

namespace ClientPlugin.Editor;

/// <summary>
/// Which blocks of a grid hold together when some of them are moved, by the game's rule: blocks are connected through
/// mount points on the faces they share, and a loose piece without any block that can stand alone is removed.
/// </summary>
public static class GridConnectivity
{
    private static readonly Vector3I[] Directions = { Vector3I.Right, Vector3I.Left, Vector3I.Up, Vector3I.Down, Vector3I.Backward, Vector3I.Forward };

    /// <summary>
    /// How many separate pieces the grid has with the <paramref name="moving"/> blocks at the transform. Blocks that
    /// keep their places relative to each other keep the connections the game already found; only moved blocks
    /// against blocks that stay are checked. <paramref name="lost"/> counts the blocks in pieces without any block
    /// that can stand alone, which the game removes.
    /// </summary>
    public static int CountPieces(MyCubeGrid grid, HashSet<MySlimBlock> moving, MatrixI transform, out int lost)
    {
        var all = grid.GetBlocks().ToList();
        var index = new Dictionary<MySlimBlock, int>(all.Count);
        for (var i = 0; i < all.Count; i++)
            index[all[i]] = i;

        var parent = new int[all.Count];
        for (var i = 0; i < parent.Length; i++)
            parent[i] = i;

        int Find(int i)
        {
            while (parent[i] != i)
                i = parent[i] = parent[parent[i]];
            return i;
        }

        void Union(int a, int b) => parent[Find(a)] = Find(b);

        for (var i = 0; i < all.Count; i++)
        {
            var block = all[i];
            var moved = moving.Contains(block);
            foreach (var neighbour in block.Neighbours)
            {
                if (moving.Contains(neighbour) == moved && index.TryGetValue(neighbour, out var j))
                    Union(i, j);
            }
        }

        foreach (var block in moving)
        {
            if (!index.TryGetValue(block, out var self))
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
                    if (other == null || moving.Contains(other) || Find(index[other]) == Find(self))
                        continue;

                    var otherMountPoints = other.BlockDefinition.GetBuildProgressModelMountPoints(other.BuildLevelRatio);
                    if (MyCubeGrid.CheckMountPointsForSide(definition, mountPoints, ref orientation, ref position, ref normal,
                            other.BlockDefinition, otherMountPoints, ref other.Orientation, ref other.Position))
                        Union(self, index[other]);
                }
            }
        }

        var pieces = 0;
        var standAlone = new HashSet<int>();
        for (var i = 0; i < all.Count; i++)
        {
            var root = Find(i);
            if (root == i)
                pieces++;
            if (all[i].BlockDefinition.IsStandAlone)
                standAlone.Add(root);
        }

        lost = 0;
        for (var i = 0; i < all.Count; i++)
        {
            if (!standAlone.Contains(Find(i)))
                lost++;
        }

        return pieces;
    }
}
