using System;
using System.Collections.Generic;
using System.Linq;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Cube;
using VRage.Game;
using VRage.Utils;
using VRageMath;

namespace ClientPlugin.Editor;

public static partial class UndoHistory
{
    /// <summary>What happened to one grid during the step being recorded.</summary>
    private sealed class GridLog
    {
        public MyCubeGrid Grid;

        /// <summary>Each touched position (block min) as it was before the step: the block, or null when empty.</summary>
        public readonly Dictionary<Vector3I, SavedBlock> Start = new Dictionary<Vector3I, SavedBlock>();

        /// <summary>The colour and skin painted blocks had before the step.</summary>
        public readonly Dictionary<Vector3I, (Vector3 Color, MyStringHash Skin)> Painted = new Dictionary<Vector3I, (Vector3, MyStringHash)>();

        /// <summary>The grid as it was when it closed, if it did.</summary>
        public MyObjectBuilder_CubeGrid Closed;
    }

    /// <summary>
    /// The step being recorded: what happened to each grid since it began. It ends after a few quiet frames
    /// (<see cref="Tick"/>), and becomes a <see cref="Step"/> in <see cref="Finish"/>.
    /// </summary>
    private sealed class Capture
    {
        private readonly Dictionary<long, GridLog> grids = new Dictionary<long, GridLog>();
        private readonly Dictionary<long, MyCubeGrid> created = new Dictionary<long, MyCubeGrid>();
        private readonly List<long> order = new List<long>();

        // Each grid's subassemblies as they were before the step, the first time the step changes them
        private readonly Dictionary<MyCubeGrid, string> subassembliesBefore = new Dictionary<MyCubeGrid, string>();
        private int waitFrames;
        private int quietFrames;

        /// <param name="label">The step's name, null to describe what it did.</param>
        /// <param name="waitFrames">How long to wait for the first change.</param>
        /// <param name="committed">Gets the blocks the step added once it is done.</param>
        public Capture(string label, int waitFrames, Action<List<MySlimBlock>> committed, Action<List<MySlimBlock>> landed)
        {
            Label = label;
            this.waitFrames = waitFrames;
            Committed = committed;
            this.landed = landed;
            SelectionBefore = CurrentSelection();
        }

        /// <summary>The step's name with its placeholders, null to describe what it did.</summary>
        public string Label { get; }

        /// <summary>The selection when the step started.</summary>
        public List<(long Grid, Vector3I Min, string Subtype)> SelectionBefore { get; }

        /// <summary>The selection the step's operation made, null if it made none.</summary>
        public List<(long Grid, Vector3I Min, string Subtype)> SelectionAfter { get; set; }

        private Action<List<MySlimBlock>> landed;

        public Action<List<MySlimBlock>> Committed { get; }

        /// <summary>The callback for when the changes have come, once.</summary>
        public Action<List<MySlimBlock>> TakeLanded()
        {
            var result = landed;
            landed = null;
            return result;
        }

        /// <summary>The blocks the step has added so far (grid, min, subtype).</summary>
        public List<(long Grid, Vector3I Min, string Subtype)> AddedSoFar()
        {
            var result = new List<(long, Vector3I, string)>();
            foreach (var id in order)
            {
                if (created.TryGetValue(id, out var newGrid))
                {
                    if (!newGrid.MarkedForClose)
                        result.AddRange(newGrid.GetBlocks().Select(block => (id, block.Min, block.BlockDefinition.Id.SubtypeName)));
                    continue;
                }

                var log = grids[id];
                foreach (var min in log.Start.Keys)
                {
                    var now = log.Grid.GetCubeBlock(min);
                    if (now != null && now.Min == min)
                        result.Add((id, min, now.BlockDefinition.Id.SubtypeName));
                }
            }

            return result;
        }

        public bool HasChanges => order.Count > 0;

        /// <summary>A step that waits for a paste to land.</summary>
        public bool IsAwaiting => !HasChanges && waitFrames > QuietFrames;

        /// <summary>The step changed the grid.</summary>
        public bool Changes(MyCubeGrid grid) => grids.ContainsKey(grid.EntityId) || created.ContainsKey(grid.EntityId);

        /// <summary>The step changed what was at the position.</summary>
        public bool Touches(MyCubeGrid grid, Vector3I min) =>
            grids.TryGetValue(grid.EntityId, out var log) && (log.Painted.ContainsKey(min) || log.Start.ContainsKey(min)) || created.ContainsKey(grid.EntityId);

        /// <summary>Counts a frame; true once the step is over (no change for a while).</summary>
        public bool Tick() => ++quietFrames > waitFrames;

