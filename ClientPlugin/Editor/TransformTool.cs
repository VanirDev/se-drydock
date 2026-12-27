using System;
using System.Linq;
using ClientPlugin.UI;
using Sandbox.Game.Entities;
using Sandbox.ModAPI;
using VRage.Input;
using VRage.Utils;
using VRageMath;

namespace ClientPlugin.Editor;

public enum EditTool
{
    Select,
    Move,
    Rotate,
    Paint,
}

/// <summary>
/// The Select, Move and Rotate tools: the selection box whose faces grow and shrink the selection, the gizmo that
/// moves and turns it, and the move the gizmo makes. A move that ends somewhere free is applied on release; one that
/// ends blocked waits to be moved on or cancelled (Esc), and one with a warning (<see cref="PendingTransform.Warning"/>)
/// waits to be applied (Enter, or Apply) or cancelled.
/// <para>
/// A Ctrl + drag of the gizmo starts array mode instead: a see-through copy that the gizmo moves and turns, in either
/// tool, and further copies each moved and turned the same way from the one before (<see cref="ArrayBox"/>). Nothing
/// is applied until it is confirmed (Enter, or Confirm).
/// </para>
/// </summary>
public sealed class TransformTool
{
    private const int MaxObstructionOutlines = 200;

    private readonly Selection selection;
    private readonly Ui ui;
    private readonly Action<string, Color, int> showMessage;
    private readonly SelectionVolume volume;
    private readonly TransformGizmo gizmo = new TransformGizmo();
    private readonly ArrayBox arrayBox;

    // The move or copy waiting to be applied, and where the current gizmo drag started
    private PendingTransform move;
    private MatrixI dragBaseTransform;
    private BoundingBoxI dragBaseBounds;

    // The gizmo drag going on started the move or array, so letting go where it started drops it
    private bool startedByDrag;

    public TransformTool(Selection selection, Ui ui, Action<string, Color, int> showMessage, NonFunctionalFilter filter)
    {
        this.selection = selection;
        this.ui = ui;
        this.showMessage = showMessage;
        volume = new SelectionVolume(selection, filter);
        arrayBox = new ArrayBox(ui);
    }

    /// <summary>The array of copies in array mode, if one is being placed.</summary>
    private PendingCopy Array => move as PendingCopy;

    public EditTool Tool { get; private set; } = EditTool.Select;

    /// <summary>A handle is being dragged: the mouse belongs to this tool, also over the panels.</summary>
    public bool CapturesMouse => gizmo.IsDragging || volume.IsDragging;

    /// <summary>The cursor is over a handle, or one is being dragged.</summary>
    public bool IsOverHandle =>
        CapturesMouse || (IsGizmoShown && !gizmo.Hovered.IsNone) || (IsVolumeShown && volume.HoveredFace >= 0);

    private static bool IsBuilderActive => MyCubeBuilder.Static?.IsActivated == true;

    /// <summary>A block in hand or a paste preview has the mouse.</summary>
    private static bool IsMouseTaken => IsBuilderActive || CopyPaste.IsPasting;

    private bool IsGizmoShown => Tool is EditTool.Move or EditTool.Rotate && !IsMouseTaken && GizmoTarget(out _, out _);

    private bool IsVolumeShown => Tool == EditTool.Select && move == null && !IsMouseTaken && volume.IsVisible;

    /// <summary>Where the gizmo sits: on the moved blocks while a move waits, otherwise on the selection.</summary>
    private bool GizmoTarget(out MyCubeGrid grid, out BoundingBoxI box)
    {
        if (move != null)
        {
            grid = move.Grid;
            box = move.TargetBounds;
            return true;
        }

        return selection.TryGetBounds(out grid, out box);
    }

    private void ShowMessage(string text, Color color, int milliseconds = 2500) => showMessage(text, color, milliseconds);

