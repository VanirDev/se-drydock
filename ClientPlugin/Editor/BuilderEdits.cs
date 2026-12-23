using System;
using System.Collections.Generic;
using System.Linq;
using ClientPlugin.Multiplayer;
using HarmonyLib;
using Sandbox;
using Sandbox.Definitions;
using Sandbox.Game;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Cube;
using VRage.Input;
using VRageMath;

namespace ClientPlugin.Editor;

/// <summary>
/// The block builder (a block in hand) as the editor follows it. While the editor is open it hands the builder's mirror
/// mode to <see cref="Symmetry.MirrorMode"/> and keeps the builder's own symmetry off, so that the copies are made here,
/// the same way as for every other tool: a block the builder places gets every mirrored and turned copy
/// (<see cref="Symmetry.Of"/>), and a block it removes takes along what <see cref="Targets.Of(MySlimBlock)"/> gives for
/// it (the rest of the subassembly it acts as part of, and the symmetric copies), in the same undo step.
/// <see cref="Draw"/> shows both beforehand.
/// </summary>
public static class BuilderEdits
{
    internal static readonly AccessTools.FieldRef<MyCubeBuilder, MyCubeBuilderGizmo> Gizmo =
        AccessTools.FieldRefAccess<MyCubeBuilder, MyCubeBuilderGizmo>("m_gizmo");

    internal static readonly Func<MyBlockBuilderBase, MyCubeGrid> CurrentGrid =
        AccessTools.MethodDelegate<Func<MyBlockBuilderBase, MyCubeGrid>>(AccessTools.PropertyGetter(typeof(MyBlockBuilderBase), "CurrentGrid"));

    private static readonly AccessTools.FieldRef<MyCubeBuilder, bool> BuilderUseSymmetry = AccessTools.FieldRefAccess<MyCubeBuilder, bool>("m_useSymmetry");

    private static readonly CopyGhosts Ghosts = new CopyGhosts(maxShellCells: 400);

    // Blocks a player's builder placed, to copy, and blocks to remove along with those it removed, on the next update
    private static readonly List<(ulong Player, MySlimBlock Block)> Placed = new List<(ulong, MySlimBlock)>();
    private static readonly List<(ulong Player, MySlimBlock Block)> Removing = new List<(ulong, MySlimBlock)>();
    private static bool applying;

    // The builder whose mirror mode the editor has, while it is open
    private static MyCubeBuilder owner;

    #region Mirror mode

    /// <summary>When the editor opens: <see cref="Symmetry.MirrorMode"/> takes the builder's mirror mode over.</summary>
    public static void Open()
    {
        var builder = MyCubeBuilder.Static;
        if (owner != null || builder == null)
            return;

        // The field, not the property: setting the property saves the game's settings file
        Symmetry.MirrorMode = BuilderUseSymmetry(builder);
        BuilderUseSymmetry(builder) = false;
        owner = builder;
    }

    /// <summary>When the editor closes: hands mirror mode back to the builder as it is now.</summary>
    public static void Close()
    {
        Ghosts.Reset();
        if (owner == null)
            return;

        var builder = MyCubeBuilder.Static;
        var mode = Symmetry.MirrorMode;
        if (owner == builder)
        {
            BuilderUseSymmetry(builder) = mode;
            if (MySandboxGame.Config.CubeBuilderUseSymmetry != mode)
            {
                MySandboxGame.Config.CubeBuilderUseSymmetry = mode;
                MySandboxGame.Config.Save();
            }
        }

        owner = null;
    }

    /// <summary>
    /// Once per frame: gives the builder its input when <paramref name="forward"/>, but not the game's symmetry key
    /// (mirror mode is the editor's, <see cref="Symmetry.MirrorMode"/>). The builder also turns its own switch on when
    /// its planes are set with its keys; that turns the editor's on instead.
    /// </summary>
    public static void HandleInput(IMyInput input, bool forward)
    {
        var builder = MyCubeBuilder.Static;
        if (forward && builder != null && !input.IsNewGameControlPressed(MyControlsSpace.USE_SYMMETRY))
        {
            var grid = SharedWorld.IsShared ? CurrentGrid(builder) : null;
            var planes = grid == null ? null : Planes(grid);
            builder.HandleGameInput();
            if (grid != null)
                SharePlanes(grid, planes);
        }

        if (owner == null || owner != builder || !BuilderUseSymmetry(owner))
            return;

        BuilderUseSymmetry(owner) = false;
        Symmetry.MirrorMode = true;
    }

