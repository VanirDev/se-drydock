using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using ClientPlugin.Multiplayer;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Cube;
using Sandbox.Game.Multiplayer;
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
/// <para>
/// In a shared world every player has a history of their own changes, which the host keeps for all of them
/// (UndoHistory.Shared.cs). Undoing a step there leaves alone what others did to its blocks since.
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

    /// <summary>The steps a player can undo and redo, the next one last.</summary>
    private sealed class Timeline
    {
        public readonly List<Step> Undo = new List<Step>();
        public readonly List<Step> Redo = new List<Step>();
    }

    // By player. Offline there is one, for player 0; a guest has only its own.
    private static readonly Dictionary<ulong, Timeline> Timelines = new Dictionary<ulong, Timeline>();

    private static Timeline TimelineOf(ulong player)
    {
        if (!Timelines.TryGetValue(player, out var timeline))
            Timelines[player] = timeline = new Timeline();
        return timeline;
    }

    private static Timeline Own => TimelineOf(SharedWorld.IsShared ? Sync.MyId : 0);

    /// <summary>The step a player's changes go to while it is recorded.</summary>
    private sealed class Author
    {
        public Capture Capture;
        public int Held;
    }

    private static readonly Dictionary<ulong, Author> Authors = new Dictionary<ulong, Author>();

    // Of the player whose changes are being made
    private static Author Now
    {
        get
        {
            var player = Acting.Current;
            if (!Authors.TryGetValue(player, out var author))
                Authors[player] = author = new Author();
            return author;
        }
    }

    // Grids a step emptied, which the game closes a frame later: the step has their closing already
    private static readonly HashSet<MyCubeGrid> ClosingAfterStep = new HashSet<MyCubeGrid>();
    private static int suppressed;
    private static int mainThread = -1;
    private static bool recording;

    /// <summary>Set while anyone edits the world (<see cref="EditSession"/>): changes are recorded.</summary>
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
                CommitAll();
                BuilderEdits.Reset();
                MyEntities.OnEntityAdd -= OnEntityAdded;
                ClosingAfterStep.Clear();

                // A hold that wasn't released (a stroke that never ended) must not keep the next session's steps open
                Authors.Clear();
            }

            recording = value;
        }
    }

    /// <summary>The name of the step Ctrl + Z undoes, null if there is none.</summary>
    public static string NextUndo => Now.Capture?.HasChanges == true ? "the last change" : Own.Undo.LastOrDefault()?.Name;

    public static string NextRedo => Own.Redo.LastOrDefault()?.Name;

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
        TurnTo(Acting.Current);
        if (recording && !SharedWorld.IsGuest)
            Now.Capture = new Capture(name, waitFrames, committed, landed);
    }

    /// <summary>Keeps the step being recorded open however long changes take to come (a paint stroke), until <see cref="Release"/>.</summary>
    public static void Hold() => Now.Held++;

    public static void Release() => Now.Held = Math.Max(0, Now.Held - 1);

    /// <summary>Forgets the history, when the world unloads.</summary>
    public static void Clear()
    {
        Authors.Clear();
        Timelines.Clear();
        lastAuthor = 0;
        RenumberedGrids.Clear();
        ClosingAfterStep.Clear();
    }

    /// <summary>Call once per frame: closes the step being recorded once changes stop coming.</summary>
    public static void Update()
    {
        // What the block builder placed gets its symmetric copies, and what it removed takes along the rest of its
        // subassembly and the copies, in the same step
        BuilderEdits.Update();

        foreach (var pair in Authors.ToList())
        {
            if (pair.Value.Capture == null || pair.Value.Held > 0 || !pair.Value.Capture.Tick())
                continue;

            using (Acting.As(pair.Key))
                Commit();
        }

        ResumeSelection();
    }

    /// <summary>
    /// Before a player changes something: what others changed until now becomes their step, with the blocks as they left
    /// them. Steps held open, and pastes still to land, stay open.
    /// </summary>
    public static void TurnTo(ulong player)
    {
        if (!Authors.Any(pair => pair.Key != player && IsReady(pair.Value)))
            return;

        BuilderEdits.Update();
        foreach (var pair in Authors.Where(pair => pair.Key != player && IsReady(pair.Value)).ToList())
        {
            using (Acting.As(pair.Key))
                Commit();
        }
    }

    /// <summary>
    /// Before a block changes: another player's step that is held open and changed the block already ends, so that it
    /// has the block as that player left it. What that player does next goes into another step of the same name.
    /// </summary>
    internal static void EndHeldWith(MyCubeGrid grid, Vector3I min) => EndHeld(capture => capture.Touches(grid, min));

    /// <summary>The same before the grid goes away.</summary>
    private static void EndHeldWith(MyCubeGrid grid) => EndHeld(capture => capture.Changes(grid));

    private static void EndHeld(Func<Capture, bool> concerns)
    {
        if (Authors.Count < 2)
            return;

        var player = Acting.Current;
        foreach (var pair in Authors.Where(pair => pair.Key != player && pair.Value.Capture is { } capture && concerns(capture)).ToList())
        {
            var label = pair.Value.Capture.Label;
            using (Acting.As(pair.Key))
            {
                Commit();
                if (pair.Value.Held > 0)
                    pair.Value.Capture = new Capture(label, QuietFrames, null, null);
            }
        }
    }

    private static bool IsReady(Author author) => author.Held == 0 && author.Capture?.HasChanges == true;

    /// <summary>Closes every player's step. Changes to come of a step held open go to a new one.</summary>
    private static void CommitAll()
    {
        foreach (var player in Authors.Keys.ToList())
        {
            using (Acting.As(player))
                Commit();
        }
    }

    /// <summary>Closes the step being recorded, so what comes next is a step of its own. A step without changes is dropped.</summary>
    public static void Commit()
    {
        // A flagged grid that got a block back (or closed unseen) won't close for that step any more
        ClosingAfterStep.RemoveWhere(grid => grid.Closed || grid.HasStandAloneBlocks());

        var current = Now.Capture;
        if (current == null)
            return;

        // The step is still open here, so what the callback adds belongs to it
        var landed = current.TakeLanded();
        if (landed != null && current.HasChanges)
            landed(Live(current.AddedSoFar()));

        Now.Capture = null;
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
        if (step.Records.Count > 0)
            step.Id = ++lastId;

        // A step pushed as it happens has the selection from before it; what its operation selects next can join it
        // (OperationSelection)
        step.SelectionBefore ??= CurrentSelection();
        step.SelectionAfter ??= CurrentSelection();
        Append(TimelineOf(Acting.Current), step);
        if (step.ChangesGrids && SharedWorld.IsHost)
            SendAdded(step);
    }

    private static void Append(Timeline timeline, Step step)
    {
        timeline.Undo.Add(step);
        while (timeline.Undo.Count > MaxStepsWithSelections || timeline.Undo.Count(kept => kept.ChangesGrids) > MaxSteps)
            timeline.Undo.RemoveAt(0);

        // The host doesn't know what a guest selects
        if (SharedWorld.IsGuest && !step.ChangesGrids)
            SendRedoCleared(timeline.Redo.Where(undone => undone.ChangesGrids).Select(undone => undone.Id).ToList());
        timeline.Redo.Clear();
    }

    /// <summary>
    /// Undoes this player's last step, or redoes the last undone one, and puts back the selection from before or after
    /// it. <paramref name="done"/> gets whether it worked and what to say about it: at once, or for a guest when the
    /// host has done it.
    /// </summary>
    public static void Apply(bool undo, Action<bool, string> done)
    {
        Commit();
        var step = (undo ? Own.Undo : Own.Redo).LastOrDefault();
        if (step == null)
        {
            done(false, NothingTo(undo));
            return;
        }

        if (!step.ChangesGrids)
        {
            Shift(Own, step, undo);
            using (Suppress())
                RestoreSelection(step, undo);
            done(true, (undo ? "Undo: " : "Redo: ") + step.Name);
            return;
        }

        Edits.Do(new UndoEdit(undo), result => done(result.Ok, result.Message));
    }

    private static string NothingTo(bool undo) => undo ? "Nothing to undo" : "Nothing to redo";

    /// <summary>
    /// Undoes or redoes the last change to the grids of the player whose edits are being made. That can be one the
    /// player hadn't heard of yet, when a guest asks for it right after making it.
    /// </summary>
    internal static bool Apply(bool undo, out string message)
    {
        Commit();
        TurnTo(Acting.Current);
        var timeline = TimelineOf(Acting.Current);
        var step = (undo ? timeline.Undo : timeline.Redo).FindLast(other => other.ChangesGrids);
        if (step == null)
        {
            message = NothingTo(undo);
            return false;
        }

        return Apply(timeline, step, undo, out message);
    }

    private static bool Apply(Timeline timeline, Step step, bool undo, out string message)
    {
        using (Suppress())
        {
            var records = undo ? Enumerable.Reverse(step.Records).ToList() : step.Records;
            var problem = SharedWorld.IsShared ? null : records.Select(record => record.Check(undo)).FirstOrDefault(text => text != null);
            if (problem != null)
            {
                // The grids no longer are as the history says, applying any of it could make a mess
                Clear();
                message = $"Can't {(undo ? "undo" : "redo")} \"{step.Name}\": {problem}. The history was cleared.";
                return false;
            }

            var outcome = new Outcome();
            if (SharedWorld.IsShared)
                ApplyAmongOthers(step, undo, outcome);
            else
                records.ForEach(record => Apply(record, step, undo, outcome));

            // A step of which nothing was left is dropped: its undo has nothing to redo
            var kept = step.Records.Count > 0;
            Shift(timeline, step, undo, kept);
            SendApplied(step, undo, kept);
            if (!kept)
            {
                foreach (var record in records.OfType<MoveRecord>())
                {
                    if (FindGrid(record.GridId) is { } grid)
                        Follow(undo ? timeline.Undo : timeline.Redo, record.Stuck(grid, undo), undone: !undo);
                }

                message = $"Can't {(undo ? "undo" : "redo")} \"{step.Name}\": "
                    + (outcome.Failed > 0 ? "something is in the way" : "another player has changed it since");
                return false;
            }

            // The selection as it was, or else what the step brought back or moved. A guest's selection is their own.
            if (Acting.IsLocal && !RestoreSelection(step, undo) && outcome.Affected.Count > 0)
                RestoreSelection(outcome.Affected);

            message = (undo ? "Undo: " : "Redo: ") + step.Name
                + (SharedWorld.IsShared && outcome.Left > 0 ? $", without {Counts.Blocks(outcome.Left)} changed by others" : "")
                + (outcome.Failed > 0 ? $" ({Counts.Blocks(outcome.Failed)} could not be restored)" : "");
            return true;
        }
    }

    /// <summary>Applies the record, and returns what it did (<see cref="Record.Apply"/>).</summary>
    private static Record Apply(Record record, Step step, bool undo, Outcome outcome)
    {
        try
        {
            return record.Apply(undo, outcome);
        }
        catch (Exception e)
        {
            MyLog.Default.WriteLine($"{Plugin.Name}: {(undo ? "undo" : "redo")} of {step.Name} failed: {e}");
            outcome.Failed++;
            return null;
        }
    }

    /// <summary>
    /// The step goes to the steps that can be redone, or back to those that can be undone, or away. Selection steps a
    /// guest made while the host undid it go along.
    /// </summary>
    private static void Shift(Timeline timeline, Step step, bool undone, bool kept = true)
    {
        var from = undone ? timeline.Undo : timeline.Redo;
        var to = undone ? timeline.Redo : timeline.Undo;
        var index = from.IndexOf(step);
        for (var i = from.Count - 1; i > index; i--)
            to.Add(from[i]);
        if (kept)
            to.Add(step);
        from.RemoveRange(index, from.Count - index);
    }

    /// <summary>
    /// A change the editor made itself outside the grids' blocks (a mirror plane), as a step of its own.
    /// <paramref name="undo"/> and <paramref name="redo"/> return false when another player changed it since.
    /// </summary>
    public static void RecordChange(MyCubeGrid grid, string name, Func<MyCubeGrid, bool> undo, Func<MyCubeGrid, bool> redo)
    {
        if (!IsRecording)
            return;

        Commit();
        TurnTo(Acting.Current);
        Push(new Step(name, new List<Record> { new DelegateRecord(grid, undo, redo) }));
    }

    /// <summary>Moves blocks within their grid (<see cref="BlockMover"/>), each by its own transform, as a step of its own.</summary>
    public static void MoveBlocks(MyCubeGrid grid, List<(MySlimBlock Block, MatrixI Transform)> moves, string name)
    {
        Commit();
        TurnTo(Acting.Current);
        var before = moves.Select(move => (Box: CellBox.Of(move.Block), move.Transform)).ToList();
        var selectionBefore = CurrentSelection();
        using (Suppress())
            GridWrites.Move(grid, moves);

        var moved = moves.Select((move, i) => new MovedBlock { Before = before[i].Box, Transform = move.Transform, Subtype = move.Block.BlockDefinition.Id.SubtypeName }).ToList();
        var record = new MoveRecord(grid.EntityId, moved);
        moved.AddRange(Follow(grid, before, Acting.Current, record));
        if (recording)
            Push(new Step(name, new List<Record> { record }) { SelectionBefore = selectionBefore });
    }

    #region Recording, called by the grid hooks

    private static Capture Current => Now.Capture ??= new Capture(null, QuietFrames, null, null);

    // A guest's grids follow the host's, which records the changes
    private static bool Watched(MyCubeGrid grid) =>
        IsRecording && !SharedWorld.IsGuest && grid != null && !grid.IsPreview && grid.InScene && !grid.MarkedForClose;

    // Set by the hook on MyCubeGrid.RemoveBlockByCubeBuilder, which drops the block's inventory into space
    [ThreadStatic]
    private static bool removingByBuilder;

    internal static bool RemovingByBuilder
    {
        set => removingByBuilder = value;
    }

    internal static void OnRemoving(MyCubeGrid grid, MySlimBlock block)
    {
        if (!Watched(grid))
            return;

        GridSync.Touched(grid);
        EndHeldWith(grid, block.Min);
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

        GridSync.Touched(grid);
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
        if (!changesSkin && !changesColor)
            return;

        EndHeldWith(grid, block.Min);
        Current.Painting(grid, block);
    }

    private static void OnEntityAdded(MyEntity entity)
    {
        if (entity is not MyCubeGrid grid || !IsRecording || SharedWorld.IsGuest || grid.IsPreview)
            return;

        using (Acting.As(AuthorOfNew(grid)))
            Current.GridAdded(grid);
    }

    internal static void OnGridClosing(MyCubeGrid grid)
    {
        if (ClosingAfterStep.Remove(grid))
            return;

        if (!Watched(grid))
            return;

        using (Acting.As(AuthorOfChanged(grid)))
            Current.GridClosing(grid);
    }

    #endregion
}