        private void Changed()
        {
            quietFrames = 0;
            waitFrames = QuietFrames;
        }

        private GridLog Log(MyCubeGrid grid)
        {
            Changed();
            if (!grids.TryGetValue(grid.EntityId, out var log))
            {
                grids[grid.EntityId] = log = new GridLog { Grid = grid };
                order.Add(grid.EntityId);
            }

            return log;
        }

        public void Removing(MyCubeGrid grid, MySlimBlock block, bool byBuilder)
        {
            if (created.ContainsKey(grid.EntityId))
                return;

            var log = Log(grid);
            if (log.Start.ContainsKey(block.Min))
                return;

            var saved = SavedBlock.Of(grid, block, emptied: byBuilder);
            if (log.Painted.TryGetValue(block.Min, out var original))
            {
                saved.Builder.ColorMaskHSV = original.Color;
                saved.Builder.SkinSubtypeId = original.Skin.String;
            }

            log.Start[block.Min] = saved;
        }

        public void Added(MyCubeGrid grid, MySlimBlock block)
        {
            if (created.ContainsKey(grid.EntityId))
                return;

            var log = Log(grid);
            if (!log.Start.ContainsKey(block.Min))
                log.Start[block.Min] = null;
        }

        public void Painting(MyCubeGrid grid, MySlimBlock block)
        {
            if (created.ContainsKey(grid.EntityId))
                return;

            var log = Log(grid);
            if (!log.Painted.ContainsKey(block.Min) && !log.Start.ContainsKey(block.Min))
                log.Painted[block.Min] = (block.ColorMaskHSV, block.SkinSubtypeId);
        }

        public void SubassembliesChanging(MyCubeGrid grid)
        {
            if (created.ContainsKey(grid.EntityId) || subassembliesBefore.ContainsKey(grid))
                return;

            Log(grid);
            subassembliesBefore[grid] = Subassemblies.Snapshot(grid);
        }

        public void GridAdded(MyCubeGrid grid)
        {
            Changed();
            created[grid.EntityId] = grid;
            if (!order.Contains(grid.EntityId))
                order.Add(grid.EntityId);
        }

        public void GridClosing(MyCubeGrid grid)
        {
            if (created.ContainsKey(grid.EntityId))
                return;

            Log(grid).Closed = (MyObjectBuilder_CubeGrid)grid.GetObjectBuilder(copy: true);
        }

        /// <summary>The step, and the blocks it added (grid, min, subtype).</summary>
        public Step Finish(out List<(long Grid, Vector3I Min, string Subtype)> added)
        {
            added = new List<(long, Vector3I, string)>();
            var records = new List<Record>();
            int placed = 0, removed = 0, painted = 0, gridsAdded = 0, gridsRemoved = 0;

            foreach (var id in order)
            {
                if (created.TryGetValue(id, out var newGrid))
                {
                    if (newGrid.MarkedForClose || newGrid.Closed || newGrid.BlocksCount == 0)
                        continue;

                    var builder = (MyObjectBuilder_CubeGrid)newGrid.GetObjectBuilder(copy: true);
                    records.Add(new GridRecord(builder, appeared: true));
                    added.AddRange(newGrid.GetBlocks().Select(block => (id, block.Min, block.BlockDefinition.Id.SubtypeName)));
                    placed += newGrid.BlocksCount;
                    gridsAdded++;
                    continue;
                }

                var log = grids[id];
                if (log.Closed == null && !log.Grid.Closed && !log.Grid.HasStandAloneBlocks())
                {
                    // The step took the grid's last stand-alone block: the game closes the grid after this frame, as
                    // part of this step
                    log.Closed = (MyObjectBuilder_CubeGrid)log.Grid.GetObjectBuilder(copy: true);
                    ClosingAfterStep.Add(log.Grid);
                }

                if (log.Closed != null)
                {
                    // A grid that had no blocks before the step has nothing to bring back
                    var start = StartOf(log);
                    if (start.CubeBlocks.Count == 0)
                        continue;

                    if (subassembliesBefore.TryGetValue(log.Grid, out var subassemblies))
                        GridStorage.Write(start, Subassemblies.Key, subassemblies);

                    records.Add(new GridRecord(start, appeared: false));
                    gridsRemoved++;
                    removed += start.CubeBlocks.Count;
                    continue;
                }

                var record = BlockChanges(id, log);
                if (record == null)
                    continue;

                records.Add(record);
                added.AddRange(record.After.Select(saved => (id, (Vector3I)saved.Builder.Min, saved.Builder.SubtypeName)));
                placed += record.After.Count;
                removed += record.Before.Count;
                painted += record.Paints.Count;
            }

            // Subassemblies of grids that are there before and after, after their blocks (undone first)
            foreach (var pair in subassembliesBefore)
            {
                var grid = pair.Key;
                if (grid.MarkedForClose || grid.Closed || grids[grid.EntityId].Closed != null)
                    continue;

                var after = Subassemblies.Snapshot(grid);
                if (after != pair.Value)
                    records.Add(new SubassemblyRecord(grid.EntityId, pair.Value, after));
            }

            var name = Label?.Replace("{n}", Counts.Blocks(placed)).Replace("{p}", Counts.Blocks(painted)) ?? Describe(placed, removed, painted, gridsAdded, gridsRemoved);
            return new Step(name, records);
        }

