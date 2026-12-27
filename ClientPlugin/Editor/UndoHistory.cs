using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Cube;
using VRage.Game.Entity;
using VRage.Utils;
using VRageMath;

namespace ClientPlugin.Editor;

/// <summary>
/// Undo and redo of everything done to grids while the editor is open. Instead of each tool recording what it does,
/// the grid's own primitives report every block added, removed or painted and every grid that appears or goes away
/// (<see cref="Patches.UndoHooksPatch"/>), so the game's block builder, its paste, deleting, painting and the
/// editor's tools are all covered alike. Changes that follow each other within a few frames form one step
/// (<see cref="Capture"/>), which keeps the before and after of the blocks it touched (the records in
/// UndoHistory.Records.cs). Moves are recorded as moves, so undoing them keeps the very same blocks.
/// <para>
/// Every step also keeps the selection from before and after it, and selection changes are steps too
/// (UndoHistory.Selection.cs).
/// </para>
/// <para>
/// The history outlives the editor: it is kept until the world unloads. A step is only applied when the grids are
/// still as it left them, including the cells it fills being free; otherwise the history is cleared.
/// </para>
/// </summary>
public static partial class UndoHistory
{
    /// <summary>Changes this many frames apart still belong to the same step.</summary>
    private const int QuietFrames = 12;

    // Steps that change blocks, kept back to this many; selection steps don't count against it, but all steps
    // together stay within the hard limit
    private const int MaxSteps = 200;
    private const int MaxStepsWithSelections = 1000;

    private static readonly List<Step> UndoSteps = new List<Step>();
    private static readonly List<Step> RedoSteps = new List<Step>();

    private static Capture capture;

    // Grids a step emptied, which the game closes a frame later: the step has their closing already
    private static readonly HashSet<MyCubeGrid> ClosingAfterStep = new HashSet<MyCubeGrid>();
    private static int suppressed;
    private static int held;
    private static int mainThread = -1;
    private static bool recording;

    /// <summary>Set while the editor is open: changes are recorded.</summary>
    public static bool Recording
    {
        get => recording;
        set
        {
            if (value == recording)
                return;

            if (value)
            {
                mainThread = Thread.CurrentThread.ManagedThreadId;
                MyEntities.OnEntityAdd += OnEntityAdded;
            }
            else
            {
                Commit();
                BuilderEdits.Reset();
                MyEntities.OnEntityAdd -= OnEntityAdded;
                ClosingAfterStep.Clear();

                // A hold that wasn't released (a stroke that never ended) must not keep the next session's steps open
                held = 0;
            }

            recording = value;
        }
    }

    /// <summary>The name of the step Ctrl + Z undoes, null if there is none.</summary>
    public static string NextUndo => capture?.HasChanges == true ? "the last change" : UndoSteps.Count > 0 ? UndoSteps[UndoSteps.Count - 1].Name : null;

    public static string NextRedo => RedoSteps.Count > 0 ? RedoSteps[RedoSteps.Count - 1].Name : null;

    /// <summary>Changes are recorded now: in the editor, on the game thread, and not while the editor changes grids itself.</summary>
    private static bool IsRecording => recording && suppressed == 0 && Thread.CurrentThread.ManagedThreadId == mainThread && !MyEntities.IsClosingAll;

    /// <summary>Changes made inside the scope are not recorded.</summary>
    public static SuppressScope Suppress()
    {
        suppressed++;
        return new SuppressScope();
    }

    public readonly struct SuppressScope : IDisposable
    {
        public void Dispose() => suppressed--;
    }

    /// <summary>
    /// Starts a step with this name for the changes that come next. "{n}" stands for the number of blocks it adds,
    /// "{p}" for the number it paints.
    /// The step waits <paramref name="waitFrames"/> for its first change (a paste lands some frames later), and is
    /// dropped if nothing comes. <paramref name="landed"/> gets the blocks it added when the changes have come,
    /// while the step is still open (what it adds joins the step); <paramref name="committed"/> gets the blocks the
    /// step added once it is done.
    /// </summary>
    public static void Label(string name, int waitFrames = QuietFrames, Action<List<MySlimBlock>> committed = null, Action<List<MySlimBlock>> landed = null)
    {
        Commit();
        if (recording)
            capture = new Capture(name, waitFrames, committed, landed);
    }

    /// <summary>Keeps the step being recorded open however long changes take to come (a paint stroke), until <see cref="Release"/>.</summary>
    public static void Hold() => held++;

    public static void Release() => held = Math.Max(0, held - 1);

    /// <summary>Forgets the history, when the world unloads.</summary>
    public static void Clear()
    {
        capture = null;
        held = 0;
        UndoSteps.Clear();
        RedoSteps.Clear();
        RenumberedGrids.Clear();
        ClosingAfterStep.Clear();
    }

