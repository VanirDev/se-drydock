using System;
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
/// ends blocked waits to be moved on or cancelled (Esc).
/// </summary>
public sealed class TransformTool
{
    private const int MaxObstructionOutlines = 200;

    private readonly Selection selection;
    private readonly Ui ui;
    private readonly Action<string, Color, int> showMessage;
    private readonly SelectionVolume volume;
    private readonly TransformGizmo gizmo = new TransformGizmo();

    // The move or copy waiting to be applied, and where the current gizmo drag started
    private PendingTransform move;
    private MatrixI dragBaseTransform;
    private BoundingBoxI dragBaseBounds;

    public TransformTool(Selection selection, Ui ui, Action<string, Color, int> showMessage)
    {
        this.selection = selection;
        this.ui = ui;
        this.showMessage = showMessage;
        volume = new SelectionVolume(selection);
    }

    public EditTool Tool { get; private set; } = EditTool.Select;

    /// <summary>A handle is being dragged: the mouse belongs to this tool, also over the panels.</summary>
    public bool CapturesMouse => gizmo.IsDragging || volume.IsDragging;

    /// <summary>The cursor is over a handle, or one is being dragged.</summary>
    public bool IsOverHandle =>
        CapturesMouse || (IsGizmoShown && !gizmo.Hovered.IsNone) || (IsVolumeShown && volume.HoveredFace >= 0);

    /// <summary>For the status bar: the mouse and key controls of the tool.</summary>
    public string Hints => Tool switch
    {
        EditTool.Move => "Drag an arrow: move along an axis   Drag a square: move in a plane   Esc: cancel   MMB: orbit   Wheel: zoom",
        EditTool.Rotate => "Drag a ring: turn in quarter turns   Esc: cancel   MMB: orbit   Wheel: zoom",
        _ => "LMB: select   Shift / Ctrl: add / toggle   Drag: box   Drag a face handle: grow / shrink   Del: remove   MMB: orbit   Wheel: zoom",
    };

    /// <summary>For the status bar: the move in progress, null when there is none.</summary>
    public string Status
    {
        get
        {
            if (move == null)
                return null;

            var offset = move.TargetBounds.Min - move.Bounds.Min;
            return $"{move.Verb} {Counts.Blocks(move.Blocks.Count)}{SymmetricText}   offset ({offset.X}, {offset.Y}, {offset.Z})   {move.Status}";
        }
    }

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

    private string SymmetricText => move != null && move.SymmetricCount > 0 ? $" (+{move.SymmetricCount} symmetric)" : "";

