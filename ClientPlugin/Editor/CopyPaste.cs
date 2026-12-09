using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using Sandbox.Common.ObjectBuilders;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Character;
using Sandbox.Game.Entities.Cube;
using Sandbox.Game.SessionComponents.Clipboard;
using Sandbox.Game.World;
using VRage.Game;
using VRage.Input;
using VRage.Utils;
using VRageMath;

namespace ClientPlugin.Editor;

/// <summary>
/// Copying selected blocks into the game's own grid clipboard and pasting them with its paste preview: the same
/// snapping, rotation keys, validity colours and merging into the grid it snaps to. The preview follows the mouse
/// (<see cref="Patches.PasteAimPatch"/>).
/// </summary>
public static class CopyPaste
{
    private static readonly Action<MyClipboardComponent> ActivateComponent =
        AccessTools.MethodDelegate<Action<MyClipboardComponent>>(AccessTools.Method(typeof(MyClipboardComponent), "Activate"));

    private static readonly Action<MyClipboardComponent> DeactivateComponent =
        AccessTools.MethodDelegate<Action<MyClipboardComponent>>(AccessTools.Method(typeof(MyClipboardComponent), "Deactivate"));

    private static readonly Func<MyClipboardComponent, MyStringId, bool> HandleLeftMouseButton =
        AccessTools.MethodDelegate<Func<MyClipboardComponent, MyStringId, bool>>(AccessTools.Method(typeof(MyClipboardComponent), "HandleLeftMouseButton"));

    private static readonly Func<MyClipboardComponent, MyStringId, bool> HandleRotationInput =
        AccessTools.MethodDelegate<Func<MyClipboardComponent, MyStringId, bool>>(AccessTools.Method(typeof(MyClipboardComponent), "HandleRotationInput"));

    private static readonly Func<MyClipboardComponent, MyStringId, bool> HandleMouseScrollInput =
        AccessTools.MethodDelegate<Func<MyClipboardComponent, MyStringId, bool>>(AccessTools.Method(typeof(MyClipboardComponent), "HandleMouseScrollInput"));

    private static readonly AccessTools.FieldRef<MyGridClipboard, VRage.ModAPI.IMyEntity> HitEntity =
        AccessTools.FieldRefAccess<MyGridClipboard, VRage.ModAPI.IMyEntity>("m_hitEntity");

    private static readonly AccessTools.FieldRef<MyGridClipboard, List<MyCubeGrid>> TouchingGrids =
        AccessTools.FieldRefAccess<MyGridClipboard, List<MyCubeGrid>>("m_touchingGrids");

    // After a paste: the grids it may have merged into, and the grids that existed before it, so the grids it creates
    // can be found. Both are checked for loose pieces once the pasted blocks are in.
    private const int MergeCheckDelayFrames = 10;
    private const int NewGridWatchFrames = 120;
    private static readonly List<MyCubeGrid> PastedInto = new List<MyCubeGrid>();
    private static readonly HashSet<long> GridsBeforePaste = new HashSet<long>();
    private static int framesSincePaste = -1;

    private static MyClipboardComponent Component => MyClipboardComponent.Static;

    /// <summary>The paste preview is showing.</summary>
    public static bool IsPasting => Component?.Clipboard?.IsActive == true;

    public static bool HasCopy => Component?.Clipboard?.HasCopiedGrids() == true;

    /// <summary>
    /// The grid the paste preview would merge into, as the game picks it: the one it snapped to, otherwise the first
    /// it touches. Null when not pasting or the preview is in free space.
    /// </summary>
    public static MyCubeGrid Target
    {
        get
        {
            var clipboard = Component?.Clipboard;
            if (clipboard == null || !clipboard.IsActive)
                return null;

            if (clipboard.IsSnapped && clipboard.SnapMode == VRage.Game.ObjectBuilders.Definitions.SessionComponents.SnapMode.Base6Directions && HitEntity(clipboard) is MyCubeGrid hit)
                return hit;
            return TouchingGrids(clipboard)?.FirstOrDefault();
        }
    }

    /// <summary>The grids of the paste preview, one per copied grid.</summary>
    public static IReadOnlyList<MyCubeGrid> PreviewGrids => (IReadOnlyList<MyCubeGrid>)Component?.Clipboard?.PreviewGrids ?? Array.Empty<MyCubeGrid>();

    /// <summary>What a paste placed, once it is all there.</summary>
    /// <param name="Blocks">Every block it placed, symmetric copies included.</param>
    /// <param name="Symmetric">The symmetric copies among them (symmetry mode).</param>
    /// <param name="Skipped">Symmetric copies that didn't fit and were left out.</param>
    public sealed record PasteResult(List<MySlimBlock> Blocks, int Symmetric, int Skipped);

