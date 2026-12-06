using System;
using System.Collections.Generic;
using System.Linq;
using ClientPlugin.UI;
using HarmonyLib;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Cube;
using Sandbox.Game.GameSystems;
using VRage;
using VRage.Game;
using VRage.Game.Entity;
using VRage.ModAPI;
using VRage.Utils;
using VRageMath;

namespace ClientPlugin.Editor;

/// <summary>What applying a move would do, the first that applies in this order.</summary>
public enum MoveOutcome
{
    /// <summary>The blocks are where they started.</summary>
    Unchanged,

    /// <summary>Other blocks are in the moved blocks' cells.</summary>
    Blocked,

    /// <summary>Some blocks would end up hanging on nothing, and the game removes them when the editor closes.</summary>
    LosesBlocks,

    /// <summary>The grid would be in more pieces than it is now, which split off when the editor closes.</summary>
    Splits,

    /// <summary>Nothing in the way, the grid stays together.</summary>
    Free,
}

/// <summary>
/// Moving and turning selected blocks of one grid, shown as a see-through copy while the blocks stay where they are.
/// Nothing on the grid changes until <see cref="Apply"/>, so the move can pass through blocked or disconnecting
/// positions on its way. Applying moves the real blocks, keeping their state (inventories, settings, names, ids),
/// the way merge blocks move blocks between grids.
/// </summary>
public sealed class PendingMove : IDisposable
{
    private const float GhostTransparency = 0.25f;
    private const float OriginalDithering = 0.6f;

    // The grid internals the game moves blocks with when grids split or merge (MyCubeGrid.MoveBlocks, MoveBlocksAndClose)
    private static readonly Action<MyCubeGrid, MySlimBlock, bool, bool> RemoveBlockInternal =
        AccessTools.MethodDelegate<Action<MyCubeGrid, MySlimBlock, bool, bool>>(AccessTools.Method(typeof(MyCubeGrid), "RemoveBlockInternal"));

    private static readonly Action<MyCubeGrid, MySlimBlock> AddBlockInternal =
        AccessTools.MethodDelegate<Action<MyCubeGrid, MySlimBlock>>(AccessTools.Method(typeof(MyCubeGrid), "AddBlockInternal"));

    private delegate void TransformDelegate(MySlimBlock block, ref MatrixI transform);

    private static readonly TransformDelegate TransformBlock =
        AccessTools.MethodDelegate<TransformDelegate>(AccessTools.Method(typeof(MySlimBlock), "Transform"));

    private static readonly Action<MyCubeGrid, bool> SetBlockTransferInProgress =
        AccessTools.MethodDelegate<Action<MyCubeGrid, bool>>(AccessTools.PropertySetter(typeof(MyCubeGrid), nameof(MyCubeGrid.IsBlockTrasferInProgress)));

    private static readonly AccessTools.FieldRef<MyCubeGrid, List<MyBlockGroup>> BlockGroups =
        AccessTools.FieldRefAccess<MyCubeGrid, List<MyBlockGroup>>("BlockGroups");

    private static readonly AccessTools.FieldRef<MyBlockGroup, HashSet<MyTerminalBlock>> GroupBlocks =
        AccessTools.FieldRefAccess<MyBlockGroup, HashSet<MyTerminalBlock>>("Blocks");

    private static readonly Action<MyCubeGrid, MyBlockGroup, bool> AddGroup =
        AccessTools.MethodDelegate<Action<MyCubeGrid, MyBlockGroup, bool>>(AccessTools.Method(typeof(MyCubeGrid), "AddGroup", new[] { typeof(MyBlockGroup), typeof(bool) }));

    private readonly HashSet<MySlimBlock> moving;
    private readonly int piecesBefore;
    private readonly int lostBefore;
    private MyCubeGrid ghost;
    private bool disposed;

    private PendingMove(MyCubeGrid grid, List<MySlimBlock> blocks)
    {
        Grid = grid;
        Blocks = blocks;
        moving = new HashSet<MySlimBlock>(blocks);
        Bounds = CellBox.Of(blocks);
        piecesBefore = GridConnectivity.CountPieces(grid, moving, CellTransform.Identity, out lostBefore);
        Transform = CellTransform.Identity;
    }

