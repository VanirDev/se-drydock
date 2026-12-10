using Sandbox.Game.Entities;
using VRageMath;

namespace ClientPlugin.Editor;

public static partial class Overlay
{
    /// <summary>
    /// Which cells of a grid a block is in, as bits over the blocks' bounds, kept until a block is added or removed:
    /// what <see cref="MyCubeGrid.CubeExists"/> tells, without a lookup per cell.
    /// </summary>
    private sealed class Occupancy
    {
        // Over this many cells in the bounds (a grid with blocks far apart), cells are looked up in the grid instead
        private const long MaxCells = 1 << 25;

        private static readonly GridCache<Occupancy> Kept = new GridCache<Occupancy>(grid => new Occupancy(grid), GridRevisions.Of);

        private readonly MyCubeGrid grid;
        private readonly Vector3I size;
        private readonly ulong[] bits;

        public Vector3I Min { get; }
        public Vector3I Max { get; }

        public static Occupancy Of(MyCubeGrid grid) => Kept.Of(grid);

        private Occupancy(MyCubeGrid grid)
        {
            this.grid = grid;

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
}