    /// <summary>
    /// Starts placing a copy of the selection: a see-through copy on top of it, with the Move tool's gizmo to drag
    /// it somewhere free. It is added where it is let go once nothing is in the way. False if the selection isn't
    /// on one grid.
    /// </summary>
    public bool StartCopy()
    {
        gizmo.EndDrag();
        volume.CancelDrag();
        CancelMove();

        var copy = PendingCopy.Start(selection.Symmetric());
        if (copy == null)
            return false;

        move = copy;
        if (Tool is not (EditTool.Move or EditTool.Rotate))
            SetTool(EditTool.Move);
        return true;
    }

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
            CancelMove();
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
                gizmo.EndDrag();
                CancelMove();
                ShowMessage($"The blocks changed under it. {move.CancelledMessage}", Color.OrangeRed);
            }
            else if (IsMouseTaken)
            {
                // Taking a block or pasting ends the move or copy. It is never applied without asking: a waiting one
                // is blocked, or a copy not moved yet.
                var cancelled = move.CancelledMessage;
                gizmo.EndDrag();
                CancelMove();
                ShowMessage(cancelled, Theme.Accent);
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
            var cancelled = move.CancelledMessage;
            CancelMove();
            ShowMessage(cancelled, Theme.Accent);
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
            ShowMessage("Move it somewhere free first, or cancel it (Esc)", Color.OrangeRed);
            return true;
        }

        return false;
    }

    /// <summary>Q, W and E pick the tool. True while a move waits: the other selection keys wait too.</summary>
    public bool HandleKeys(IMyInput input)
    {
        if (!input.IsAnyCtrlKeyPressed() && !input.IsAnyAltKeyPressed())
        {
            if (input.IsNewKeyPressed(MyKeys.Q))
                SetTool(EditTool.Select);
            else if (input.IsNewKeyPressed(MyKeys.W))
                SetTool(EditTool.Move);
            else if (input.IsNewKeyPressed(MyKeys.E))
                SetTool(EditTool.Rotate);
            else if (input.IsNewKeyPressed(MyKeys.B))
                SetTool(EditTool.Paint);
        }

        return move != null;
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

        if (move == null)
        {
            move = PendingMove.Start(selection.Symmetric());
            if (move == null)
            {
                gizmo.EndDrag();
                ShowMessage("Select blocks on one grid to move them", Color.OrangeRed);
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
    /// </summary>
    private void FinishGizmoDrag()
    {
        switch (move?.Outcome)
        {
            case null:
                return;
            case MoveOutcome.Unchanged when move.DropWhenUnchanged:
                CancelMove();
                break;
            case MoveOutcome.Free:
            case MoveOutcome.Splits:
            case MoveOutcome.LosesBlocks:
                ApplyMove();
                break;
            default:
                ShowMessage($"{move.Status}: drag it on, or Esc to cancel", move.Color, 4000);
                break;
        }
    }

    private void CancelGizmoDrag()
    {
        gizmo.EndDrag();
        if (move == null)
            return;

        move.SetTransform(dragBaseTransform);
        if (move.Outcome == MoveOutcome.Unchanged && move.DropWhenUnchanged)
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

        // The selection box and the gizmo follow the blocks (or go to the copy, which a following drag moves)
        if (blocks == null)
        {
            selection.Touch();
            ShowMessage(message ?? "The blocks could not be moved", Color.OrangeRed);
            return;
        }

        selection.Set(blocks);
        ShowMessage(message, warn ? Theme.Warning : Theme.Accent, warn ? 4000 : 2500);
    }

    private void CancelMove()
    {
        move?.Dispose();
        move = null;
    }

    #endregion

    #region Drawing

    /// <summary>The handles in the world, and where a waiting move puts the blocks.</summary>
    public void Draw()
    {
        if (move != null)
            DrawMoveTarget();

        if (IsVolumeShown)
            volume.Draw(ui);

        if (IsGizmoShown)
            gizmo.Draw(ui);
    }

    /// <summary>Box around where the blocks go, in the colour of what applying would do, and the blocks in the way.</summary>
    private void DrawMoveTarget()
    {
        if (move.Outcome == MoveOutcome.Unchanged)
            return;

        var grid = move.Grid;
        Screen3D.Box(ui, grid.WorldMatrix, CellBox.ToLocal(move.TargetBounds, grid.GridSize), move.Color, Math.Max(1f, 1.5f * ui.Scale));
        foreach (var symmetric in move.SymmetricTargets())
            Screen3D.Box(ui, grid.WorldMatrix, CellBox.ToLocal(symmetric, grid.GridSize), move.Color * 0.6f, Math.Max(1f, 1.2f * ui.Scale));

        var shown = 0;
        foreach (var block in move.Obstructions)
        {
            Overlay.DrawObstruction(block);
            if (++shown >= MaxObstructionOutlines)
                break;
        }
    }

    /// <summary>While a (blocked) move waits: what is in the way, with Cancel, centred below <paramref name="top"/>.</summary>
    public void DrawMoveBar(float top)
    {
        if (move == null || gizmo.IsDragging)
            return;

        var text = $"{move.Verb} {Counts.Blocks(move.Blocks.Count)}{SymmetricText}: {move.Status}";
        var padding = ui.Px(8);
        var rowHeight = ui.Px(28);
        var gap = ui.Px(6);
        var cancelWidth = ui.ButtonWidth("Cancel");
        var textWidth = ui.MeasureText(text).X;
        var width = 2 * padding + textWidth + ui.Px(16) + cancelWidth;
        var rect = new RectangleF(ui.Screen.Center.X - width / 2, top, width, rowHeight + 2 * padding);
        ui.Panel(rect, Theme.Menu);
        ui.Label(new Vector2(rect.X + padding, rect.Center.Y), text, move.Color, MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_CENTER);

        var x = rect.X + padding + textWidth + ui.Px(16);
        if (ui.Button(new RectangleF(x, rect.Y + padding, cancelWidth, rowHeight), "Cancel", hint: "Leave everything as it is (Esc)"))
            TryCancel();
    }

    #endregion
}