    public MyCubeGrid Grid { get; }

    public List<MySlimBlock> Blocks { get; }

    /// <summary>The cells the blocks cover now.</summary>
    public BoundingBoxI Bounds { get; }

    public MatrixI Transform { get; private set; }

    public BoundingBoxI TargetBounds => CellTransform.Apply(Transform, Bounds);

    /// <summary>What applying the move now would do.</summary>
    public MoveOutcome Outcome { get; private set; } = MoveOutcome.Unchanged;

    /// <summary>Blocks that are not moved but are in the way of the moved blocks.</summary>
    public List<MySlimBlock> Obstructions { get; } = new List<MySlimBlock>();

    private int piecesAfter;

    /// <summary>
    /// Blocks that would end up in a loose piece without any block that can stand alone (lights, panels and the
    /// like that hang on other blocks). The game removes such pieces once the editor closes.
    /// </summary>
    private int lostBlocks;

    /// <summary>Grids don't split while the editor is open, so only blocks in the way stop a move.</summary>
    public bool CanApply => Outcome != MoveOutcome.Blocked;

    /// <summary>What applying the move now would do, in a few words.</summary>
    public string Status => Outcome switch
    {
        MoveOutcome.Blocked => $"{Counts.Blocks(Obstructions.Count)} in the way",
        MoveOutcome.LosesBlocks => $"{Counts.Blocks(lostBlocks)} would hang on nothing",
        MoveOutcome.Splits => $"The grid would be in {piecesAfter} pieces",
        MoveOutcome.Free => "Free",
        _ => "Not moved yet",
    };

    /// <summary>The colour that stands for the outcome: fine, to be confirmed, or not possible.</summary>
    public Color Color => Outcome switch
    {
        MoveOutcome.Blocked => Theme.Bad,
        MoveOutcome.Splits or MoveOutcome.LosesBlocks => Theme.Warning,
        MoveOutcome.Free => Theme.Good,
        _ => Theme.Text,
    };

    public bool IsAlive => !disposed && !Grid.MarkedForClose && !Grid.Closed && Blocks.All(block => block.CubeGrid == Grid && Grid.GetCubeBlock(block.Position) == block);

    /// <summary>Starts moving blocks that are all on one grid, null if they aren't.</summary>
    public static PendingMove Start(IEnumerable<MySlimBlock> selected)
    {
        var blocks = selected.ToList();
        if (blocks.Count == 0)
            return null;

        var grid = blocks[0].CubeGrid;
        if (grid == null || grid.Physics == null || blocks.Any(block => block.CubeGrid != grid))
            return null;

        var move = new PendingMove(grid, blocks);
        move.CreateGhost();
        move.SetOriginalsFaded(true);
        return move;
    }

    public void SetTransform(MatrixI transform)
    {
        if (CellTransform.Equals(transform, Transform))
            return;

        Transform = transform;
        Check();
    }

    /// <summary>The world matrix the moved blocks' grid space has, used for drawing them.</summary>
    public MatrixD TargetWorld => (MatrixD)CellTransform.ToLocalMatrix(Transform, Grid.GridSize) * Grid.WorldMatrix;

    /// <summary>Call once per frame: keeps the see-through copy on the moved position.</summary>
    public void Update()
    {
        if (ghost == null || ghost.MarkedForClose)
            return;

        var world = TargetWorld;
        ghost.PositionComp.SetWorldMatrix(ref world, null, forceUpdate: true);
    }

    private void Check()
    {
        Obstructions.Clear();
        piecesAfter = piecesBefore;
        lostBlocks = 0;
        if (CellTransform.IsIdentity(Transform))
        {
            Outcome = MoveOutcome.Unchanged;
            return;
        }

        var found = new HashSet<MySlimBlock>();
        foreach (var block in Blocks)
        {
            foreach (var cell in CellBox.Cells(CellTransform.Apply(Transform, CellBox.Of(block))))
            {
                var other = Grid.GetCubeBlock(cell);
                if (other != null && !moving.Contains(other) && found.Add(other))
                    Obstructions.Add(other);
            }
        }

        if (Obstructions.Count > 0)
        {
            Outcome = MoveOutcome.Blocked;
            return;
        }

        piecesAfter = GridConnectivity.CountPieces(Grid, moving, Transform, out var lost);
        lostBlocks = Math.Max(0, lost - lostBefore);
        Outcome = lostBlocks > 0 ? MoveOutcome.LosesBlocks : piecesAfter > piecesBefore ? MoveOutcome.Splits : MoveOutcome.Free;
    }

