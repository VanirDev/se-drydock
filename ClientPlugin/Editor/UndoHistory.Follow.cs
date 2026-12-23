using System.Collections.Generic;
using System.Linq;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Cube;
using VRageMath;

namespace ClientPlugin.Editor;

/// <summary>
/// Steps name blocks by their cells. When a player moves blocks, the steps of the other players go along: what they
/// placed, painted or moved before is then found at the new cells, and undoing it leaves the move alone. So do blocks
/// they removed, which come back where the blocks around them went. The moving player's own steps stay as they are,
/// their move is undone before those.
/// </summary>
public static partial class UndoHistory
{
    /// <summary>
    /// Where blocks were that another player moved, by min cell, at the point in a player's history that is looked at.
    /// That goes from now back through what can be undone, or on through what can be redone; each step takes out the
    /// blocks it made, and puts the ones it moved or removed where they were before it.
    /// </summary>
    internal sealed class Trail
    {
        private readonly MyCubeGrid grid;
        private readonly Dictionary<Vector3I, (BoundingBoxI Box, MatrixI Transform)> blocks = new Dictionary<Vector3I, (BoundingBoxI, MatrixI)>();

        // Every cell of the blocks, made when asked for
        private Dictionary<Vector3I, MatrixI> cells;

        // The moved blocks as they are on the grid now
        private readonly HashSet<MySlimBlock> movers;

        private readonly Dictionary<Vector3I, MatrixI> absent;
        private readonly List<MovedBlock> along;

        /// <param name="move">The move's record, null on a guest.</param>
        /// <param name="absent">Blocks of a move that is undone or redone which aren't there now, null for a new move.</param>
        /// <param name="along">Gets the blocks that aren't there and go along with a new move.</param>
        public Trail(MyCubeGrid grid, List<(BoundingBoxI Box, MatrixI Transform)> moved, MoveRecord move, List<(BoundingBoxI Box, MatrixI Transform)> absent, List<MovedBlock> along)
        {
            this.grid = grid;
            Move = move;
            IsNew = absent == null;
            this.along = along;
            this.absent = new Dictionary<Vector3I, MatrixI>();
            absent?.ForEach(item => this.absent[item.Box.Min] = item.Transform);
            moved.ForEach(item => Add(item.Box, item.Transform));
            if (absent == null)
                movers = new HashSet<MySlimBlock>(moved.Select(item => grid.GetCubeBlock(CellTransform.Apply(item.Transform, item.Box).Min)));
        }

        public MoveRecord Move { get; }

        /// <summary>The move is made for the first time, not undone or redone.</summary>
        public bool IsNew { get; }

        public bool IsEmpty => blocks.Count == 0 && absent.Count == 0;

        public bool IsOn(long gridId) => !IsEmpty && (gridId == grid.EntityId || FindGrid(gridId) == grid);

        public void Add(BoundingBoxI box, MatrixI transform)
        {
            blocks[box.Min] = (box, transform);
            cells = null;
        }

        public void Clear()
        {
            blocks.Clear();
            absent.Clear();
            cells = null;
        }

        /// <summary>How the block at the cell moved, if it is one that moved. Takes it out.</summary>
        public bool TryTake(Vector3I min, out MatrixI transform)
        {
            var found = blocks.TryGetValue(min, out var block);
            transform = block.Transform;
            if (!found)
                return false;

            blocks.Remove(min);
            cells = null;
            return true;
        }

        /// <summary>The cell the block at the cell went to, the same cell if it isn't one that moved.</summary>
        public Vector3I Place(Vector3I min) => blocks.TryGetValue(min, out var block) ? CellTransform.Apply(block.Transform, block.Box).Min : min;

        /// <summary>How a block that isn't there now goes along: as when the move was made, if that is undone or redone.</summary>
        public bool TryFindAbsent(Vector3I min, out MatrixI transform) => absent.TryGetValue(min, out transform);