    /// <summary>A paste landed.</summary>
    public static event Action<PasteResult> Pasted;

    private static int pasteSymmetric;
    private static int pasteSkipped;

    /// <summary>
    /// Copies the selected blocks, one grid per grid they are on, and shows the paste preview if
    /// <paramref name="showPreview"/>. The preview hangs from <paramref name="anchor"/>, which should be a selected block.
    /// </summary>
    public static bool Copy(Selection selection, MySlimBlock anchor, Vector3D viewPosition, bool showPreview)
    {
        var component = Component;
        // A subassembly is copied whole
        var byGrid = selection.ByGridWithSubassemblies();
        if (component == null || byGrid.Count == 0)
            return false;

        if (anchor == null || !selection.Contains(anchor))
            anchor = Central(selection.Blocks.ToList());

        // One clipboard grid per source grid, so the game checks and merges the copy as a whole. Pieces that end up
        // loose are split off after the paste (Update). The anchor's grid goes first, the others are placed relative to it.
        var grids = byGrid.Keys.OrderByDescending(grid => grid == anchor.CubeGrid).ToList();
        var builders = grids.Select(grid => BuildPart(grid, byGrid[grid])).ToArray();

        var anchorGrid = anchor.CubeGrid;
        var anchorWorld = anchorGrid.GridIntegerToWorld(anchor.Position);
        Vector3 dragPointDelta = Vector3D.TransformNormal(anchorGrid.PositionComp.GetPosition() - anchorWorld, anchorGrid.PositionComp.WorldMatrixNormalizedInv);
        var dragDistance = (float)Vector3D.Distance(viewPosition, anchorWorld);

        component.DeactivateCopyPasteFloatingObject(clear: true);
        var clipboard = component.Clipboard;
        clipboard.SetGridFromBuilders(builders, dragPointDelta, dragDistance);
        if (showPreview)
        {
            clipboard.Activate();
            ActivateComponent(component);
        }

        return true;
    }

    /// <summary>Shows the paste preview of what was copied last, like the game's paste key.</summary>
    public static bool StartPaste()
    {
        var component = Component;
        if (component == null || IsPasting || !HasCopy)
            return false;

        return component.Paste();
    }

    public static void Cancel()
    {
        var component = Component;
        if (component == null || !IsPasting)
            return;

        DeactivateComponent(component);
    }

    /// <summary>
    /// The parts of the game's clipboard input that are safe in the editor: left click pastes, the rotation keys
    /// rotate, Ctrl + wheel moves the preview closer or further. Copy, cut and delete of the grid at the screen
    /// centre are left out. Returns false if a left click could not paste.
    /// </summary>
    public static bool HandleInput(bool mouseOverWorld)
    {
        var component = Component;
        if (component == null || !IsPasting)
            return true;

        var context = MySession.Static.ControlledEntity is MyCharacter ? MySession.Static.ControlledEntity.ControlContext : MyStringId.NullOrEmpty;
        var input = MyInput.Static;

        if (input.IsAnyCtrlKeyPressed() && input.DeltaMouseScrollWheelValue() != 0)
            HandleMouseScrollInput(component, context);

        HandleRotationInput(component, context);

        if (mouseOverWorld && input.IsNewLeftMousePressed())
        {
            // The grids the paste may merge into: the one the preview snapped to, and those it touches
            var clipboard = component.Clipboard;
            var targets = new List<MyCubeGrid>();
            if (HitEntity(clipboard) is MyCubeGrid hit)
                targets.Add(hit);
            targets.AddRange(TouchingGrids(clipboard) ?? new List<MyCubeGrid>());

            var before = ExistingGridIds();
            // A paste into empty space shows up as a new grid some frames later
            pasteSymmetric = pasteSkipped = 0;
            UndoHistory.Label("Paste {n}", NewGridWatchFrames, pasted => Pasted?.Invoke(new PasteResult(pasted, pasteSymmetric, pasteSkipped)), Landed);
            if (!HandleLeftMouseButton(component, context))
            {
                // Nothing is coming: the step's name must not go to the next change
                UndoHistory.Commit();
                return false;
            }

            PastedInto.Clear();
            PastedInto.AddRange(targets.Distinct());
            GridsBeforePaste.Clear();
            GridsBeforePaste.UnionWith(before);
            framesSincePaste = 0;
        }

        return true;
    }

