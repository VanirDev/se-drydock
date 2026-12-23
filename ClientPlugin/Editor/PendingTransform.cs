using System;
using System.Collections.Generic;
using System.Linq;
using ClientPlugin.Multiplayer;
using ClientPlugin.UI;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Cube;
using VRage;
using VRage.Game;
using VRage.Game.Entity;
using VRage.ModAPI;
using VRage.Utils;
using VRageMath;

namespace ClientPlugin.Editor;

/// <summary>What applying a move or copy would do, the first that applies in this order.</summary>
public enum MoveOutcome
{
    /// <summary>The blocks are where they started.</summary>
    Unchanged,

    /// <summary>Other blocks are in the cells the blocks go to.</summary>
    Blocked,

    /// <summary>Some blocks would end up hanging on nothing, and the game removes them when the editor closes.</summary>
    LosesBlocks,

    /// <summary>Parts of the grid would be disconnected from the rest, and split off when the editor closes.</summary>
    Splits,

    /// <summary>Nothing in the way, the grid stays together.</summary>
    Free,
}

/// <summary>
/// Blocks of one grid on their way somewhere else in the grid by a whole-cell transform, shown as a see-through copy
/// while nothing on the grid changes. It can pass through blocked or disconnecting positions on its way, and is
/// applied (<see cref="Apply"/>) or dropped (<see cref="Dispose"/>). A move takes the blocks there
/// (<see cref="PendingMove"/>), a copy adds copies of them there (<see cref="PendingCopy"/>).
/// <para>
/// In symmetry mode the symmetric copies of the blocks go along as further parts, each with the move mirrored
/// (<see cref="SymmetryCopy.Conjugate"/>), its own see-through copy, and its own cells to be free.
/// </para>
/// <para>
/// A copy can be repeated (<see cref="Repeats"/>, an array): repeat k is at the transform applied k times, so each
/// repeat is the one before it moved and turned the same way again. Every repeat of every part has its own
/// see-through copy and cells to be free.
/// </para>
/// </summary>
public abstract class PendingTransform : IDisposable
{
    private const float GhostTransparency = 0.25f;

    /// <summary>
    /// What moves by one transform: the leading blocks (<see cref="Copy"/> null), or a symmetric copy of them.
    /// A move's parts have the <see cref="Blocks"/> it moves; a copy's parts have the <see cref="Builders"/> of what
    /// they add, at the cells it starts on.
    /// </summary>
    protected sealed class Part
    {
        public SymmetryCopy Copy;
        public List<MySlimBlock> Blocks;
        public List<MyObjectBuilder_CubeBlock> Builders;

        /// <summary>For builders: the min of the leading block each one is a copy of.</summary>
        public List<Vector3I> Sources;

        /// <summary>The see-through copy of each repeat, the first repeat's first.</summary>
        public readonly List<MyCubeGrid> Ghosts = new List<MyCubeGrid>();

        public MatrixI TransformFor(MatrixI main) => Copy == null ? main : Copy.Conjugate(main);

        public int Count => Builders?.Count ?? Blocks.Count;

        private List<BoundingBoxI> boxes;
        private HashSet<Vector3I> starts;

        /// <summary>The cells of each block where it is when the move or copy starts.</summary>
        public List<BoundingBoxI> Boxes => boxes ??= Builders != null ? Builders.Select(BlockCells).ToList() : Blocks.Select(CellBox.Of).ToList();

        /// <summary>The blocks are still where they were.</summary>
        public bool IsInPlace(MyCubeGrid grid)
        {
            if (Blocks == null)
                return true;

            starts ??= new HashSet<Vector3I>(Sources ?? Boxes.Select(box => box.Min).ToList());
            foreach (var block in Blocks)
            {
                if (block.CubeGrid != grid || !starts.Contains(block.Min) || grid.GetCubeBlock(block.Position) != block)
                    return false;
            }

            return true;
        }
    }

    private bool disposed;

    protected PendingTransform(MyCubeGrid grid, List<MySlimBlock> blocks)
    {
        Grid = grid;
        Blocks = blocks;
        Bounds = CellBox.Of(blocks);
        Transform = CellTransform.Identity;
        repeatTransforms.Add(Transform);
        Parts.Add(new Part { Blocks = blocks });
        gridRevision = GridRevisions.Of(grid);
    }

    protected List<Part> Parts { get; } = new List<Part>();