    public void SetTool(EditTool value)
    {
        if (IsBuilderActive)
            BlockInHand.PutAway();
        CopyPaste.Cancel();

        // The handles belong to their tools: leaving Move and Rotate ends a gizmo drag and a waiting move or copy,
        // leaving Select ends a face drag
        if (Tool is EditTool.Move or EditTool.Rotate && value is not (EditTool.Move or EditTool.Rotate))
        {
            gizmo.EndDrag();
            DropMove();
        }

        if (value != EditTool.Select)
            volume.CancelDrag();

        Tool = value;
        gizmo.RotateMode = value == EditTool.Rotate;
    }

    #region Per frame

    /// <summary>Once per frame: follows the selection and the waiting move, and places the gizmo on them.</summary>
    public void Update()
    {
        volume.Update();

        if (move != null)
        {
            if (!move.IsAlive)
            {
                DropMove($"The blocks being {(Array != null ? "copied" : "moved")} were changed.", Color.OrangeRed);
            }
            else if (IsMouseTaken)
            {
                // Taking a block or pasting ends the move or copy. It is never applied without asking: a waiting one
                // is blocked, or a copy not moved yet.
                DropMove();
            }
            else
            {
                move.Update();
            }
        }

        if (GizmoTarget(out var grid, out var box))
        {
            var center = Vector3D.Transform(CellBox.LocalCenter(box, grid.GridSize), grid.WorldMatrix);
            gizmo.Place(center, grid.WorldMatrix, grid.GridSize, ui.Scale);
        }
    }

    /// <summary>Finds the handle under the cursor, before the mouse input is handled.</summary>
    public void UpdateHover(bool mouseInWorld)
    {
        var hasMouse = MyScreenSpace.TryGetCursorPositionPixels(out var mouse) && mouseInWorld;
        gizmo.UpdateHover(mouse, hasMouse && IsGizmoShown);
        volume.UpdateHover(mouse, hasMouse && IsVolumeShown, ui.Scale);
    }

    #endregion

    #region Input

    /// <summary>Esc: cancels a handle drag, then a waiting move. False if there was nothing to cancel.</summary>
    public bool TryCancel()
    {
        if (gizmo.IsDragging)
        {
            CancelGizmoDrag();
            return true;
        }

        if (volume.IsDragging)
        {
            volume.CancelDrag();
            return true;
        }

        if (move != null)
        {
            DropMove();
            return true;
        }

        return false;
    }

    /// <summary>Follows the handle being dragged, wherever the cursor is. False when no handle is being dragged.</summary>
    public bool ContinueDrag(IMyInput input)
    {
        if (gizmo.IsDragging)
        {
            ContinueGizmoDrag(input);
            return true;
        }

        if (volume.IsDragging)
        {
            if (!input.IsLeftMousePressed())
                volume.EndDrag();
            else if (TryGetCursorRay(out var ray))
                volume.UpdateDrag(ray);
            return true;
        }

        return false;
    }

    /// <summary>
    /// A left click in the world with nothing in hand: starts dragging the handle under the cursor. While a move
    /// waits, other clicks are refused. False leaves the click to selecting.
    /// </summary>
    public bool TryPress()
    {
        var hasRay = TryGetCursorRay(out var ray);
        if (hasRay && IsGizmoShown && !gizmo.Hovered.IsNone)
        {
            BeginGizmoDrag(ray);
            return true;
        }

        if (hasRay && IsVolumeShown && volume.HoveredFace >= 0 && volume.BeginDrag(ray))
            return true;

        if (move != null)
        {
            var waiting = Array != null ? "Confirm the array (Enter) or cancel it (Esc) first"
                : move is { CanApply: true, Warning: not null } ? "Apply the move (Enter) or cancel it (Esc) first"
                : "Move it somewhere free first, or cancel it (Esc)";
            ShowMessage(waiting, Color.OrangeRed);
            return true;
        }

        return false;
    }

