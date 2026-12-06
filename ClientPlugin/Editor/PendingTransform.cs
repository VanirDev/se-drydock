using System;
using System.Collections.Generic;
using System.Linq;
using ClientPlugin.UI;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Cube;
using VRage;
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

    /// <summary>The grid would be in more pieces than it is now, which split off when the editor closes.</summary>
    Splits,

    /// <summary>Nothing in the way, the grid stays together.</summary>
    Free,
}

/// <summary>
/// Blocks of one grid on their way somewhere else in the grid by a whole-cell transform, shown as a see-through copy
/// while nothing on the grid changes. It can pass through blocked or disconnecting positions on its way, and is
/// applied (<see cref="Apply"/>) or dropped (<see cref="Dispose"/>). A move takes the blocks there
/// (<see cref="PendingMove"/>), a copy adds copies of them there (<see cref="PendingCopy"/>).
/// </summary>
public abstract class PendingTransform : IDisposable
{
    private const float GhostTransparency = 0.25f;

    private MyCubeGrid ghost;
    private bool disposed;

    protected PendingTransform(MyCubeGrid grid, List<MySlimBlock> blocks)
    {
        Grid = grid;
        Blocks = blocks;
        Bounds = CellBox.Of(blocks);
        Transform = CellTransform.Identity;
    }

    public MyCubeGrid Grid { get; }

    public List<MySlimBlock> Blocks { get; }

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

    /// <summary>For the status bar and the bar under the toolbar: "Moving", "Copying".</summary>
    public abstract string Verb { get; }

    /// <summary>The message when it is dropped.</summary>
    public abstract string CancelledMessage { get; }

    /// <summary>Letting go where it started drops it (a move), or keeps it waiting (a copy, which starts there).</summary>
    public abstract bool DropWhenUnchanged { get; }

    /// <summary>What applying it now would do, in a few words.</summary>
    public string Status => Outcome switch
    {
        MoveOutcome.Blocked => $"{Counts.Blocks(Obstructions.Count)} in the way",
        MoveOutcome.LosesBlocks => $"{Counts.Blocks(LostBlocks)} would hang on nothing",
        MoveOutcome.Splits => $"The grid would be in {PiecesAfter} pieces",
        MoveOutcome.Free => "Free",
        _ => UnchangedStatus,
    };

    protected abstract string UnchangedStatus { get; }

    /// <summary>The colour that stands for the outcome: fine, to be confirmed, or not possible.</summary>
    public Color Color => Outcome switch
    {
        MoveOutcome.Blocked => Theme.Bad,
        MoveOutcome.Splits or MoveOutcome.LosesBlocks => Theme.Warning,
        MoveOutcome.Free => Theme.Good,
        _ => Theme.Text,
    };

    /// <summary>The grid's pieces if it were applied now (for <see cref="MoveOutcome.Splits"/>).</summary>
    protected int PiecesAfter { get; set; }

    /// <summary>The blocks that would hang on nothing if it were applied now (for <see cref="MoveOutcome.LosesBlocks"/>).</summary>
    protected int LostBlocks { get; set; }

    public bool IsAlive => !disposed && !Grid.MarkedForClose && !Grid.Closed && Blocks.All(block => block.CubeGrid == Grid && Grid.GetCubeBlock(block.Position) == block);

    public void SetTransform(MatrixI transform)
    {
        if (CellTransform.Equals(transform, Transform))
            return;

        Transform = transform;
        Check();
    }

    /// <summary>Works out <see cref="Outcome"/> for the current transform.</summary>
    protected void Check()
    {
        Obstructions.Clear();
        PiecesAfter = 0;
        LostBlocks = 0;
        if (CellTransform.IsIdentity(Transform))
        {
            Outcome = MoveOutcome.Unchanged;
            return;
        }

        Obstructions.AddRange(BlockMover.InTheWay(Grid, Blocks.Select(block => CellTransform.Apply(Transform, CellBox.Of(block))), Leaving));
        Outcome = Obstructions.Count > 0 ? MoveOutcome.Blocked : CheckPieces();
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

        RemoveGhost();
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
        RemoveGhost();
    }

    #region See-through copy

    /// <summary>The world matrix the blocks' grid space has where they go, used for drawing them.</summary>
    public MatrixD TargetWorld => (MatrixD)CellTransform.ToLocalMatrix(Transform, Grid.GridSize) * Grid.WorldMatrix;

    /// <summary>Call once per frame: keeps the see-through copy where the blocks go.</summary>
    public void Update()
    {
        if (ghost == null || ghost.MarkedForClose)
            return;

        var world = TargetWorld;
        ghost.PositionComp.SetWorldMatrix(ref world, null, forceUpdate: true);
    }

    protected void CreateGhost()
    {
        try
        {
            var builder = CopyPaste.BuildPart(Grid, Blocks);
            builder.PositionAndOrientation = new MyPositionAndOrientation(Grid.WorldMatrix);
            builder.CreatePhysics = false;
            builder.IsStatic = Grid.IsStatic;
            builder.LinearVelocity = default;
            builder.AngularVelocity = default;
            builder.DisplayName = Grid.DisplayName + " (preview)";
            MyEntities.RemapObjectBuilder(builder);

            if (MyEntities.CreateFromObjectBuilder(builder, fadeIn: false) is not MyCubeGrid created)
                return;

            created.IsPreview = true;
            created.Save = false;
            MakeSeeThrough(created);
            MyEntities.Add(created);
            DisableRecursively(created);
            ghost = created;
            Update();
        }
        catch (Exception e)
        {
            MyLog.Default.WriteLine($"{Plugin.Name}: could not create the move preview: {e}");
            RemoveGhost();
        }
    }

    private void RemoveGhost()
    {
        if (ghost == null)
            return;

        if (!ghost.MarkedForClose)
            ghost.Close();
        ghost = null;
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