    private static int?[] Planes(MyCubeGrid grid) => new[] { Symmetry.PlaneDoubled(grid, 0), Symmetry.PlaneDoubled(grid, 1), Symmetry.PlaneDoubled(grid, 2) };

    /// <summary>Planes the builder set with its keys are only set here, the other players get them too.</summary>
    private static void SharePlanes(MyCubeGrid grid, int?[] before)
    {
        var after = Planes(grid);
        for (var axis = 0; axis < 3; axis++)
        {
            if (after[axis] != before[axis])
                Edits.Do(new PlaneEdit(grid, axis, after[axis], null));
        }
    }

    #endregion

    #region Showing

    /// <summary>The block a right click would remove now, with a block in hand; null if none.</summary>
    public static MySlimBlock Target
    {
        get
        {
            var builder = MyCubeBuilder.Static;
            if (builder?.IsActivated != true)
                return null;

            var block = Gizmo(builder)?.SpaceDefault?.m_removeBlock;
            return block?.CubeGrid != null && !block.CubeGrid.MarkedForClose ? block : null;
        }
    }

    /// <summary>
    /// Once per frame, with a block in hand: ghosts where the copies of the placement go (red where one won't fit),
    /// the copies of an area being removed (Ctrl + right drag) in red, and in red what a right click removes besides
    /// the block under the cursor (the builder outlines that one). Nothing while the ghost block is hidden.
    /// </summary>
    public static void Draw(ScreenLines lines)
    {
        var builder = MyCubeBuilder.Static;
        if (builder?.IsActivated != true || DrydockController.HideBuilderGhost)
        {
            Ghosts.Reset();
            return;
        }

        DrawCopies(lines, builder);

        if (Target is not { } target)
            return;

        var removes = Targets.Of(target);
        if (removes.Leads.Count > 1 || removes.Copies.Count > 0)
            Overlay.DrawRemoval(lines, removes);
    }

    private static void DrawCopies(ScreenLines lines, MyCubeBuilder builder)
    {
        var grid = CurrentGrid(builder);
        var definition = builder.CurrentBlockDefinition;
        var space = Gizmo(builder)?.SpaceDefault;
        if (grid == null || grid.MarkedForClose || definition == null || space == null || !space.Enabled)
        {
            Ghosts.Reset();
            return;
        }

        if (space.m_startRemove.HasValue && space.m_continueBuild.HasValue)
        {
            Ghosts.Reset();
            var area = new BoundingBoxI(Vector3I.Min(space.m_startRemove.Value, space.m_continueBuild.Value), Vector3I.Max(space.m_startRemove.Value, space.m_continueBuild.Value));
            foreach (var copy in Symmetry.Of(grid))
                Overlay.DrawGhostBox(lines, grid, copy.Apply(area), Overlay.RemovalColor);
            return;
        }

        var key = KeyOf(definition, space, out var orientation);
        Ghosts.Draw(lines, grid, key, () => Placements(definition, space, orientation));
    }

    // The cells the block in hand would take, kept while it stays there
    private static string shapeKey;
    private static List<BoundingBoxI> shapeBoxes;

    /// <summary>Where the block in hand would go with its symmetric copies, for the other players to see. Null when nowhere.</summary>
    public static PendingShape Shape()
    {
        var builder = MyCubeBuilder.Static;
        var definition = builder?.IsActivated == true ? builder.CurrentBlockDefinition : null;
        var space = builder == null ? null : Gizmo(builder)?.SpaceDefault;
        if (definition == null || space == null || !space.Enabled || DrydockController.HideBuilderGhost || space.m_startRemove.HasValue)
            return null;

        var grid = CurrentGrid(builder);
        if (grid == null || grid.MarkedForClose)
        {
            var half = (Vector3D)definition.Size * (MyDefinitionManager.Static.GetCubeSize(definition.CubeSize) / 2);
            return new PendingShape { Loose = new[] { (space.m_worldMatrixAdd, new BoundingBoxD(-half, half)) } };
        }

        var key = $"{grid.EntityId} {Symmetry.StateOf(grid)} {KeyOf(definition, space, out var orientation)}";
        if (key != shapeKey)
        {
            shapeKey = key;
            var boxes = Placements(definition, space, orientation).Select(placement => placement.Cells).ToList();
            shapeBoxes = boxes.Concat(Symmetry.Of(grid).SelectMany(copy => boxes.Select(box => copy.Apply(box)))).ToList();
        }

        return new PendingShape { Grid = grid.EntityId, Parts = new[] { new PendingShape.Part(shapeBoxes, new[] { CellTransform.Identity }) } };
    }