    /// <summary>The tool keys: Q, E, R and B.</summary>
    public static bool IsToolKey(IMyInput input) =>
        !input.IsAnyCtrlKeyPressed() && !input.IsAnyAltKeyPressed() && ToolOfKey(input) != null;

    private static EditTool? ToolOfKey(IMyInput input)
    {
        if (input.IsNewKeyPressed(MyKeys.Q))
            return EditTool.Select;
        if (input.IsNewKeyPressed(MyKeys.E))
            return EditTool.Move;
        if (input.IsNewKeyPressed(MyKeys.R))
            return EditTool.Rotate;
        if (input.IsNewKeyPressed(MyKeys.B))
            return EditTool.Paint;
        return null;
    }

    /// <summary>
    /// Q, E, R and B pick the tool; in array mode Enter confirms and - and + change the count. True while a move
    /// waits: the other selection keys wait too.
    /// </summary>
    public bool HandleKeys(IMyInput input)
    {
        if (!input.IsAnyCtrlKeyPressed() && !input.IsAnyAltKeyPressed() && ToolOfKey(input) is { } tool)
            SetTool(tool);

        if (Array is { } array && !gizmo.IsDragging)
        {
            if (input.IsNewKeyPressed(MyKeys.Enter))
                ConfirmArray();
            else
                ArrayBox.HandleKeys(input, array);
        }
        else if (move is { CanApply: true, Warning: not null } && !gizmo.IsDragging && input.IsNewKeyPressed(MyKeys.Enter))
        {
            ApplyMove();
        }

        return move != null;
    }

    /// <summary>Adds the array's copies, when they can be added. What stops them shows above the array box.</summary>
    private void ConfirmArray()
    {
        if (Array is { CanApply: true })
            ApplyMove();
    }

    /// <summary>A move waits to be moved on or cancelled.</summary>
    public bool HasWaitingMove => move != null && !gizmo.IsDragging;

    /// <summary>Leaves everything as it is on the grid: drags end and a waiting move is dropped.</summary>
    public void Close()
    {
        gizmo.EndDrag();
        volume.Reset();
        CancelMove();
    }

    private static bool TryGetCursorRay(out RayD ray)
    {
        ray = default;
        return MyScreenSpace.TryGetCursorPositionPixels(out var cursor) && Screen3D.TryGetRay(cursor, out ray);
    }

    #endregion

    #region Moving

    private void BeginGizmoDrag(RayD ray)
    {
        if (!gizmo.BeginDrag(ray))
            return;

        // With Ctrl the gizmo starts an array of copies, leaving the blocks where they are
        startedByDrag = move == null;
        if (move == null)
        {
            var copy = MyInput.Static.IsAnyCtrlKeyPressed();
            move = copy ? PendingCopy.Start(selection.Symmetric()) : PendingMove.Start(selection.Symmetric());
            if (move == null)
            {
                gizmo.EndDrag();
                ShowMessage($"Select blocks on one grid to {(copy ? "copy" : "move")} them", Color.OrangeRed);
                return;
            }
        }

        dragBaseTransform = move.Transform;
        dragBaseBounds = move.TargetBounds;
    }

    private void ContinueGizmoDrag(IMyInput input)
    {
        if (move == null)
        {
            gizmo.EndDrag();
            return;
        }

        if (!input.IsLeftMousePressed())
        {
            gizmo.EndDrag();
            FinishGizmoDrag();
            return;
        }

        if (TryGetCursorRay(out var ray))
            move.SetTransform(CellTransform.Then(dragBaseTransform, gizmo.DragTransform(ray, dragBaseBounds)));
    }