        /// <summary>
        /// How blocks that aren't there go along with a new move: as the blocks touching them moved, or as the whole grid
        /// if none do. Null unless all of those moved the same way.
        /// </summary>
        public MatrixI? Around(List<BoundingBoxI> boxes)
        {
            if (boxes.Count == 0 || blocks.Count == 0 || movers == null)
                return null;

            cells ??= blocks.Values.SelectMany(block => CellBox.Cells(block.Box).Select(cell => (Cell: cell, block.Transform)))
                .GroupBy(item => item.Cell).ToDictionary(group => group.Key, group => group.First().Transform);
            var inside = new HashSet<Vector3I>(boxes.SelectMany(CellBox.Cells));
            MatrixI? result = null;
            foreach (var cell in inside.SelectMany(cell => Base6Directions.IntDirections.Select(direction => cell + direction)).Where(cell => !inside.Contains(cell)))
            {
                if (!cells.TryGetValue(cell, out var transform))
                {
                    if (grid.GetCubeBlock(cell) is { } block && !movers.Contains(block))
                        return null;
                    continue;
                }

                if (result is { } other && !CellTransform.Equals(other, transform))
                    return null;
                result = transform;
            }

            if (result != null || movers.Count < grid.BlocksCount)
                return result;

            var first = blocks.Values.First().Transform;
            return blocks.Values.All(block => CellTransform.Equals(block.Transform, first)) ? first : null;
        }

        /// <summary>A block that isn't there goes along with the new move (<see cref="Around"/>), which has it from now on.</summary>
        public void TakeAlong(BoundingBoxI box, MatrixI transform, string subtype)
        {
            Add(box, transform);
            along?.Add(new MovedBlock { Before = box, Transform = transform, Subtype = subtype, IsAbsent = true });
        }
    }

    /// <summary>
    /// A player moved blocks from the boxes given: everyone else's steps go along. Returns the blocks that aren't there
    /// now but would have moved too.
    /// </summary>
    /// <param name="absent">When a move is undone or redone: the blocks it moved then which aren't there now.</param>
    internal static List<MovedBlock> Follow(MyCubeGrid grid, List<(BoundingBoxI Box, MatrixI Transform)> moved, ulong author, MoveRecord move = null,
        List<(BoundingBoxI Box, MatrixI Transform)> absent = null)
    {
        var along = new List<MovedBlock>();
        foreach (var pair in Timelines)
        {
            if (pair.Key == author)
                continue;

            Follow(pair.Value.Undo, new Trail(grid, moved, move, absent, along), undone: false);
            Follow(pair.Value.Redo, new Trail(grid, moved, move, absent, along), undone: true);
        }

        return along.GroupBy(block => (block.Before.Min, block.Subtype)).Select(group => group.First()).ToList();
    }

    private static void Follow(List<Step> steps, Trail trail, bool undone)
    {
        for (var i = steps.Count - 1; i >= 0 && !trail.IsEmpty; i--)
        {
            var step = steps[i];
            var subassemblies = step.Records.OfType<SubassemblyRecord>().ToList();

            // First how things are on this side of the step, then how they are beyond it
            FollowSelection(step, trail, after: !undone);
            subassemblies.ForEach(record => record.Follow(trail, undone, here: true));
            foreach (var record in undone ? step.Records : Enumerable.Reverse(step.Records))
                record.Follow(trail, undone);
            subassemblies.ForEach(record => record.Follow(trail, undone, here: false));
            FollowSelection(step, trail, after: undone);
        }
    }

    private static void FollowSelection(Step step, Trail trail, bool after)
    {
        var selection = after ? step.SelectionAfter : step.SelectionBefore;
        if (selection == null || selection.Count == 0)
            return;

        var followed = selection.Select(entry => trail.IsOn(entry.Grid) ? (entry.Grid, trail.Place(entry.Min), entry.Subtype) : entry).ToList();
        if (after)
            step.SelectionAfter = followed;
        else
            step.SelectionBefore = followed;
    }
}