    private static string KeyOf(MyCubeBlockDefinition definition, MyCubeBuilderGizmo.MyGizmoSpaceProperties space, out MyBlockOrientation orientation)
    {
        orientation = new MyBlockOrientation(Base6Directions.GetForward(ref space.m_localMatrixAdd), Base6Directions.GetUp(ref space.m_localMatrixAdd));
        return $"{definition.Id} {space.m_min} {orientation.Forward} {orientation.Up} {space.m_startBuild} {space.m_continueBuild}";
    }

    /// <summary>The block in hand, or the line or plane of them a drag places.</summary>
    private static List<SymmetricCopies.Placement> Placements(MyCubeBlockDefinition definition, MyCubeBuilderGizmo.MyGizmoSpaceProperties space, MyBlockOrientation orientation)
    {
        var mins = new List<Vector3I> { space.m_min };
        if (space.m_startBuild.HasValue && space.m_continueBuild.HasValue)
        {
            Vector3I.TransformNormal(ref definition.Size, ref space.m_localMatrixAdd, out var turned);
            var size = Vector3I.Abs(turned);
            MyBlockBuilderBase.ComputeSteps(space.m_startBuild.Value, space.m_continueBuild.Value, size, out var step, out var counter, out _);
            mins.Clear();
            for (var x = 0; x < counter.X; x++)
            for (var y = 0; y < counter.Y; y++)
            for (var z = 0; z < counter.Z; z++)
                mins.Add(space.m_min + new Vector3I(x, y, z) * step);
        }

        return mins.Select(min => new SymmetricCopies.Placement(min, orientation, definition)).ToList();
    }

    #endregion

    #region Following

    // Set by Patches.BuildRequestPatch around the requests the builder places its blocks with
    [ThreadStatic]
    private static bool addingByBuilder;

    internal static bool AddingByBuilder
    {
        set => addingByBuilder = value;
    }

    /// <summary>
    /// Called for every block added to a grid: one the builder placed gets its copies. Blocks added any other way
    /// while a block is in hand (a welded projection, a script, a mod) don't, nor do those a placement moves over
    /// when it merges two grids.
    /// </summary>
    internal static void OnBlockAdded(MyCubeGrid grid, MySlimBlock block)
    {
        if (addingByBuilder && !applying && Acting.HasEditorOpen && !grid.IsBlockTrasferInProgress && Symmetry.Of(grid).Count > 0)
            Placed.Add((Acting.Current, block));
    }

    /// <summary>
    /// Called for every block about to be removed, while it is still there: one the builder removes
    /// (<paramref name="byBuilder"/>) takes along what <see cref="Draw"/> showed in red for it.
    /// </summary>
    internal static void OnBlockRemoving(MyCubeGrid grid, MySlimBlock block, bool byBuilder)
    {
        if (byBuilder && !applying && Acting.HasEditorOpen && !grid.IsBlockTrasferInProgress)
            Removing.AddRange(Targets.Of(block).All.Where(other => other != block).Select(other => (Acting.Current, other)));
    }

    /// <summary>Forgets what the builder did, when recording stops.</summary>
    public static void Reset()
    {
        Placed.Clear();
        Removing.Clear();
    }

    /// <summary>Once per frame while the editor is open, before the undo step closes: does the same to the rest, for each player.</summary>
    public static void Update()
    {
        if (applying || (Placed.Count == 0 && Removing.Count == 0))
            return;

        applying = true;
        try
        {
            foreach (var player in Removing.Concat(Placed).Select(item => item.Player).Distinct().ToList())
            {
                using (Acting.As(player))
                    Complete(Removing.Where(item => item.Player == player).Select(item => item.Block), Placed.Where(item => item.Player == player).Select(item => item.Block));
            }
        }
        finally
        {
            applying = false;
            Reset();
            GridSync.Flush();
        }
    }

    private static void Complete(IEnumerable<MySlimBlock> removing, IEnumerable<MySlimBlock> placed)
    {
        foreach (var block in removing)
        {
            if (SlimBlocks.IsLive(block))
                GridWrites.Remove(block);
        }

        foreach (var group in placed.GroupBy(block => block.CubeGrid))
        {
            var grid = group.Key;
            if (grid == null || grid.MarkedForClose)
                continue;

            var there = group.Where(block => grid.GetCubeBlock(block.Min) == block).ToList();
            var skipped = 0;
            foreach (var set in SymmetricCopies.Symmetric(grid, there))
                SymmetricCopies.Add(grid, set, CellTransform.Identity, new Dictionary<Vector3I, Vector3I>(), ref skipped);
        }
    }

    #endregion
}