    /// <summary>
    /// Call once per frame. After a paste, has the game check the grids it merged into or created for pieces that are
    /// not connected to the rest, which it splits off into their own grids, as it does after removing blocks. A copy
    /// of separate pieces then gives one grid per piece in empty space, and pieces that don't touch the grid they
    /// were pasted onto don't stay part of it.
    /// </summary>
    public static void Update()
    {
        if (framesSincePaste < 0)
            return;

        framesSincePaste++;

        if (framesSincePaste == MergeCheckDelayFrames)
        {
            foreach (var grid in PastedInto)
            {
                if (!grid.MarkedForClose && !grid.Closed)
                    grid.DetectDisconnectsAfterFrame();
            }

            PastedInto.Clear();
        }

        // New grids are created over a few frames, each is checked once when it shows up
        foreach (var entity in MyEntities.GetEntities())
        {
            if (entity is MyCubeGrid grid && !grid.IsPreview && !grid.MarkedForClose && grid.Physics != null && GridsBeforePaste.Add(grid.EntityId))
                grid.DetectDisconnectsAfterFrame();
        }

        if (framesSincePaste >= NewGridWatchFrames)
        {
            framesSincePaste = -1;
            GridsBeforePaste.Clear();
        }
    }

    /// <summary>Stops following the last paste, when the world unloads.</summary>
    public static void Forget()
    {
        framesSincePaste = -1;
        PastedInto.Clear();
        GridsBeforePaste.Clear();
    }

    private static List<long> ExistingGridIds()
    {
        var ids = new List<long>();
        foreach (var entity in MyEntities.GetEntities())
        {
            if (entity is MyCubeGrid grid)
                ids.Add(grid.EntityId);
        }

        return ids;
    }

    /// <summary>Once the paste has landed, in its undo step: it joins the opened subassembly, then gets its symmetric copies.</summary>
    private static void Landed(List<MySlimBlock> pasted)
    {
        SubassemblyScope.JoinPasted(pasted);
        AddSymmetricCopies(pasted);
    }

    /// <summary>
    /// In symmetry mode, a paste onto a grid gets its symmetric copies, in the paste's undo step. Copies that don't
    /// fit (the paste has landed already) are left out and counted.
    /// </summary>
    private static void AddSymmetricCopies(List<MySlimBlock> pasted)
    {
        var grid = pasted.FirstOrDefault()?.CubeGrid;
        if (grid == null || pasted.Any(block => block.CubeGrid != grid))
            return;

        foreach (var set in SymmetricCopies.Symmetric(grid, pasted))
        {
            var newMins = new Dictionary<Vector3I, Vector3I>();
            pasteSymmetric += SymmetricCopies.Add(grid, set, CellTransform.Identity, newMins, ref pasteSkipped).Count;
            SymmetricCopies.CopySubassemblies(grid, newMins);
        }
    }

    /// <summary>The grid's object builder with only the selected blocks.</summary>
    internal static MyObjectBuilder_CubeGrid BuildPart(MyCubeGrid grid, List<MySlimBlock> blocks)
    {
        var builder = (MyObjectBuilder_CubeGrid)grid.GetObjectBuilder(copy: true);

        // A fresh id, so the preview never collides with the source grid
        builder.EntityId = VRage.MyEntityIdentifier.AllocateId();
        var keep = new HashSet<Vector3I>(blocks.Select(block => block.Min));
        builder.CubeBlocks.RemoveAll(block => !keep.Contains(block.Min));

        if (builder.BlockGroups != null)
        {
            foreach (var group in builder.BlockGroups)
                group.Blocks.RemoveAll(position => !keep.Contains(position));
            builder.BlockGroups.RemoveAll(group => group.Blocks.Count == 0);
        }

        // Rebuilt by the game for the pasted blocks
        builder.ConveyorLines?.Clear();

        // Subassemblies, with only the members that are copied
        GridStorage.Write(builder, Subassemblies.Key, Subassemblies.TextWithin(grid, keep, SubassemblyScope.OpenIn(grid)));

        // A grid's rotation axis is in its own cells: a part of it pasted elsewhere doesn't keep it
        if (keep.Count < grid.BlocksCount)
            GridStorage.Write(builder, RotationalSymmetry.Key, null);

        // As the game's own copy does
        foreach (var block in builder.CubeBlocks)
        {
            if (block is MyObjectBuilder_LargeMissileTurret turret)
                turret.IsShooting = false;
        }

        builder.GridGeneralDamageModifier = 1f;
        builder.Immune = false;
        return builder;
    }

    /// <summary>The block nearest the centre of the blocks.</summary>
    private static MySlimBlock Central(List<MySlimBlock> blocks)
    {
        var center = Vector3D.Zero;
        foreach (var block in blocks)
            center += block.CubeGrid.GridIntegerToWorld(block.Position);
        center /= blocks.Count;

        return blocks.OrderBy(block => Vector3D.DistanceSquared(block.CubeGrid.GridIntegerToWorld(block.Position), center)).First();
    }
}
