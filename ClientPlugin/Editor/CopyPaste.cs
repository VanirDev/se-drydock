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

    // Grids a paste merged into, checked for loose pieces once the pasted blocks are in
    private const int DisconnectCheckDelayFrames = 10;
    private static readonly List<MyCubeGrid> PastedInto = new List<MyCubeGrid>();
    private static int disconnectCheckIn;

    private static MyClipboardComponent Component => MyClipboardComponent.Static;

    /// <summary>The paste preview is showing.</summary>
    public static bool IsPasting => Component?.Clipboard?.IsActive == true;

    public static bool HasCopy => Component?.Clipboard?.HasCopiedGrids() == true;

    /// <summary>
    /// Copies the selected blocks, one grid per grid they are on, and shows the paste preview.
    /// The preview hangs from <paramref name="anchor"/>, which should be a selected block.
    /// </summary>
    public static bool Copy(Selection selection, MySlimBlock anchor, Vector3D viewPosition)
    {
        var component = Component;
        var byGrid = selection.ByGrid();
        if (component == null || byGrid.Count == 0)
            return false;

        if (anchor == null || !selection.Contains(anchor))
            anchor = Central(selection.Blocks.ToList());

        // Each connected piece is its own grid, so a paste into empty space doesn't make a grid of loose pieces.
        // The anchor's piece goes first, the clipboard places the others relative to it.
        var pieces = byGrid.SelectMany(pair => Pieces(pair.Value)).ToList();
        pieces = pieces.OrderByDescending(piece => piece.Contains(anchor)).ToList();
        var builders = pieces.Select(piece => BuildPart(piece[0].CubeGrid, piece)).ToArray();

        var anchorGrid = anchor.CubeGrid;
        var anchorWorld = anchorGrid.GridIntegerToWorld(anchor.Position);
        Vector3 dragPointDelta = Vector3D.TransformNormal(anchorGrid.PositionComp.GetPosition() - anchorWorld, anchorGrid.PositionComp.WorldMatrixNormalizedInv);
        var dragDistance = (float)Vector3D.Distance(viewPosition, anchorWorld);

        component.DeactivateCopyPasteFloatingObject(clear: true);
        var clipboard = component.Clipboard;
        clipboard.SetGridFromBuilders(builders, dragPointDelta, dragDistance);
        clipboard.Activate();
        ActivateComponent(component);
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

            if (!HandleLeftMouseButton(component, context))
                return false;

            PastedInto.AddRange(targets.Distinct());
            disconnectCheckIn = DisconnectCheckDelayFrames;
        }

        return true;
    }

    /// <summary>
    /// Call once per frame. A few frames after a paste merged blocks into a grid, has the game check that grid for
    /// pieces that are not connected to the rest, which it splits off into their own grids, as after removing blocks.
    /// </summary>
    public static void Update()
    {
        if (PastedInto.Count == 0 || --disconnectCheckIn > 0)
            return;

        foreach (var grid in PastedInto)
        {
            if (!grid.MarkedForClose && !grid.Closed)
                grid.DetectDisconnectsAfterFrame();
        }

        PastedInto.Clear();
    }

    /// <summary>The blocks split into groups that are connected to each other (the game's block neighbours).</summary>
    private static List<List<MySlimBlock>> Pieces(List<MySlimBlock> blocks)
    {
        var remaining = new HashSet<MySlimBlock>(blocks);
        var pieces = new List<List<MySlimBlock>>();
        var stack = new Stack<MySlimBlock>();
        while (remaining.Count > 0)
        {
            var piece = new List<MySlimBlock>();
            var first = remaining.First();
            remaining.Remove(first);
            stack.Push(first);
            while (stack.Count > 0)
            {
                var block = stack.Pop();
                piece.Add(block);
                foreach (var neighbour in block.Neighbours)
                {
                    if (remaining.Remove(neighbour))
                        stack.Push(neighbour);
                }
            }

            pieces.Add(piece);
        }

        return pieces;
    }

    /// <summary>The grid's object builder with only the selected blocks.</summary>
    private static MyObjectBuilder_CubeGrid BuildPart(MyCubeGrid grid, List<MySlimBlock> blocks)
    {
        var builder = (MyObjectBuilder_CubeGrid)grid.GetObjectBuilder(copy: true);

        // Pieces of one grid would all carry that grid's id, and the clipboard's preview grids need distinct ones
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