    public MyCubeGrid Grid { get; }

    /// <summary>The leading blocks (the selection, without the symmetric copies that go along).</summary>
    public List<MySlimBlock> Blocks { get; }

    /// <summary>The blocks moved or copied, symmetric copies included.</summary>
    public int Count => Parts.Sum(part => part.Count);

    /// <summary>The symmetric copies that go along.</summary>
    public int SymmetricCount => Count - Blocks.Count;

    /// <summary>Where each symmetric part goes, in every repeat, for drawing.</summary>
    public IEnumerable<BoundingBoxI> SymmetricTargets()
    {
        foreach (var part in Parts.Skip(1))
        {
            var boxes = part.Boxes;
            if (boxes.Count == 0)
                continue;

            var box = boxes[0];
            foreach (var other in boxes.Skip(1))
                box.Include(other);
            foreach (var transform in repeatTransforms)
                yield return CellTransform.Apply(part.TransformFor(transform), box);
        }
    }

    /// <summary>Where the leading blocks go in the repeats after the first, for drawing.</summary>
    public IEnumerable<BoundingBoxI> RepeatTargets()
    {
        return repeatTransforms.Skip(1).Select(transform => CellTransform.Apply(transform, Bounds));
    }

    // Repeat k's transform is Transform applied k times, each from the one before
    private readonly List<MatrixI> repeatTransforms = new List<MatrixI>();

    /// <summary>How many copies the transform makes, each from the one before (1 for a move).</summary>
    public int Repeats => repeatTransforms.Count;

    /// <summary>The transforms of all repeats, the first first: <see cref="Transform"/> applied once, twice, ...</summary>
    protected IReadOnlyList<MatrixI> RepeatTransforms => repeatTransforms;

    private void BuildRepeatTransforms(int repeats)
    {
        repeatTransforms.Clear();
        repeatTransforms.AddRange(CopyEdit.Transforms(Transform, repeats));
    }

    /// <summary>Makes <paramref name="repeats"/> copies, with their see-through copies.</summary>
    protected void SetRepeats(int repeats)
    {
        repeats = Math.Max(1, repeats);
        if (repeats == Repeats)
            return;

        BuildRepeatTransforms(repeats);
        SyncGhosts();
        Check();
    }

    protected static BoundingBoxI BlockCells(MyObjectBuilder_CubeBlock builder)
    {
        Vector3I min = builder.Min;
        var definition = Sandbox.Definitions.MyDefinitionManager.Static.GetCubeBlockDefinition(builder.GetId());
        MySlimBlock.ComputeMax(definition, builder.BlockOrientation, ref min, out var max);
        return new BoundingBoxI(min, max);
    }

    /// <summary>The cells the blocks cover now.</summary>
    public BoundingBoxI Bounds { get; }

    public MatrixI Transform { get; private set; }

    public BoundingBoxI TargetBounds => CellTransform.Apply(Transform, Bounds);

    /// <summary>What applying now would do.</summary>
    public MoveOutcome Outcome { get; private set; } = MoveOutcome.Unchanged;

    /// <summary>Blocks in the way of the blocks where they would go.</summary>
    public List<MySlimBlock> Obstructions { get; } = new List<MySlimBlock>();

    /// <summary>Grids don't split while the editor is open, so only blocks in the way stop it.</summary>
    public bool CanApply => Outcome is not (MoveOutcome.Blocked or MoveOutcome.Unchanged);

    /// <summary>The message when it is dropped.</summary>
    public abstract string CancelledMessage { get; }

    /// <summary>What applying it now would do, in a few words.</summary>
    public string Status => Outcome switch
    {
        MoveOutcome.Blocked when Obstructions.Count == 0 => Repeats > 1 ? "The copies overlap" : "Overlaps its symmetric copy",
        MoveOutcome.Blocked => $"{Counts.Blocks(Obstructions.Count)} in the way",
        MoveOutcome.LosesBlocks => $"{Counts.Blocks(LostBlocks)} would be lost",
        MoveOutcome.Splits => Counts.DisconnectedSections(Disconnected),
        MoveOutcome.Free => "Free",
        _ => UnchangedStatus,
    };

    protected abstract string UnchangedStatus { get; }