        /// <summary>The net change of a grid that was there before and after the step, null if nothing changed.</summary>
        private static BlockRecord BlockChanges(long id, GridLog log)
        {
            var grid = log.Grid;
            var record = new BlockRecord(id);
            foreach (var pair in log.Start)
            {
                if (pair.Value != null)
                    record.Before.Add(pair.Value);

                var now = grid.GetCubeBlock(pair.Key);
                if (now != null && now.Min == pair.Key)
                    record.After.Add(SavedBlock.Of(grid, now));
            }

            foreach (var pair in log.Painted)
            {
                var now = grid.GetCubeBlock(pair.Key);
                if (now == null || now.Min != pair.Key)
                    continue;

                var recolored = !Painter.SameColor(now.ColorMaskHSV, pair.Value.Color);
                var reskinned = now.SkinSubtypeId != pair.Value.Skin;
                if (!recolored && !reskinned)
                    continue;

                record.Paints.Add(new Paint
                {
                    Min = pair.Key,
                    OldColor = recolored ? pair.Value.Color : null,
                    NewColor = recolored ? now.ColorMaskHSV : null,
                    OldSkin = reskinned ? pair.Value.Skin : null,
                    NewSkin = reskinned ? now.SkinSubtypeId : null,
                });
            }

            return record.Before.Count == 0 && record.After.Count == 0 && record.Paints.Count == 0 ? null : record;
        }

        /// <summary>The grid as it was before the step, from how it was when it closed and the blocks touched before.</summary>
        private static MyObjectBuilder_CubeGrid StartOf(GridLog log)
        {
            var builder = log.Closed;
            var blocks = builder.CubeBlocks.ToDictionary(block => (Vector3I)block.Min);
            foreach (var pair in log.Start)
            {
                if (pair.Value == null)
                    blocks.Remove(pair.Key);
                else
                    blocks[pair.Key] = pair.Value.Builder;
            }

            foreach (var pair in log.Painted)
            {
                if (blocks.TryGetValue(pair.Key, out var block))
                {
                    block.ColorMaskHSV = pair.Value.Color;
                    block.SkinSubtypeId = pair.Value.Skin.String;
                }
            }

            // Blocks taken out before the grid closed were taken out of its terminal groups too
            foreach (var pair in log.Start.Where(pair => pair.Value?.Groups != null))
            {
                foreach (var name in pair.Value.Groups)
                {
                    var group = builder.BlockGroups.Find(existing => existing.Name == name);
                    if (group == null)
                        builder.BlockGroups.Add(group = new MyObjectBuilder_BlockGroup { Name = name });
                    group.Blocks.Add(pair.Key);
                }
            }

            builder.CubeBlocks = blocks.Values.ToList();
            return builder;
        }

        private static string Describe(int placed, int removed, int painted, int gridsAdded, int gridsRemoved)
        {
            var parts = new List<string>();
            if (gridsAdded > 0 && removed == 0)
                parts.Add(gridsAdded == 1 ? $"New grid, {Counts.Blocks(placed)}" : $"{gridsAdded} new grids, {Counts.Blocks(placed)}");
            else if (placed > 0 && removed > 0)
                parts.Add($"Replace {Counts.Blocks(Math.Max(placed, removed))}");
            else if (placed > 0)
                parts.Add($"Place {Counts.Blocks(placed)}");
            else if (removed > 0)
                parts.Add(gridsRemoved > 0 ? $"Remove {Counts.Blocks(removed)} and the grid" : $"Remove {Counts.Blocks(removed)}");

            if (painted > 0)
                parts.Add($"Paint {Counts.Blocks(painted)}");

            return parts.Count > 0 ? string.Join(", ", parts) : "Change";
        }
    }
}