    /// <summary>Call once per frame: closes the step being recorded once changes stop coming.</summary>
    public static void Update()
    {
        // What the block builder placed gets its symmetric copies, and what it removed takes along the rest of its
        // subassembly and the copies, in the same step
        BuilderEdits.Update();

        if (capture != null && held == 0 && capture.Tick())
            Commit();

        // After the step that set the mod off has closed, so the note follows that step's own message
        if (modRemoved > 0 && capture == null)
        {
            ShipCores.CoreGate.NotifyAfter?.Invoke($"The ship core removed {Counts.Blocks(modRemoved)} over its limits");
            modRemoved = 0;
        }
    }

    /// <summary>Closes the step being recorded, so what comes next is a step of its own. A step without changes is dropped.</summary>
    public static void Commit()
    {
        // A flagged grid that got a block back (or closed unseen) won't close for that step any more
        ClosingAfterStep.RemoveWhere(grid => grid.Closed || grid.HasStandAloneBlocks());

        var current = capture;
        if (current == null)
            return;

        // The step is still open here, so what the callback adds belongs to it
        var landed = current.TakeLanded();
        if (landed != null && current.HasChanges)
            landed(Live(current.AddedSoFar()));

        capture = null;
        if (!current.HasChanges)
            return;

        var step = current.Finish(out var added);
        if (step.Records.Count == 0)
            return;

        step.SelectionBefore = current.SelectionBefore;
        step.SelectionAfter = current.SelectionAfter ?? CurrentSelection();
        Push(step);

        // What the callback selects (a paste selects what it placed) ends the step
        using (OperationSelection())
            current.Committed?.Invoke(Live(added));
    }

    private static List<MySlimBlock> Live(IEnumerable<(long Grid, Vector3I Min, string Subtype)> blocks) =>
        blocks.Select(entry => FindBlock(FindGrid(entry.Grid), entry.Min, entry.Subtype)).Where(block => block != null).ToList();

    private static void Push(Step step)
    {
        // A step pushed as it happens has the selection from before it; what its operation selects next can join it
        // (OperationSelection)
        step.SelectionBefore ??= CurrentSelection();
        step.SelectionAfter ??= CurrentSelection();

        UndoSteps.Add(step);
        while (UndoSteps.Count > MaxStepsWithSelections || UndoSteps.Count(kept => kept.Records.Count > 0) > MaxSteps)
            UndoSteps.RemoveAt(0);
        RedoSteps.Clear();
    }

    /// <summary>Undoes the last step, and puts back the selection from before it.</summary>
    public static bool Undo(out string message) => Apply(UndoSteps, RedoSteps, true, out message);

    /// <summary>Redoes the last undone step, and puts back the selection from after it.</summary>
    public static bool Redo(out string message) => Apply(RedoSteps, UndoSteps, false, out message);

    private static bool Apply(List<Step> from, List<Step> to, bool undo, out string message)
    {
        var affected = new List<MySlimBlock>();
        Commit();
        if (from.Count == 0)
        {
            message = undo ? "Nothing to undo" : "Nothing to redo";
            return false;
        }

        var step = from[from.Count - 1];
        from.RemoveAt(from.Count - 1);

        using (Suppress())
        {
            var records = undo ? Enumerable.Reverse(step.Records).ToList() : step.Records;
            var problem = records.Select(record => record.Check(undo)).FirstOrDefault(text => text != null);
            if (problem != null)
            {
                // The grids no longer are as the history says, applying any of it could make a mess
                Clear();
                message = $"Can't {(undo ? "undo" : "redo")} \"{step.Name}\": {problem}. The history was cleared.";
                return false;
            }

            // Blocks the ship core mod would remove again at once are not put back, and the step stays
            var refusal = records.Select(record => record.CoreRefusal(undo)).FirstOrDefault(text => text != null);
            if (refusal != null)
            {
                from.Add(step);
                message = $"Can't {(undo ? "undo" : "redo")} \"{step.Name}\". {refusal}";
                return false;
            }

            var failed = 0;
            foreach (var record in records)
            {
                try
                {
                    failed += record.Apply(undo, affected);
                }
                catch (Exception e)
                {
                    MyLog.Default.WriteLine($"{Plugin.Name}: {(undo ? "undo" : "redo")} of {step.Name} failed: {e}");
                    failed++;
                }
            }

            // The selection as it was, or else what the step brought back or moved
            if (!RestoreSelection(step, undo) && affected.Count > 0)
                RestoreSelection(affected);

            to.Add(step);
            message = (undo ? "Undo: " : "Redo: ") + step.Name + (failed > 0 ? $" ({Counts.Blocks(failed)} could not be restored)" : "");
            return true;
        }
    }