    /// <summary>
    /// A move that ends somewhere free is applied right away, also when it leaves the grid in pieces (they split off
    /// when the editor closes, which asks first). A blocked move waits, so it can be moved on from there or cancelled.
    /// An array always waits to be confirmed. Letting go where the drag that started it started drops it.
    /// </summary>
    private void FinishGizmoDrag()
    {
        // Let go where it started: a drag that made the move or a plain move is dropped, an array waits for more
        if (move?.Outcome == MoveOutcome.Unchanged && (startedByDrag || Array == null))
        {
            CancelMove();
            return;
        }

        if (Array != null)
        {
            if (startedByDrag)
                ShowMessage("Array mode: set the number of copies below. Enter adds them, Esc cancels", Theme.Accent, 4000);
            return;
        }

        switch (move?.Outcome)
        {
            case null:
                return;
            case MoveOutcome.Free:
            case MoveOutcome.Splits:
            case MoveOutcome.LosesBlocks:
                if (move.Warning != null)
                    ShowMessage("Enter applies the move, Esc cancels it", Theme.Accent, 4000);
                else
                    ApplyMove();
                break;
            case MoveOutcome.Refused:
                if (startedByDrag)
                    ShowMessage("Drag or turn it on to finish the move. Esc cancels", Theme.Accent, 4000);
                break;
            default:
                if (startedByDrag)
                    ShowMessage("Drag it somewhere free to finish the move. Esc cancels", Theme.Accent, 4000);
                break;
        }
    }

    private void CancelGizmoDrag()
    {
        gizmo.EndDrag();
        if (move == null)
            return;

        move.SetTransform(dragBaseTransform);
        if (move.Outcome == MoveOutcome.Unchanged && startedByDrag)
            CancelMove();
    }

    private void ApplyMove()
    {
        if (move == null)
            return;

        if (!move.CanApply)
        {
            ShowMessage($"Can't apply: {move.Status}", move.Color);
            return;
        }

        var warn = move.Outcome is MoveOutcome.Splits or MoveOutcome.LosesBlocks;
        var blocks = move.Apply(out var message);
        move = null;

        // The selection box and the gizmo follow the blocks, or go to the copy
        if (blocks == null)
        {
            selection.Touch();
            ShowMessage(message ?? "The blocks could not be moved", Color.OrangeRed);
            return;
        }

        using (UndoHistory.OperationSelection())
            selection.Set(blocks);
        ShowMessage(message, warn ? Theme.Warning : Theme.Accent, warn ? 4000 : 2500);
    }

    /// <summary>
    /// Drops the waiting move or copy, ending a gizmo drag on it, and says so: its cancelled message, after
    /// <paramref name="reason"/> if one is given. Does nothing without one.
    /// </summary>
    private void DropMove(string reason = null, Color? color = null)
    {
        if (move == null)
            return;

        var cancelled = move.CancelledMessage;
        gizmo.EndDrag();
        CancelMove();
        ShowMessage(reason == null ? cancelled : $"{reason} {cancelled}", color ?? Theme.Accent);
    }

    /// <summary>Drops the waiting move or copy without a message.</summary>
    private void CancelMove()
    {
        move?.Dispose();
        move = null;
    }

    #endregion

    #region Drawing

    /// <summary>What goes under the outlines of the selection: the selection volume's box.</summary>
    public void DrawUnder(ScreenLines lines)
    {
        if (IsVolumeShown)
            volume.DrawBox(lines);
        if (move != null)
        {
            DrawMoveTarget(lines);
            move.DrawCore(lines);
        }
    }

    /// <summary>The handles in the world, and where a waiting move puts the blocks.</summary>
    public void Draw()
    {
        if (IsVolumeShown)
            volume.Draw(ui);

        if (IsGizmoShown)
            gizmo.Draw(ui);
    }