    #region Apply and cancel

    /// <summary>
    /// Moves the real blocks within their grid, the way the game moves blocks between grids when they split or merge:
    /// the same block objects are taken out and put back at the new cells, so they keep everything (inventories,
    /// settings, names, ids, groups). Pieces that end up loose are split off by the game when the editor closes.
    /// False if blocked.
    /// </summary>
    public bool Apply()
    {
        if (disposed || !CanApply || !IsAlive)
            return false;

        if (Outcome == MoveOutcome.Unchanged)
        {
            Dispose();
            return true;
        }

        var grid = Grid;
        var blocks = Blocks.ToList();
        var transform = Transform;
        RemoveGhost();
        SetOriginalsFaded(false);
        disposed = true;

        // Taking a block out also takes it out of its terminal groups, and drops groups left empty
        var memberships = new List<(MyBlockGroup Group, List<MyTerminalBlock> Blocks)>();
        foreach (var group in BlockGroups(grid))
        {
            var members = GroupBlocks(group).Where(block => moving.Contains(block.SlimBlock)).ToList();
            if (members.Count > 0)
                memberships.Add((group, members));
        }

        SetBlockTransferInProgress(grid, true);
        try
        {
            // All out first: a block may move into cells another moved block leaves
            foreach (var block in blocks)
            {
                block.IsMovedBySplit = true;
                RemoveBlockInternal(grid, block, false, false);
                grid.Physics?.AddDirtyBlock(block);
            }

            foreach (var block in blocks)
            {
                TransformBlock(block, ref transform);
                AddBlockInternal(grid, block);
                block.IsMovedBySplit = false;
            }

            // Adding the group again also updates the terminal system's own copy of it, which lost the blocks too
            foreach (var (group, members) in memberships)
            {
                GroupBlocks(group).UnionWith(members);
                AddGroup(grid, group, true);
            }
        }
        finally
        {
            SetBlockTransferInProgress(grid, false);
        }

        foreach (var block in blocks)
            block.UpdateVisual(updatePhysics: true);

        grid.DetectDisconnectsAfterFrame();
        return true;
    }

    public void Dispose()
    {
        if (disposed)
            return;

        disposed = true;
        RemoveGhost();
        SetOriginalsFaded(false);
    }

    #endregion

    #region Visuals

    private void CreateGhost()
    {
        try
        {
            var builder = CopyPaste.BuildPart(Grid, Blocks);
            builder.PositionAndOrientation = new MyPositionAndOrientation(Grid.WorldMatrix);
            builder.CreatePhysics = false;
            builder.IsStatic = Grid.IsStatic;
            builder.LinearVelocity = default;
            builder.AngularVelocity = default;
            builder.DisplayName = Grid.DisplayName + " (moving)";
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

    /// <summary>Fades the blocks that are being moved, so the see-through copy reads as where they go.</summary>
    private void SetOriginalsFaded(bool faded)
    {
        var dithering = faded ? OriginalDithering : 0f;
        foreach (var block in Blocks)
        {
            if (block.CubeGrid == null || block.CubeGrid.Closed || block.Dithering == dithering)
                continue;

            block.Dithering = dithering;
            block.UpdateVisual(updatePhysics: false);
            if (block.FatBlock != null)
                SetSubpartTransparency(block.FatBlock, dithering);
        }
    }

    private static void SetSubpartTransparency(MyEntity entity, float transparency)
    {
        if (entity.Subparts == null)
            return;

        foreach (var subpart in entity.Subparts.Values)
        {
            subpart.Render.Transparency = transparency;
            subpart.Render.RemoveRenderObjects();
            subpart.Render.AddRenderObjects();
            SetSubpartTransparency(subpart, transparency);
        }
    }

    #endregion
}