    /// <summary>A change the editor made itself outside the grids' blocks (a mirror plane), as a step of its own.</summary>
    public static void RecordChange(MyCubeGrid grid, string name, Action<MyCubeGrid> undo, Action<MyCubeGrid> redo)
    {
        if (!IsRecording)
            return;

        Commit();
        Push(new Step(name, new List<Record> { new DelegateRecord(grid, undo, redo) }));
    }

    /// <summary>Moves blocks within their grid (<see cref="BlockMover"/>), each by its own transform, as a step of its own.</summary>
    public static void MoveBlocks(MyCubeGrid grid, List<(MySlimBlock Block, MatrixI Transform)> moves, string name)
    {
        Commit();
        var before = moves.Select(move => move.Block.Min).ToList();
        var selectionBefore = CurrentSelection();
        using (Suppress())
            BlockMover.Move(grid, moves);

        if (!recording)
            return;

        var after = moves.Select(move => move.Block.Min).ToList();
        var transforms = moves.Select(move => move.Transform).ToList();
        var subtypes = moves.Select(move => move.Block.BlockDefinition.Id.SubtypeName).ToList();
        Push(new Step(name, new List<Record> { new MoveRecord(grid.EntityId, before, after, transforms, subtypes) }) { SelectionBefore = selectionBefore });
    }

    #region Recording, called by the grid hooks

    private static Capture Current => capture ??= new Capture(null, QuietFrames, null, null);

    private static bool Watched(MyCubeGrid grid) => IsRecording && grid != null && !grid.IsPreview && grid.InScene && !grid.MarkedForClose;

    // Set by the hook on MyCubeGrid.RemoveBlockByCubeBuilder, which drops the block's inventory into space
    [ThreadStatic]
    private static bool removingByBuilder;

    internal static bool RemovingByBuilder
    {
        set => removingByBuilder = value;
    }

    // Blocks the ship core mod removed since the last frame
    private static int modRemoved;

    /// <summary>The game is running work queued with InvokeOnGameThread, which is how the ship core mod removes blocks.</summary>
    internal static int InvokeDepth;

    /// <summary>
    /// The ship core mod is removing a block the step being recorded hasn't touched: a punishment, which isn't a step
    /// of its own, since undoing it would only have the mod remove the block again. A block the step just added that
    /// the mod refuses is recorded as usual, so the step stays as the grid is.
    /// </summary>
    private static bool IsModRemoval(MyCubeGrid grid, MySlimBlock block)
    {
        var mod = ShipCores.ScfApi.Assembly;
        if (mod == null || InvokeDepth == 0 || capture?.Touched(grid, block.Min) == true)
            return false;

        return new System.Diagnostics.StackTrace(false).GetFrames()?.Any(each => each.GetMethod()?.DeclaringType?.Assembly == mod) == true;
    }

    internal static void OnRemoving(MyCubeGrid grid, MySlimBlock block)
    {
        if (!Watched(grid))
            return;

        if (IsModRemoval(grid, block))
        {
            modRemoved++;
            if (!grid.IsBlockTrasferInProgress)
            {
                using (Suppress())
                    Subassemblies.Removing(grid, block);
            }

            return;
        }

        Current.Removing(grid, block, removingByBuilder);
        BuilderEdits.OnBlockRemoving(grid, block, removingByBuilder);

        // A removed block leaves its subassembly, in this step; blocks moved to another grid take theirs along
        if (!grid.IsBlockTrasferInProgress)
            Subassemblies.Removing(grid, block);
    }

    /// <summary>The grid's subassemblies are about to change: the step being recorded notes them as they were.</summary>
    internal static void OnSubassembliesChanging(MyCubeGrid grid)
    {
        if (Watched(grid))
            Current.SubassembliesChanging(grid);
    }

    internal static void OnAdded(MyCubeGrid grid, MySlimBlock block)
    {
        if (!Watched(grid))
            return;

        Current.Added(grid, block);
        BuilderEdits.OnBlockAdded(grid, block);
        SubassemblyScope.Added(grid, block);
    }

    internal static void OnPainting(MyCubeGrid grid, MySlimBlock block, Vector3? color, MyStringHash? skin)
    {
        if (!Watched(grid))
            return;

        var changesSkin = skin.HasValue && skin.Value != block.SkinSubtypeId;
        var changesColor = color.HasValue && color.Value != block.ColorMaskHSV;
        if (changesSkin || changesColor)
            Current.Painting(grid, block);
    }

    private static void OnEntityAdded(MyEntity entity)
    {
        if (entity is MyCubeGrid grid && IsRecording && !grid.IsPreview)
            Current.GridAdded(grid);
    }

    internal static void OnGridClosing(MyCubeGrid grid)
    {
        if (ClosingAfterStep.Remove(grid))
            return;

        if (Watched(grid))
            Current.GridClosing(grid);
    }

    #endregion
}
