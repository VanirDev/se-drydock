using System;
using System.Collections.Generic;
using System.Linq;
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
        Bounds = BoundsOf(blocks);
        piecesBefore = CountPieces(CellTransform.Identity, out lostBefore);
        Transform = CellTransform.Identity;
    }

    public MyCubeGrid Grid { get; }

    public List<MySlimBlock> Blocks { get; }

    /// <summary>The cells the blocks cover now.</summary>
    public BoundingBoxI Bounds { get; }

    public MatrixI Transform { get; private set; }

    public BoundingBoxI TargetBounds => CellTransform.Apply(Transform, Bounds);

    public bool HasChange => !CellTransform.IsIdentity(Transform);

    /// <summary>Blocks that are not moved but are in the way of the moved blocks.</summary>
    public List<MySlimBlock> Obstructions { get; } = new List<MySlimBlock>();

    /// <summary>The grid would fall apart into more pieces than it has now.</summary>
    public bool Splits { get; private set; }

    public int PiecesAfter { get; private set; }

    /// <summary>
    /// Blocks that would end up in a loose piece without any block that can stand alone (lights, panels and the
    /// like that hang on other blocks). The game removes such pieces, so the move can't be applied.
    /// </summary>
    public int LostBlocks { get; private set; }

    public bool IsBlocked => Obstructions.Count > 0;

    public bool CanApply => !IsBlocked && LostBlocks == 0;

    /// <summary>What applying the move now would do, in a few words.</summary>
    public string Status =>
        IsBlocked ? $"{Count(Obstructions.Count)} in the way"
        : LostBlocks > 0 ? $"{Count(LostBlocks)} would hang on nothing and be removed"
        : Splits ? $"splits the grid into {PiecesAfter} pieces"
        : HasChange ? "free" : "not moved yet";

    private static string Count(int blocks) => blocks == 1 ? "1 block" : $"{blocks:N0} blocks";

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
        if (TransformEquals(transform, Transform))
            return;

        Transform = transform;
        Check();
    }

    private static bool TransformEquals(MatrixI a, MatrixI b)
    {
        return a.Translation == b.Translation && a.Right == b.Right && a.Up == b.Up && a.Backward == b.Backward;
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

    #region Checks

    private void Check()
    {
        Obstructions.Clear();
        Splits = false;
        LostBlocks = 0;
        PiecesAfter = piecesBefore;
        if (!HasChange)
            return;

        var found = new HashSet<MySlimBlock>();
        var transform = Transform;
        foreach (var block in Blocks)
        {
            var box = CellTransform.Apply(transform, new BoundingBoxI(block.Min, block.Max));
            foreach (var cell in Cells(box))
            {
                var other = Grid.GetCubeBlock(cell);
                if (other != null && !moving.Contains(other) && found.Add(other))
                    Obstructions.Add(other);
            }
        }

        if (Obstructions.Count > 0)
            return;

        PiecesAfter = CountPieces(transform, out var lost);
        Splits = PiecesAfter > piecesBefore;
        LostBlocks = Math.Max(0, lost - lostBefore);
    }

    private static IEnumerable<Vector3I> Cells(BoundingBoxI box)
    {
        for (var x = box.Min.X; x <= box.Max.X; x++)
        for (var y = box.Min.Y; y <= box.Max.Y; y++)
        for (var z = box.Min.Z; z <= box.Max.Z; z++)
            yield return new Vector3I(x, y, z);
    }

    /// <summary>
    /// How many separate pieces the grid has with the moved blocks at the transform, connected the way the game
    /// connects blocks: through mount points on the faces they share. Blocks that keep their places relative to each
    /// other keep the connections the game already found; only moved blocks against blocks that stay are checked.
    /// <paramref name="lost"/> counts the blocks in pieces without any block that can stand alone, which the game removes.
    /// </summary>
    private int CountPieces(MatrixI transform, out int lost)
    {
        var all = Grid.GetBlocks().ToList();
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

        var directions = new[] { Vector3I.Right, Vector3I.Left, Vector3I.Up, Vector3I.Down, Vector3I.Backward, Vector3I.Forward };
        foreach (var block in Blocks)
        {
            var definition = block.BlockDefinition;
            var mountPoints = definition.GetBuildProgressModelMountPoints(block.BuildLevelRatio);
            var orientation = MatrixI.Transform(ref block.Orientation, ref transform);
            var position = Vector3I.Transform(block.Position, transform);
            var box = CellTransform.Apply(transform, new BoundingBoxI(block.Min, block.Max));
            var self = index[block];

            foreach (var direction in directions)
            {
                var normal = direction;
                foreach (var cell in FaceCells(box, direction))
                {
                    var other = Grid.GetCubeBlock(cell + direction);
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

    /// <summary>The cells of the box on its side facing <paramref name="direction"/>.</summary>
    private static IEnumerable<Vector3I> FaceCells(BoundingBoxI box, Vector3I direction)
    {
        var min = box.Min;
        var max = box.Max;
        if (direction.X > 0) min.X = max.X;
        else if (direction.X < 0) max.X = min.X;
        else if (direction.Y > 0) min.Y = max.Y;
        else if (direction.Y < 0) max.Y = min.Y;
        else if (direction.Z > 0) min.Z = max.Z;
        else max.Z = min.Z;
        return Cells(new BoundingBoxI(min, max));
    }

    private static BoundingBoxI BoundsOf(List<MySlimBlock> blocks)
    {
        var box = new BoundingBoxI(blocks[0].Min, blocks[0].Max);
        foreach (var block in blocks)
        {
            var blockBox = new BoundingBoxI(block.Min, block.Max);
            box.Include(ref blockBox);
        }

        return box;
    }

    #endregion

    #region Apply and cancel

    /// <summary>
    /// Moves the real blocks within their grid, the way the game moves blocks between grids when they split or merge:
    /// the same block objects are taken out and put back at the new cells, so they keep everything (inventories,
    /// settings, names, ids, groups). Pieces that end up loose are split off by the game afterwards. False if blocked.
    /// </summary>
    public bool Apply()
    {
        if (disposed || !CanApply || !IsAlive)
            return false;

        if (!HasChange)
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
