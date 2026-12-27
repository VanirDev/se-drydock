using System;
using System.Collections.Generic;
using System.Linq;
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

    /// <summary>The ship core mod would punish blocks it moves or turns (<see cref="ShipCores.MoveCoreCheck"/>).</summary>
    Refused,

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

        public List<BoundingBoxI> Boxes() => Builders != null ? Builders.Select(BlockCells).ToList() : Blocks.Select(CellBox.Of).ToList();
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
            var boxes = part.Boxes();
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
        repeatTransforms.Add(Transform);
        while (repeatTransforms.Count < repeats)
            repeatTransforms.Add(CellTransform.Then(repeatTransforms[repeatTransforms.Count - 1], Transform));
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

    /// <summary>Grids don't split while the editor is open, so only blocks in the way and the ship core's rules stop it.</summary>
    public bool CanApply => Outcome is not (MoveOutcome.Blocked or MoveOutcome.Refused or MoveOutcome.Unchanged);

    /// <summary>
    /// What applying it does besides moving or copying the blocks, which it waits to be confirmed for (Enter, or
    /// Apply); null when nothing.
    /// </summary>
    public virtual string Warning => null;

    /// <summary>The message when it is dropped.</summary>
    public abstract string CancelledMessage { get; }

    /// <summary>What applying it now would do, in a few words.</summary>
    public string Status => Outcome switch
    {
        MoveOutcome.Blocked when Obstructions.Count == 0 => Repeats > 1 ? "The copies overlap" : "Overlaps its symmetric copy",
        MoveOutcome.Blocked => $"{Counts.Blocks(Obstructions.Count)} in the way",
        MoveOutcome.Refused => RefusedStatus,
        MoveOutcome.LosesBlocks => $"{Counts.Blocks(LostBlocks)} would be lost",
        MoveOutcome.Splits => Counts.DisconnectedSections(Disconnected),
        MoveOutcome.Free => "Free",
        _ => UnchangedStatus,
    };

    protected abstract string UnchangedStatus { get; }

    /// <summary>For <see cref="MoveOutcome.Refused"/>: why, in a few words.</summary>
    protected virtual string RefusedStatus => string.Empty;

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
        MoveOutcome.Blocked or MoveOutcome.Refused => Theme.Bad,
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
                           Parts.Where(part => part.Blocks != null).SelectMany(part => part.Blocks).All(block => block.CubeGrid == Grid && Grid.GetCubeBlock(block.Position) == block);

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
            var boxes = part.Boxes();
            return repeatTransforms.SelectMany(transform => boxes.Select(box => CellTransform.Apply(part.TransformFor(transform), box)));
        }).ToList();
        Obstructions.AddRange(BlockMover.InTheWay(Grid, targets, Leaving));
        var claimed = new HashSet<Vector3I>();
        Overlaps = targets.SelectMany(CellBox.Cells).Count(cell => !claimed.Add(cell));
        Outcome = Obstructions.Count > 0 || Overlaps > 0 ? MoveOutcome.Blocked : CheckCore(CheckPieces());
    }

    /// <summary>With nothing in the way: the outcome after the ship core's rules, which may refuse it.</summary>
    protected virtual MoveOutcome CheckCore(MoveOutcome outcome) => outcome;

    /// <summary>Marks what the ship core's rules say about it, under the outlines.</summary>
    public virtual void DrawCore(ScreenLines lines)
    {
    }

    /// <summary>The blocks that leave their cells (moved blocks), so they are not in the way.</summary>
    protected abstract ICollection<MySlimBlock> Leaving { get; }

    /// <summary>With nothing in the way: whether the grid stays together.</summary>
    protected abstract MoveOutcome CheckPieces();

    /// <summary>
    /// Applies it. Returns the blocks to select afterwards (what was moved, or the copy), null if it could not be
    /// applied. <paramref name="message"/> says what happened.
    /// </summary>
    public List<MySlimBlock> Apply(out string message)
    {
        if (disposed || !CanApply || !IsAlive)
        {
            message = null;
            return null;
        }

        RemoveGhosts();
        var result = ApplyTo(Grid, out message);
        Dispose();
        return result;
    }

    protected abstract List<MySlimBlock> ApplyTo(MyCubeGrid grid, out string message);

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

    /// <summary>Call once per frame: keeps the see-through copies where the parts go.</summary>
    public void Update()
    {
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