    /// <summary>For the message after applying it now: what happens when the editor closes, or null if nothing does.</summary>
    protected string ClosingNote => Outcome switch
    {
        MoveOutcome.Splits => $"{Counts.DisconnectedSections(Disconnected)} {Counts.Verb(Disconnected, "splits", "split")} off when the editor closes",
        MoveOutcome.LosesBlocks => $"{Counts.Blocks(LostBlocks)} {Counts.Verb(LostBlocks, "is", "are")} removed when the editor closes",
        _ => null,
    };

    /// <summary>The colour that stands for the outcome: fine, to be confirmed, or not possible.</summary>
    public Color Color => Outcome switch
    {
        MoveOutcome.Blocked => Theme.Bad,
        MoveOutcome.Splits or MoveOutcome.LosesBlocks => Theme.Warning,
        MoveOutcome.Free => Theme.Good,
        _ => Theme.Text,
    };

    /// <summary>Cells two parts (the blocks and a symmetric copy) would both take.</summary>
    protected int Overlaps { get; private set; }

    /// <summary>The sections that would be disconnected from the rest of the grid if it were applied now (for <see cref="MoveOutcome.Splits"/>).</summary>
    protected int Disconnected { get; set; }

    /// <summary>The blocks that would hang on nothing if it were applied now (for <see cref="MoveOutcome.LosesBlocks"/>).</summary>
    protected int LostBlocks { get; set; }

    public bool IsAlive => !disposed && !Grid.MarkedForClose && !Grid.Closed &&
                           Parts.All(part => part.IsInPlace(Grid));

    /// <summary>What it would do, for the other players to see. Null while the blocks are where they started.</summary>
    public PendingShape Shape() => Outcome == MoveOutcome.Unchanged ? null : new PendingShape
    {
        Grid = Grid.EntityId,
        Blocked = Outcome == MoveOutcome.Blocked,
        Parts = Parts.Select(part => new PendingShape.Part(part.Boxes, repeatTransforms.Select(part.TransformFor).ToList())).ToList(),
    };

    public void SetTransform(MatrixI transform)
    {
        if (CellTransform.Equals(transform, Transform))
            return;

        Transform = transform;
        BuildRepeatTransforms(Repeats);
        Check();
    }

    /// <summary>Works out <see cref="Outcome"/> for the current transform.</summary>
    protected void Check()
    {
        Obstructions.Clear();
        Disconnected = 0;
        LostBlocks = 0;
        if (CellTransform.IsIdentity(Transform))
        {
            Outcome = MoveOutcome.Unchanged;
            return;
        }

        // Every part's cells must be free in every repeat, and no two may take the same cell
        var targets = Parts.SelectMany(part =>
        {
            var boxes = part.Boxes;
            return repeatTransforms.SelectMany(transform => boxes.Select(box => CellTransform.Apply(part.TransformFor(transform), box)));
        }).ToList();
        Obstructions.AddRange(BlockMover.InTheWay(Grid, targets, Leaving));
        var claimed = new HashSet<Vector3I>();
        Overlaps = targets.SelectMany(CellBox.Cells).Count(cell => !claimed.Add(cell));
        Outcome = Obstructions.Count > 0 || Overlaps > 0 ? MoveOutcome.Blocked : CheckPieces();
    }

    /// <summary>The blocks that leave their cells (moved blocks), so they are not in the way.</summary>
    protected abstract ICollection<MySlimBlock> Leaving { get; }

    /// <summary>With nothing in the way: whether the grid stays together.</summary>
    protected abstract MoveOutcome CheckPieces();

    /// <summary>It was applied and the host's answer is on its way. The see-through copies stay until then.</summary>
    public bool IsApplying { get; private set; }

    /// <summary>
    /// Applies it and ends it. <paramref name="done"/> gets the blocks to select afterwards (what was moved, or the copy)
    /// and what to tell the user, or what stopped it.
    /// </summary>
    public void Apply(Action<EditResult> done)
    {
        if (disposed || IsApplying || !CanApply || !IsAlive)
        {
            done(EditResult.Failed("The blocks could not be moved"));
            return;
        }

        IsApplying = true;
        if (!Edits.TakeTime)
            Dispose();
        var note = ClosingNote;
        ApplyTo(Grid, result =>
        {
            Dispose();
            if (result.Ok && note != null)
                result.Message = $"{result.Message}. {note}";
            done(result);
        });
    }

    protected abstract void ApplyTo(MyCubeGrid grid, Action<EditResult> done);

    public virtual void Dispose()
    {
        if (disposed)
            return;

        disposed = true;
        RemoveGhosts();
    }