    /// <summary>Box around where the blocks go, in the colour of what applying would do, and the blocks in the way.</summary>
    private void DrawMoveTarget(ScreenLines lines)
    {
        if (move.Outcome == MoveOutcome.Unchanged)
            return;

        var grid = move.Grid;
        Overlay.DrawBox(lines, grid, grid.WorldMatrix, CellBox.ToLocal(move.TargetBounds, grid.GridSize), move.Color);
        foreach (var repeat in move.RepeatTargets())
            Overlay.DrawBox(lines, grid, grid.WorldMatrix, CellBox.ToLocal(repeat, grid.GridSize), move.Color * 0.8f);
        foreach (var symmetric in move.SymmetricTargets())
            Overlay.DrawBox(lines, grid, grid.WorldMatrix, CellBox.ToLocal(symmetric, grid.GridSize), move.Color * 0.6f);

        Overlay.DrawObstructions(lines, move.Obstructions.Take(MaxObstructionOutlines));
    }

    /// <summary>
    /// While a move or an array waits: its box (<see cref="ArrayBox"/> in array mode), with the bottom centre at
    /// <paramref name="bottomCenter"/>, and above it what stops it or what applying it would cost. Returns where what
    /// goes above them ends: <paramref name="gap"/> above the top one, or <paramref name="bottomCenter"/> without a box.
    /// </summary>
    public float DrawWaitingBox(Vector2 bottomCenter, float gap)
    {
        var pending = move;
        if (pending == null || (Array == null && gizmo.IsDragging))
            return bottomCenter.Y;

        var top = pending is PendingCopy array
            ? arrayBox.Draw(array, bottomCenter, ConfirmArray, () => TryCancel())
            : DrawMoveBox(pending, bottomCenter);

        // Confirm and Cancel in the box end it while it is drawn. A drag starts where it started, which is nothing to
        // warn about yet.
        var unchangedInDrag = pending.Outcome == MoveOutcome.Unchanged && gizmo.IsDragging;
        if (move == pending && pending.CanApply && pending.Warning != null)
            top = MessageBar.DrawLine(ui, pending.Warning, Theme.Warning, new Vector2(bottomCenter.X, top - gap));
        else if (move == pending && pending.Outcome != MoveOutcome.Free && !unchangedInDrag)
            top = MessageBar.DrawLine(ui, pending.Status, pending.Color, new Vector2(bottomCenter.X, top - gap));

        return top - gap;
    }

    /// <summary>
    /// A move waiting to be dragged on, or to be applied after its warning: Apply when it can be, and Cancel, with the
    /// bottom centre at <paramref name="bottomCenter"/>. Returns its top.
    /// </summary>
    private float DrawMoveBox(PendingTransform pending, Vector2 bottomCenter)
    {
        var padding = ui.Px(4);
        var rowHeight = ui.Px(26);
        var label = "Move";
        var labelWidth = ui.MeasureText(label).X;
        var cancelWidth = ui.ToolButtonWidth("Cancel");
        var canApply = pending.CanApply && pending.Warning != null;
        var applyWidth = canApply ? ui.ToolButtonWidth("Apply") + ui.Px(4) : 0;
        var width = 2 * padding + ui.Px(10) + labelWidth + ui.Px(16) + applyWidth + cancelWidth;
        var height = rowHeight + 2 * padding;
        var rect = new RectangleF(bottomCenter.X - width / 2, bottomCenter.Y - height, width, height);
        ui.Panel(rect);
        ui.Fill(new RectangleF(rect.X, rect.Y, ui.Px(2), rect.Height), pending.Color);
        ui.Label(new Vector2(rect.X + padding + ui.Px(10), rect.Center.Y), label, Theme.TextBright, MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_CENTER);

        var x = rect.Right - padding - cancelWidth;
        if (ui.ToolButton(new RectangleF(x, rect.Y + padding, cancelWidth, rowHeight), "Cancel", hint: "Put the blocks back (Esc)"))
            TryCancel();
        if (canApply && ui.ToolButton(new RectangleF(x - applyWidth, rect.Y + padding, applyWidth - ui.Px(4), rowHeight), "Apply", hint: "Move the blocks (Enter)"))
            ApplyMove();

        return rect.Y;
    }

    #endregion
}