    #region See-through copy

    /// <summary>The world matrix the blocks' grid space has where they go, used for drawing them.</summary>
    public MatrixD TargetWorld => (MatrixD)CellTransform.ToLocalMatrix(Transform, Grid.GridSize) * Grid.WorldMatrix;

    private int gridRevision;

    /// <summary>Call once per frame: keeps the see-through copies where the parts go, and up to date with what others build.</summary>
    public void Update()
    {
        var revision = GridRevisions.Of(Grid);
        if (!IsApplying && gridRevision != revision)
        {
            gridRevision = revision;
            Check();
        }

        foreach (var part in Parts)
        {
            for (var i = 0; i < part.Ghosts.Count && i < repeatTransforms.Count; i++)
            {
                var ghost = part.Ghosts[i];
                if (ghost == null || ghost.MarkedForClose)
                    continue;

                var world = (MatrixD)CellTransform.ToLocalMatrix(part.TransformFor(repeatTransforms[i]), Grid.GridSize) * Grid.WorldMatrix;
                ghost.PositionComp.SetWorldMatrix(ref world, null, forceUpdate: true);
            }
        }
    }

    /// <summary>Adds and removes see-through copies until each part has one for each repeat.</summary>
    protected void SyncGhosts()
    {
        foreach (var part in Parts)
        {
            while (part.Ghosts.Count > Repeats)
            {
                var last = part.Ghosts[part.Ghosts.Count - 1];
                if (last != null && !last.MarkedForClose)
                    last.Close();
                part.Ghosts.RemoveAt(part.Ghosts.Count - 1);
            }

            while (part.Ghosts.Count < Repeats)
                part.Ghosts.Add(CreateGhost(part));
        }

        Update();
    }

    private MyCubeGrid CreateGhost(Part part)
    {
        try
        {
            var builder = CopyPaste.BuildPart(Grid, part.Blocks ?? Blocks);
            if (part.Builders != null)
            {
                builder.CubeBlocks = part.Builders.Select(block => (MyObjectBuilder_CubeBlock)block.Clone()).ToList();
                builder.BlockGroups?.Clear();
            }

            builder.PositionAndOrientation = new MyPositionAndOrientation(Grid.WorldMatrix);
            builder.CreatePhysics = false;
            builder.IsStatic = Grid.IsStatic;
            builder.LinearVelocity = default;
            builder.AngularVelocity = default;
            builder.DisplayName = Grid.DisplayName + " (preview)";
            MyEntities.RemapObjectBuilder(builder);

            if (MyEntities.CreateFromObjectBuilder(builder, fadeIn: false) is not MyCubeGrid created)
                return null;

            created.IsPreview = true;
            created.Save = false;
            MakeSeeThrough(created);
            MyEntities.Add(created);
            DisableRecursively(created);
            return created;
        }
        catch (Exception e)
        {
            MyLog.Default.WriteLine($"{Plugin.Name}: could not create the move preview: {e}");
            return null;
        }
    }

    private void RemoveGhosts()
    {
        foreach (var part in Parts)
        {
            foreach (var ghost in part.Ghosts)
            {
                if (ghost != null && !ghost.MarkedForClose)
                    ghost.Close();
            }

            part.Ghosts.Clear();
        }
    }

    private static void MakeSeeThrough(MyCubeGrid grid)
    {
        grid.Render.Transparency = GhostTransparency;
        grid.Render.CastShadows = false;
        var children = new HashSet<IMyEntity>();
        grid.Hierarchy.GetChildrenRecursive(children);
        foreach (var child in children)
        {
            if (child is MyCubeBlock block)
                block.SlimBlock.Dithering = GhostTransparency;
            child.Render.Transparency = GhostTransparency;
            child.Render.CastShadows = false;
        }
    }

    private static void DisableRecursively(MyEntity entity)
    {
        if (entity.Physics != null && entity.Physics.Enabled)
            entity.Physics.Enabled = false;

        if (entity is MyCubeBlock block)
        {
            var detector = block.UseObjectsComponent?.DetectorPhysics;
            if (detector != null && detector.Enabled)
                detector.Enabled = false;
            block.DisableUpdates();
        }

        foreach (var child in entity.Hierarchy.Children)
        {
            if (child.Container.Entity is MyEntity childEntity)
                DisableRecursively(childEntity);
        }
    }

    #endregion
}
