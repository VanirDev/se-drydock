using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using ClientPlugin.UI;
using Sandbox.Definitions;
using Sandbox.Engine.Physics;
using Sandbox.Engine.Utils;
using Sandbox.Game;
using Sandbox.Game.Entities;
using Sandbox.Game.Multiplayer;
using Sandbox.Game.SessionComponents;
using Sandbox.Game.World;
using Sandbox.Graphics.GUI;
using Sandbox.ModAPI;
using VRage;
using VRage.Game;
using VRage.Game.Entity;
using VRage.Game.Utils;
using VRage.Input;
using VRage.Utils;
using VRageMath;

namespace ClientPlugin.Editor;

/// <summary>
/// The editor itself: a full screen mod screen that owns keyboard and mouse input while open,
/// drives the spectator camera as a CAD-style orbit camera and draws the editor UI.
/// Building goes through the game's own block builder, aimed with the mouse instead of the crosshair.
/// </summary>
public sealed class ShipyardScreen : MyModScreen
{
    private const double TargetSearchRange = 1000;

    private readonly OrbitCamera camera = new OrbitCamera();
    private readonly BlockPicker picker = new BlockPicker();
    private readonly Ui ui = new Ui();
    private readonly MouseRayPlacementProvider placement = new MouseRayPlacementProvider();
    private readonly ToolbarStrip toolbar;
    private readonly Selection selection = new Selection();
    private readonly SelectTool selectTool;
    private readonly PropertiesPanel properties;
    private readonly SelectionVolume volume;
    private readonly TransformGizmo gizmo = new TransformGizmo();

    // Moving and turning the selection: the tool, the move waiting to be applied, and where the current gizmo drag started
    private EditTool tool = EditTool.Select;
    private PendingMove move;
    private MatrixI dragBaseTransform;
    private BoundingBoxI dragBaseBounds;

    private PalettePanel palette;
    private MyCubeGrid target;
    private float previousIntersectionDistance;
    private bool placerWasInHand;

    // The game's HUD notifications are not drawn under the editor, so it shows its own messages
    private const int VariantPaneMilliseconds = 2500;
    private int variantPaneUntil;

    private string message;
    private Color messageColor;
    private int messageUntil;

    private MyCameraControllerEnum previousCameraMode;
    private MatrixD previousSpectatorView;

    private DragMode drag;
    private Vector2 dragAnchor;

    // The toolbar's dropdown menus, and where their buttons were drawn. A click that closes a menu does nothing else.
    private Menu openMenu;
    private bool menuClosedThisFrame;
    private RectangleF viewMenuButton;
    private RectangleF sceneMenuButton;

    private enum Menu
    {
        None,
        View,
        Scene,
    }

    private enum EditTool
    {
        Select,
        Move,
        Rotate,
    }

    private enum DragMode
    {
        None,
        Orbit,
        Pan,
    }

    public ShipyardScreen()
        : base("Shipyard")
    {
        toolbar = new ToolbarStrip(text => ShowMessage(text, Color.OrangeRed));
        selectTool = new SelectTool(selection);
        properties = new PropertiesPanel(selection);
        volume = new SelectionVolume(selection);
        properties.DeleteRequested += RequestDelete;
        properties.PaintRequested += PaintSelection;
        properties.CopyRequested += () => CopySelection();
        DrawMouseCursor = true;
        CloseOnEscape = true;
        SkipTransition = true;
        EnabledBackgroundFade = false;
        PausesGameInSinglePlayer = false;
    }

    #region Lifecycle

    protected override void OnOpened()
    {
        var session = MySession.Static;
        previousCameraMode = session.GetCameraControllerEnum();
        previousSpectatorView = MySpectator.Static.GetViewMatrix();
        ShipyardController.CameraBeforeEditor = (previousCameraMode, previousSpectatorView);

        // Third person movement leaves a pending "save camera settings" request that is only processed while
        // the camera is not first person. The editor's camera would process it and store third person for the
        // character, so the next load would start in third person. In first person nothing should be stored.
        if (previousCameraMode == MyCameraControllerEnum.Entity)
            ThirdPersonSaveSettingsPending(MyThirdPersonSpectator.Static) = false;

        var gameCamera = MySector.MainCamera;
        var cameraPosition = gameCamera?.Position ?? Vector3D.Zero;

        target = FindTargetGrid();
        if (target != null)
        {
            camera.SetFrame(target.WorldMatrix);
            camera.Pivot = target.PositionComp.WorldAABB.Center;
            camera.LookFrom(cameraPosition);
            camera.FrameBox(target.PositionComp.WorldAABB, VerticalFov);
        }
        else
        {
            var view = gameCamera?.WorldMatrix ?? MatrixD.Identity;
            camera.SetFrame(view);
            camera.Pivot = cameraPosition + view.Forward * 20;
            camera.LookFrom(cameraPosition);
        }

        // The chosen up direction, keeping the view the editor opened with
        camera.SetUp(Config.Current.CameraUp);
        MySector.ResetEyeAdaptation = true;

        session.SetCameraController(MyCameraControllerEnum.Spectator, null, camera.Position);
        camera.Apply(MySpectator.Static);

        previousIntersectionDistance = MyBlockBuilderBase.IntersectionDistance;
        placerWasInHand = BlockInHand.IsPlacerEquipped;
        UpdateRay();
        MyBlockBuilderBase.PlacementProvider = placement;

        palette = new PalettePanel(BlockCatalog.Load());
        palette.BlockPicked += PickTile;

        toolbar.Open();
    }

    protected override void OnClosed(bool isUnloading)
    {
        EndDrag();
        picker.Clear();
        selectTool.Cancel();
        gizmo.EndDrag();
        volume.Reset();
        CancelMove();
        selection.Clear();
        CopyPaste.Cancel();
        toolbar.Close();
        ShipyardController.HideBuilderGhost = false;
        ShipyardController.CameraBeforeEditor = null;
        openMenu = Menu.None;
        Scene.LightDirection = null;
        MySector.ResetEyeAdaptation = true;

        // Scene and camera choices made in the editor are kept
        try
        {
            Settings.ConfigStorage.Save(Config.Current);
        }
        catch (Exception e)
        {
            MyLog.Default.WriteLine($"{Plugin.Name}: could not save the settings: {e}");
        }

        if (!isUnloading)
        {
            // Leave the character's hand as it was before the editor opened: a block that was in hand stays in
            // hand (the builder goes back to crosshair aiming below), otherwise the hand is emptied
            if (!placerWasInHand)
                BlockInHand.PutAway();
        }

        // Back to crosshair aiming
        MyBlockBuilderBase.PlacementProvider = null;
        MyBlockBuilderBase.IntersectionDistance = previousIntersectionDistance;

        if (isUnloading)
            return;

        var session = MySession.Static;
        if (session == null)
            return;

        var controlled = session.ControlledEntity?.Entity;
        if (previousCameraMode == MyCameraControllerEnum.Entity && controlled != null)
        {
            session.SetCameraController(MyCameraControllerEnum.Entity, controlled);

            // The per-entity camera setting the game saves with the world, in case anything stored third person meanwhile
            session.SaveControlledEntityCameraSettings(isFirstPerson: true);
        }
        else if (previousCameraMode == MyCameraControllerEnum.ThirdPersonSpectator && controlled != null)
        {
            session.SetCameraController(MyCameraControllerEnum.ThirdPersonSpectator, controlled);
        }
        else
        {
            session.SetCameraController(MyCameraControllerEnum.Spectator);
        }

        // Put the spectator back where it was in every mode, so it doesn't start from the editor's view later
        MySpectator.Static.SetViewMatrix(previousSpectatorView);
    }

    protected override void OnUpdate(bool hasFocus)
    {
        if (target != null && target.MarkedForClose)
            target = null;

        selection.Prune();
        CopyPaste.Update();
        volume.Update();
        UpdateMove();

        // Taking a block from the toolbar ends pasting, like in the game
        if (CopyPaste.IsPasting && Builder?.IsActivated == true)
            CopyPaste.Cancel();

        // Write the camera every frame, nothing else moves the spectator while the editor is open
        camera.Apply(MySpectator.Static);

        // The light of the scene settings follows the camera's frame (and its yaw when set to follow the camera)
        Scene.LightDirection = Config.Current.CustomLight ? Scene.ComputeLightDirection(camera, Config.Current) : null;

        // The builder falls back to crosshair aiming whenever it is deactivated
        if (MyBlockBuilderBase.PlacementProvider != placement)
            MyBlockBuilderBase.PlacementProvider = placement;

        // Where a block floats when the cursor is over empty space: at the pivot's depth,
        // or just behind the surface under the cursor so the builder's cell raycasts reach it
        var distance = picker.Grid != null
            ? Vector3D.Distance(placement.RayStart, picker.HitPosition) + 3 * picker.Grid.GridSize
            : camera.Distance;
        MyBlockBuilderBase.IntersectionDistance = (float)Math.Max(distance, 2.0);
    }

    protected override bool OnCancelling()
    {
        // Esc steps back one level: close a menu, cancel a box selection, leave the text box, stop placing, clear the
        // selection, then close the editor
        if (openMenu != Menu.None)
        {
            openMenu = Menu.None;
            return false;
        }

        if (selectTool.IsActive)
        {
            selectTool.Cancel();
            return false;
        }

        if (gizmo.IsDragging)
        {
            CancelGizmoDrag();
            return false;
        }

        if (volume.IsDragging)
        {
            volume.CancelDrag();
            return false;
        }

        if (move != null)
        {
            CancelMove();
            ShowMessage("Move cancelled", Theme.Accent);
            return false;
        }

        if (CopyPaste.IsPasting)
        {
            CopyPaste.Cancel();
            return false;
        }

        if (ui.KeyboardCaptured)
        {
            ui.ClearFocus();
            return false;
        }

        if (Builder?.IsActivated == true)
        {
            BlockInHand.PutAway();
            return false;
        }

        if (!selection.IsEmpty)
        {
            selection.Clear();
            return false;
        }

        return true;
    }

    #endregion

    #region Input

    protected override void OnHandleInput()
    {
        // The editor hotkey is handled by ShipyardController, both for opening and closing
        var input = MyInput.Static;
        menuClosedThisFrame = false;
        UpdateRay();
        HandleMouse(input);

        if (CopyPaste.IsPasting && !ui.KeyboardCaptured && !CopyPaste.HandleInput(IsMouseOverWorld))
            ShowMessage("The copy can't be pasted here", Color.OrangeRed);

        if (!ui.KeyboardCaptured)
        {
            HandleViewKeys(input);
            HandleSelectionKeys(input);
            toolbar.HandleKeys(input);
        }

        if (CanForwardToBuilder(input))
            Builder?.HandleGameInput();

        // Apply right away, so this frame already renders the new view
        camera.Apply(MySpectator.Static);
    }

    /// <summary>
    /// The game's builder reads its controls straight from the input state: left click places,
    /// right click removes, Ctrl + drag fills lines, the rotation keys rotate, and so on.
    /// It only gets input while the mouse is over the world and nothing else claimed it.
    /// </summary>
    private bool CanForwardToBuilder(IMyInput input)
    {
        return IsMouseOverWorld
               && openMenu == Menu.None
               && !menuClosedThisFrame
               && !selectTool.IsActive
               && !gizmo.IsDragging
               && !volume.IsDragging
               && !CopyPaste.IsPasting
               && !ui.KeyboardCaptured
               && !input.IsMiddleMousePressed()
               && !input.IsNewKeyPressed(MyKeys.Escape)
               // The wheel zooms the camera, the builder would also cycle block variants with it
               && input.DeltaMouseScrollWheelValue() == 0;
    }

    private bool IsMouseOverWorld => drag == DragMode.None && !ui.MouseOverUi;

    private void UpdateRay()
    {
        if (drag != DragMode.None || !MyScreenSpace.TryGetCursorPositionPixels(out var cursor))
            return;

        if (BlockPicker.TryGetRay(cursor, out var from, out var to))
            placement.SetRay(from, Vector3D.Normalize(to - from));
    }

    private void HandleMouse(IMyInput input)
    {
        if (drag != DragMode.None)
        {
            if (!input.IsMiddleMousePressed())
            {
                EndDrag();
                return;
            }

            ContinueDrag(input);
            return;
        }

        // A click or box selection in progress follows the mouse anywhere, also over the panels
        if (selectTool.IsActive)
        {
            if (Builder?.IsActivated == true || !TryGetCursor(out var held))
            {
                selectTool.Cancel();
            }
            else
            {
                var clicked = selectTool.Update(input, held, SelectableGrids);
                if (clicked != null)
                    target = clicked.CubeGrid;
            }

            return;
        }

        // Handle drags follow the mouse anywhere, also over the panels
        if (gizmo.IsDragging)
        {
            ContinueGizmoDrag(input);
            return;
        }

        if (volume.IsDragging)
        {
            if (!input.IsLeftMousePressed())
                volume.EndDrag();
            else if (TryGetCursorRay(out var volumeRay))
                volume.UpdateDrag(volumeRay);
            return;
        }

        // Ctrl + wheel steps through the variants of the block in hand wherever the cursor is, including over
        // the variant pane, which can be clicked and so counts as UI
        var wheel = Ui.WheelNotches;
        if (wheel != 0 && input.IsAnyCtrlKeyPressed() && Builder?.IsActivated == true)
        {
            CycleVariant(wheel > 0 ? -1 : 1);
            variantPaneUntil = Now + VariantPaneMilliseconds;
            return;
        }

        // Ctrl + wheel moves the paste preview closer or further (CopyPaste.HandleInput)
        if (wheel != 0 && input.IsAnyCtrlKeyPressed() && CopyPaste.IsPasting)
            return;

        if (ui.MouseOverUi)
            return;

        if (input.IsNewMiddleMousePressed())
        {
            BeginDrag(input, input.IsAnyShiftKeyPressed() ? DragMode.Pan : DragMode.Orbit);
            return;
        }

        // A click in the world while a menu is open only closes the menu
        if (openMenu != Menu.None && (input.IsNewLeftMousePressed() || input.IsNewRightMousePressed()))
        {
            openMenu = Menu.None;
            menuClosedThisFrame = true;
            return;
        }

        // With nothing in hand the left button drags a handle under the cursor, or selects
        if (input.IsNewLeftMousePressed() && Builder?.IsActivated != true && !CopyPaste.IsPasting && !ui.IsDragging && TryGetCursor(out var cursor))
        {
            if (IsGizmoShown && gizmo.Hovered != TransformGizmo.Handle.None && TryGetCursorRay(out var ray))
            {
                BeginGizmoDrag(ray);
                return;
            }

            if (IsVolumeShown && volume.HoveredFace >= 0 && TryGetCursorRay(out var faceRay) && volume.BeginDrag(faceRay))
                return;

            if (move != null)
            {
                ShowMessage("Apply the move first (Enter), or cancel it (Esc)", Color.OrangeRed);
                return;
            }

            selectTool.Press(cursor, picker.Block);
            return;
        }

        // The plain wheel zooms (the game would step through block variants with it)
        if (wheel != 0)
            camera.Zoom(wheel, Config.Current.ZoomStep);
    }

    private static string Blocks(int count) => count == 1 ? "1 block" : $"{count:N0} blocks";

    private static bool TryGetCursor(out Vector2 cursor) => MyScreenSpace.TryGetCursorPositionPixels(out cursor);

    private static bool TryGetCursorRay(out RayD ray)
    {
        ray = default;
        return TryGetCursor(out var cursor) && Screen3D.TryGetRay(cursor, out ray);
    }

    private void HandleSelectionKeys(IMyInput input)
    {
        // The game's colour picker key, also while placing
        if (input.IsNewGameControlPressed(MyControlsSpace.COLOR_PICKER) && !selectTool.IsActive)
        {
            Painter.OpenColorPicker();
            return;
        }

        if (selectTool.IsActive || gizmo.IsDragging || volume.IsDragging)
            return;

        // Tools
        if (!input.IsAnyCtrlKeyPressed() && !input.IsAnyAltKeyPressed())
        {
            if (input.IsNewKeyPressed(MyKeys.Q))
                SetTool(EditTool.Select);
            else if (input.IsNewKeyPressed(MyKeys.W))
                SetTool(EditTool.Move);
            else if (input.IsNewKeyPressed(MyKeys.E))
                SetTool(EditTool.Rotate);
        }

        // While a move waits, Enter applies it and the other selection keys wait
        if (move != null)
        {
            if (input.IsNewKeyPressed(MyKeys.Enter))
                ApplyMove();
            return;
        }

        // Copy, cut and paste, also while a block is in hand
        if (input.IsAnyCtrlKeyPressed() && !input.IsAnyShiftKeyPressed() && !input.IsAnyAltKeyPressed())
        {
            if (input.IsNewKeyPressed(MyKeys.C))
            {
                CopySelection();
                return;
            }

            if (input.IsNewKeyPressed(MyKeys.X))
            {
                if (CopySelection())
                    RequestDelete();
                return;
            }

            if (input.IsNewKeyPressed(MyKeys.V))
            {
                Paste();
                return;
            }
        }

        if (Builder?.IsActivated == true || CopyPaste.IsPasting)
            return;

        if (input.IsNewKeyPressed(MyKeys.Delete))
            RequestDelete();
        else if (input.IsAnyCtrlKeyPressed() && input.IsNewKeyPressed(MyKeys.A))
            SelectAll();
    }

    /// <summary>The grids a box selection or Ctrl + A covers: the target grid with its subgrids, and the grids of the selection.</summary>
    private IEnumerable<MyCubeGrid> SelectableGrids()
    {
        var grids = new HashSet<MyCubeGrid>();
        if (target != null && !target.MarkedForClose)
        {
            grids.Add(target);
            var group = MyCubeGridGroups.Static?.Mechanical.GetGroupNodes(target);
            if (group != null)
                grids.UnionWith(group);
        }

        foreach (var block in selection.Blocks)
            grids.Add(block.CubeGrid);

        return grids;
    }

    /// <summary>Copies the selection and shows its paste preview, hanging from the selected block under the cursor if there is one.</summary>
    private bool CopySelection()
    {
        if (selection.IsEmpty)
        {
            ShowMessage("Select blocks to copy first", Color.OrangeRed);
            return false;
        }

        BlockInHand.PutAway();
        if (!CopyPaste.Copy(selection, picker.Block, placement.RayStart))
            return false;

        ShowMessage($"Copied {Blocks(selection.Count)}: click to paste, Esc to stop", Theme.Accent);
        return true;
    }

    private void Paste()
    {
        if (!CopyPaste.HasCopy)
        {
            ShowMessage("Nothing copied yet", Color.OrangeRed);
            return;
        }

        BlockInHand.PutAway();
        CopyPaste.StartPaste();
    }

    private void PaintSelection()
    {
        if (selection.IsEmpty)
            return;

        var painted = Painter.Paint(selection.Blocks);
        if (painted == 0)
            ShowMessage("The colour picker applies neither colour nor skin", Color.OrangeRed);
        else
            ShowMessage($"Painted {Blocks(painted)}", Theme.Accent);
    }

    private void SelectAll()
    {
        var blocks = SelectableGrids().SelectMany(grid => grid.GetBlocks()).ToList();
        selection.Set(blocks);
        ShowMessage($"Selected {Blocks(selection.Count)}", Theme.Accent);
    }

    /// <summary>Removes the selected blocks, after asking when that is a lot of blocks or a whole grid.</summary>
    private void RequestDelete()
    {
        var byGrid = selection.ByGrid();
        if (byGrid.Count == 0)
            return;

        var total = selection.Count;
        var wholeGrids = byGrid.Where(pair => pair.Value.Count >= pair.Key.BlocksCount).Select(pair => pair.Key.DisplayName).ToList();
        if (total < 100 && wholeGrids.Count == 0)
        {
            Delete(byGrid);
            return;
        }

        var text = new StringBuilder($"Remove {Blocks(total)}?");
        if (wholeGrids.Count > 0)
            text.Append($"\n\nThis removes every block of {string.Join(", ", wholeGrids)}, so the grid will be gone.");

        // No has the focus, so Enter doesn't remove a whole ship
        MyGuiSandbox.AddScreen(MyGuiSandbox.CreateMessageBox(MyMessageBoxStyleEnum.Info, MyMessageBoxButtonsType.YES_NO, text,
            new StringBuilder("Remove blocks"), callback: result =>
            {
                if (result == MyGuiScreenMessageBox.ResultEnum.YES)
                    Delete(selection.ByGrid());
            }, focusedResult: MyGuiScreenMessageBox.ResultEnum.NO));
    }

    private void Delete(Dictionary<MyCubeGrid, List<Sandbox.Game.Entities.Cube.MySlimBlock>> byGrid)
    {
        var removed = 0;
        foreach (var pair in byGrid)
        {
            if (pair.Key.MarkedForClose)
                continue;

            pair.Key.RazeBlocks(pair.Value.Select(block => block.Position).ToList());
            removed += pair.Value.Count;
        }

        selection.Clear();
        ShowMessage($"Removed {Blocks(removed)}", Theme.Accent);
    }

    private void BeginDrag(IMyInput input, DragMode mode)
    {
        drag = mode;
        dragAnchor = input.GetMousePosition();
        DrawMouseCursor = false;
        ShipyardController.HideBuilderGhost = true;
    }

    private void ContinueDrag(IMyInput input)
    {
        var delta = input.GetMousePosition() - dragAnchor;
        if (delta == Vector2.Zero)
            return;

        var config = Config.Current;
        if (drag == DragMode.Orbit)
            camera.Orbit(delta, config.OrbitSensitivity, config.InvertOrbitY);
        else
            camera.Pan(delta, ViewportHeight, VerticalFov, config.PanSensitivity);

        // Keep the hidden cursor where the drag started, so the drag never runs into the screen edge
        input.SetMousePosition((int)dragAnchor.X, (int)dragAnchor.Y);
    }

    private void EndDrag()
    {
        if (drag == DragMode.None)
            return;

        drag = DragMode.None;
        DrawMouseCursor = true;
        ShipyardController.HideBuilderGhost = false;
    }

    private void HandleViewKeys(IMyInput input)
    {
        if (input.IsNewKeyPressed(MyKeys.F) && !input.IsAnyCtrlKeyPressed() && !input.IsAnyAltKeyPressed())
        {
            FrameTarget();
            return;
        }

        var opposite = input.IsAnyCtrlKeyPressed();
        if (input.IsNewKeyPressed(MyKeys.NumPad1))
            camera.SetView(opposite ? ViewPreset.Back : ViewPreset.Front);
        else if (input.IsNewKeyPressed(MyKeys.NumPad3))
            camera.SetView(opposite ? ViewPreset.Left : ViewPreset.Right);
        else if (input.IsNewKeyPressed(MyKeys.NumPad7))
            camera.SetView(opposite ? ViewPreset.Bottom : ViewPreset.Top);
        else if (input.IsNewKeyPressed(MyKeys.NumPad5))
            camera.SetView(ViewPreset.Isometric);
    }

    #endregion

    #region Drawing

    protected override void OnDraw(float transitionAlpha)
    {
        ui.Begin();

        // The ghost block follows the cursor, hide it while the cursor is over the editor's panels and toolbar
        ShipyardController.HideBuilderGhost = drag != DragMode.None || ui.MouseOverUi;

        if (drag == DragMode.None && ui.HasMouse && !ui.MouseOverUi)
            picker.Update(ui.Mouse);
        else
            picker.Clear();

        // While placing, the builder draws its own ghost block and removal highlight
        var placing = Builder?.IsActivated == true;
        Overlay.DrawSelection(selection.Blocks);
        var mouseInWorld = drag == DragMode.None && ui.HasMouse && !ui.MouseOverUi && !selectTool.IsActive && openMenu == Menu.None;
        DrawHandles(mouseInWorld);
        if (picker.HasBlock && !placing && !selectTool.IsBoxing && !IsOverHandle)
            Overlay.DrawHoverHighlight(picker.Block);

        if (drag != DragMode.None)
            Overlay.DrawPivot(camera);

        // While the scene menu is open, show where the light comes from
        if (openMenu == Menu.Scene && Scene.LightDirection.HasValue)
            Overlay.DrawLightDirection(camera, Scene.LightDirection.Value);

        var current = placing ? Builder.CurrentBlockDefinition : null;
        DrawToolbar(placing);
        palette.Draw(ui, PaletteArea, current);
        properties.Draw(ui, PropertiesArea);
        DrawMoveBar();
        DrawStatusBar(placing);
        toolbar.Draw(ui, IsActiveBlock);
        DrawVariantPane(current);
        DrawMessage(toolbar.Area.Y - ui.Px(48));
        DrawSelectionBox();
#if DEBUG
        DrawBuilderDiagnostics();
#endif
        DrawMenus();

        ui.End();
    }

    private float ToolbarHeight => ui.Px(40);

    private float StatusBarHeight => ui.Px(28);

    private RectangleF PaletteArea =>
        new RectangleF(ui.Screen.X, ui.Screen.Y + ToolbarHeight, ui.Px(500), ui.Screen.Height - ToolbarHeight - StatusBarHeight);

    private RectangleF PropertiesArea =>
        new RectangleF(ui.Screen.Right - ui.Px(400), ui.Screen.Y + ToolbarHeight, ui.Px(400), ui.Screen.Height - ToolbarHeight - StatusBarHeight);

    /// <summary>The box of a box selection: blue for a window (left to right), green for crossing (right to left).</summary>
    private void DrawSelectionBox()
    {
        if (!selectTool.IsBoxing)
            return;

        var box = selectTool.Box;
        var color = selectTool.IsCrossing ? new Color(90, 210, 120) : Theme.Accent;
        ui.Fill(box, color * 0.15f);
        ui.Outline(box, color);
    }

    private void DrawToolbar(bool placing)
    {
        var height = ToolbarHeight;
        var bar = new RectangleF(ui.Screen.X, ui.Screen.Y, ui.Screen.Width, height);
        ui.Panel(bar);

        var gap = ui.Px(6);
        var buttonHeight = height - 2 * gap;
        var x = bar.X + ui.Px(14);
        var y = bar.Y + gap;

        ui.Label(new Vector2(x, bar.Center.Y), "SHIPYARD", Theme.Accent, MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_CENTER);
        x += ui.MeasureText("SHIPYARD").X + ui.Px(24);

        bool ToolbarButton(string label, string hint, bool active = false)
        {
            var width = ui.ButtonWidth(label);
            var clicked = ui.Button(new RectangleF(x, y, width, buttonHeight), label, active, hint);
            x += width + gap;
            return clicked;
        }

        if (ToolbarButton("Select", "Select blocks, drag the box's face handles to grow the selection (Q)", !placing && tool == EditTool.Select))
            SetTool(EditTool.Select);
        if (ToolbarButton("Move", "Move the selection along the grid's axes (W)", !placing && tool == EditTool.Move))
            SetTool(EditTool.Move);
        if (ToolbarButton("Rotate", "Turn the selection in quarter turns (E)", !placing && tool == EditTool.Rotate))
            SetTool(EditTool.Rotate);

        x += gap * 2;

        if (ToolbarButton("Colors", "Choose the colour and skin to build and paint with (P)"))
            Painter.OpenColorPicker();

        x += gap * 2;

        if (ToolbarButton("Frame", "Fit the target grid in view (F)"))
            FrameTarget();

        bool MenuButton(string label, string hint, Menu menu, out RectangleF rect)
        {
            var text = label + "  v";
            var width = ui.ButtonWidth(text);
            rect = new RectangleF(x, y, width, buttonHeight);
            x += width + gap;
            // No tooltip over the open menu
            return ui.Button(rect, text, openMenu == menu, openMenu == menu ? null : hint);
        }

        if (MenuButton("View", "Standard views and the camera's up direction", Menu.View, out viewMenuButton))
            openMenu = openMenu == Menu.View ? Menu.None : Menu.View;
        if (MenuButton("Scene", "Backdrop, light direction and ambient light", Menu.Scene, out sceneMenuButton))
            openMenu = openMenu == Menu.Scene ? Menu.None : Menu.Scene;

        const string closeLabel = "Close";
        var closeWidth = ui.ButtonWidth(closeLabel);
        var closeRect = new RectangleF(bar.Right - closeWidth - ui.Px(14), y, closeWidth, buttonHeight);
        if (ui.Button(closeRect, closeLabel, hint: "Leave the editor (Esc)"))
            Close();
    }

    private static int Now => Sandbox.MySandboxGame.TotalGamePlayTimeInMilliseconds;

    private void DrawMenus()
    {
        if (openMenu == Menu.None)
            return;

        var anchor = openMenu == Menu.View ? viewMenuButton : sceneMenuButton;
        var width = ui.Px(openMenu == Menu.View ? 280 : 340);
        var rowHeight = ui.Px(26);
        var padding = ui.Px(8);
        var rows = openMenu == Menu.View ? 7 + 1 + 2 : 1 + 1 + 1 + 4 + 1 + 1 + 1;
        var height = 2 * padding + rows * rowHeight + ui.Px(16);
        var rect = new RectangleF(anchor.X, anchor.Bottom + ui.Px(4), width, height);

        // A click outside the menu and its button closes it
        var clickedOutside = MyInput.Static.IsNewLeftMousePressed() && ui.HasMouse && !rect.Contains(ui.Mouse) && !anchor.Contains(ui.Mouse);

        using (ui.Popup(rect))
        {
            var inner = new RectangleF(rect.X + padding, rect.Y + padding, rect.Width - 2 * padding, rect.Height - 2 * padding);
            if (openMenu == Menu.View)
                DrawViewMenu(inner, rowHeight);
            else
                DrawSceneMenu(inner, rowHeight);
        }

        if (clickedOutside)
            openMenu = Menu.None;
    }

    private void DrawViewMenu(RectangleF area, float rowHeight)
    {
        var y = area.Y;

        void ViewItem(string label, string shortcut, ViewPreset view)
        {
            var row = new RectangleF(area.X, y, area.Width, rowHeight);
            y += rowHeight;
            if (ui.ListItem(row, label, false))
            {
                camera.SetView(view);
                openMenu = Menu.None;
            }

            ui.Label(new Vector2(row.Right - ui.Px(8), row.Center.Y), shortcut, Theme.TextDim, MyGuiDrawAlignEnum.HORISONTAL_RIGHT_AND_VERTICAL_CENTER);
        }

        ViewItem("Front", "Numpad 1", ViewPreset.Front);
        ViewItem("Back", "Ctrl + Numpad 1", ViewPreset.Back);
        ViewItem("Right", "Numpad 3", ViewPreset.Right);
        ViewItem("Left", "Ctrl + Numpad 3", ViewPreset.Left);
        ViewItem("Top", "Numpad 7", ViewPreset.Top);
        ViewItem("Bottom", "Ctrl + Numpad 7", ViewPreset.Bottom);
        ViewItem("Isometric", "Numpad 5", ViewPreset.Isometric);

        // Which side of the grid is up for the orbit camera
        y += ui.Px(8);
        ui.Label(new Vector2(area.X, y + rowHeight / 2), "Up direction (grid)", Theme.TextDim, MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_CENTER);
        y += rowHeight;

        var choices = new[] { CameraUp.Up, CameraUp.Forward, CameraUp.Right, CameraUp.Down, CameraUp.Backward, CameraUp.Left };
        var gap = ui.Px(4);
        var buttonWidth = (area.Width - 2 * gap) / 3;
        for (var i = 0; i < choices.Length; i++)
        {
            var choice = choices[i];
            var button = new RectangleF(area.X + (i % 3) * (buttonWidth + gap), y + (i / 3) * (rowHeight + gap), buttonWidth, rowHeight);
            if (ui.Button(button, choice.ToString(), camera.UpAxis == choice, $"Orbit with the grid's {choice.ToString().ToLowerInvariant()} side up"))
            {
                camera.SetUp(choice);
                Config.Current.CameraUp = choice;
            }
        }
    }

    private void DrawSceneMenu(RectangleF area, float rowHeight)
    {
        var config = Config.Current;
        var y = area.Y;
        var gap = ui.Px(4);

        RectangleF Row()
        {
            var row = new RectangleF(area.X, y, area.Width, rowHeight);
            y += rowHeight;
            return row;
        }

        // Backdrop
        var backgroundRow = Row();
        ui.Label(new Vector2(backgroundRow.X, backgroundRow.Center.Y), "Backdrop", Theme.Text, MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_CENTER);
        var choices = new[] { SceneBackground.World, SceneBackground.Grey, SceneBackground.White };
        var labelWidth = ui.Px(90);
        var buttonWidth = (backgroundRow.Width - labelWidth - 2 * gap) / choices.Length;
        for (var i = 0; i < choices.Length; i++)
        {
            var button = new RectangleF(backgroundRow.X + labelWidth + i * (buttonWidth + gap), backgroundRow.Y + ui.Px(1), buttonWidth, rowHeight - ui.Px(2));
            var hint = choices[i] == SceneBackground.World ? "The world's sky" : $"A plain {choices[i].ToString().ToLowerInvariant()} backdrop";
            if (ui.Button(button, choices[i] == SceneBackground.World ? "Sky" : choices[i].ToString(), config.Background == choices[i], hint))
                config.Background = choices[i];
        }

        y += ui.Px(8);

        // Light
        config.CustomLight = ui.Checkbox(Row(), "Custom light direction", config.CustomLight, "Light the ship from a direction of your choice instead of the sun");
        if (config.CustomLight)
        {
            config.LightAzimuth = (float)Math.Round(ui.Slider("scene.azimuth", Row(), "Around", config.LightAzimuth, -180f, 180f, "0'°'",
                "Angle around the up axis the light comes from"));
            config.LightElevation = (float)Math.Round(ui.Slider("scene.elevation", Row(), "Height", config.LightElevation, -90f, 90f, "0'°'",
                "Angle of the light above the horizon"));
            var follows = ui.Checkbox(Row(), "Follows the camera", config.LightFollowsCamera,
                "Keep the light at the same angle to the camera while orbiting (0° is from behind the camera)");
            if (follows != config.LightFollowsCamera)
            {
                // Keep the light where it is: Around is measured from the camera when following, from the grid otherwise
                var yaw = MathHelper.ToDegrees((float)camera.Yaw);
                var azimuth = config.LightAzimuth + (follows ? -yaw : yaw);
                config.LightAzimuth = (float)Math.Round(MathHelper.WrapAngle(MathHelper.ToRadians(azimuth)) * 180f / Math.PI);
                config.LightFollowsCamera = follows;
            }
        }
        else
        {
            ui.Label(new Vector2(area.X, y + rowHeight / 2), "Lit by the world's sun", Theme.TextDim, MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_CENTER);
            y += 3 * rowHeight;
        }

        y += ui.Px(8);

        // Ambient
        config.AmbientIntensity = (float)Math.Round(ui.Slider("scene.ambient", Row(), "Ambient", config.AmbientIntensity, 0f, 4f, "0.0",
            "Strength of the ambient (indirect) light, 1 is the game's"), 1);

        y += ui.Px(4);
        var reset = new RectangleF(area.X, y, ui.ButtonWidth("Reset"), rowHeight);
        if (ui.Button(reset, "Reset", hint: "Back to the world's sky, sun and ambient light"))
        {
            config.Background = Config.Default.Background;
            config.CustomLight = Config.Default.CustomLight;
            config.LightAzimuth = Config.Default.LightAzimuth;
            config.LightElevation = Config.Default.LightElevation;
            config.LightFollowsCamera = Config.Default.LightFollowsCamera;
            config.AmbientIntensity = Config.Default.AmbientIntensity;
        }
    }

    /// <summary>
    /// While Ctrl + wheel steps through variants: the whole variant group as a grid of icons above the active toolbar
    /// slot, with the block in hand highlighted. A variant can be clicked to take it. Shown from the first wheel step
    /// until a few seconds after the last one (kept open while the cursor is over it), and hidden as soon as Ctrl is
    /// released.
    /// </summary>
    private void DrawVariantPane(MyCubeBlockDefinition current)
    {
        if (!MyInput.Static.IsAnyCtrlKeyPressed())
            variantPaneUntil = 0;

        if (current == null || Now >= variantPaneUntil)
            return;

        var variants = GetVariants();
        var index = variants.IndexOf(current);
        if (variants.Count < 2 || index < 0)
            return;

        // Grows sideways up to 5 tiles, then adds rows. Very large groups show a window of rows around the block in hand.
        const int maxColumns = 5;
        const int maxRows = 8;
        var columns = Math.Min(variants.Count, maxColumns);
        var totalRows = (variants.Count + columns - 1) / columns;
        var rows = Math.Min(totalRows, maxRows);
        var firstRow = MathHelper.Clamp(index / columns - rows / 2, 0, totalRows - rows);

        var padding = ui.Px(6);
        var gap = ui.Px(4);
        var tile = ui.Px(56);
        var width = 2 * padding + columns * tile + (columns - 1) * gap;
        var height = 2 * padding + rows * tile + (rows - 1) * gap;
        var centerX = toolbar.ActiveSlotRect?.Center.X ?? toolbar.Area.Center.X;
        var x = MathHelper.Clamp(centerX - width / 2, ui.Screen.X + padding, ui.Screen.Right - width - padding);
        var pane = new RectangleF(x, toolbar.Area.Y - ui.Px(48) - height, width, height);

        ui.Panel(pane);
        ui.Outline(pane, Theme.Border);
        if (ui.IsHovered(pane))
            variantPaneUntil = Math.Max(variantPaneUntil, Now + VariantPaneMilliseconds);

        for (var row = 0; row < rows; row++)
        {
            for (var column = 0; column < columns; column++)
            {
                var i = (firstRow + row) * columns + column;
                if (i >= variants.Count)
                    break;

                var variant = variants[i];
                var rect = new RectangleF(pane.X + padding + column * (tile + gap), pane.Y + padding + row * (tile + gap), tile, tile);
                var icon = MyStringId.GetOrCompute(variant.Id.ToString());
                if (ui.IconButton(rect, icon, i == index, variant.DisplayNameText) && i != index)
                    SetVariant(variant);
            }
        }

        // More variants above or below the visible rows
        if (firstRow > 0)
            ui.Label(new Vector2(pane.Right - padding, pane.Y), "...", Theme.TextDim, MyGuiDrawAlignEnum.HORISONTAL_RIGHT_AND_VERTICAL_BOTTOM);
        if (firstRow + rows < totalRows)
            ui.Label(new Vector2(pane.Right - padding, pane.Bottom), "...", Theme.TextDim, MyGuiDrawAlignEnum.HORISONTAL_RIGHT_AND_VERTICAL_TOP);
    }

    /// <summary>A toolbar slot's block is "in hand" if it is the block in hand, its other size, or another variant of it.</summary>
    private static bool IsActiveBlock(MyCubeBlockDefinition slotBlock)
    {
        var current = Builder?.IsActivated == true ? Builder.CurrentBlockDefinition : null;
        if (current == null || slotBlock == null)
            return false;

        if (slotBlock == current || SamePair(slotBlock, current))
            return true;
        if (slotBlock.BlockVariantsGroup != null && slotBlock.BlockVariantsGroup == current.BlockVariantsGroup)
            return true;

        // The variants the builder steps through for the block in hand
        var variants = Builder.CubeBuilderState?.CurrentBlockDefinitionStages;
        if (variants == null)
            return false;

        foreach (var variant in variants)
        {
            if (variant == slotBlock || SamePair(variant, slotBlock))
                return true;
        }

        return false;
    }

    private static bool SamePair(MyCubeBlockDefinition a, MyCubeBlockDefinition b)
    {
        return !string.IsNullOrEmpty(a.BlockPairName) && a.BlockPairName == b.BlockPairName;
    }

    public void ShowMessage(string text, Color color, int milliseconds = 2500)
    {
        message = text;
        messageColor = color;
        messageUntil = Now + milliseconds;
    }

    /// <summary>A short message centred above the toolbar, fading out at the end.</summary>
    private void DrawMessage(float bottom)
    {
        var remaining = messageUntil - Now;
        if (message == null || remaining <= 0)
            return;

        var alpha = Math.Min(1f, remaining / 500f);
        var size = ui.MeasureText(message) + new Vector2(ui.Px(24), ui.Px(10));
        var rect = new RectangleF(ui.Screen.Center.X - size.X / 2, bottom - size.Y, size.X, size.Y);
        ui.Fill(rect, Theme.Tooltip * alpha);
        ui.Label(rect.Center, message, messageColor * alpha, MyGuiDrawAlignEnum.HORISONTAL_CENTER_AND_VERTICAL_CENTER);
    }

    private void DrawStatusBar(bool placing)
    {
        var height = StatusBarHeight;
        var bar = new RectangleF(ui.Screen.X, ui.Screen.Bottom - height, ui.Screen.Width, height);

        // The toolbar sits on top of the middle of the bar, the bar is split around it
        var padding = ui.Px(14);
        var toolbarArea = toolbar.Area;
        var hasToolbar = toolbarArea.Width > 0;
        if (hasToolbar)
        {
            var gap = ui.Px(8);
            ui.Panel(new RectangleF(bar.X, bar.Y, Math.Max(0, toolbarArea.X - gap - bar.X), bar.Height));
            ui.Panel(new RectangleF(toolbarArea.Right + gap, bar.Y, Math.Max(0, bar.Right - toolbarArea.Right - gap), bar.Height));
        }
        else
        {
            ui.Panel(bar);
        }

        var leftWidth = (hasToolbar ? toolbarArea.X : bar.Right) - bar.X - 2 * padding;
        var rightWidth = bar.Right - (hasToolbar ? toolbarArea.Right : bar.X) - 2 * padding;

        var hints = CopyPaste.IsPasting
            ? "LMB: paste   PgUp-Del: rotate   Ctrl + wheel: closer / further   Esc: stop pasting"
            : placing
            ? "LMB: place   RMB: remove   Ctrl + drag: line   Ctrl + Shift + drag: plane   Ctrl + wheel: variant   PgUp-Del: rotate   Esc: stop"
            : tool == EditTool.Move
            ? "Drag an arrow: move along an axis   Drag a square: move in a plane   Enter: apply   Esc: cancel   MMB: orbit   Wheel: zoom"
            : tool == EditTool.Rotate
            ? "Drag a ring: turn in quarter turns   Enter: apply   Esc: cancel   MMB: orbit   Wheel: zoom"
            : "LMB: select   Shift / Ctrl: add / toggle   Drag: box   Drag a face handle: grow / shrink   Del: remove   MMB: orbit   Wheel: zoom";
        ui.Label(new Vector2(bar.Right - padding, bar.Center.Y), hints, Theme.TextDim,
            MyGuiDrawAlignEnum.HORISONTAL_RIGHT_AND_VERTICAL_CENTER, Math.Max(0, rightWidth));

        var info = CopyPaste.IsPasting ? "Pasting" : placing ? $"Placing: {Builder.CurrentBlockDefinition?.DisplayNameText}" : move != null ? DescribeMove() : DescribeHover();
        ui.Label(new Vector2(bar.X + padding, bar.Center.Y), info, Theme.Text,
            MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_CENTER, Math.Max(0, leftWidth));
    }

    private string DescribeHover()
    {
        if (!picker.HasBlock)
            return target != null ? $"Target: {target.DisplayName}" : "No grid in view";

        var block = picker.Block;
        var name = block.BlockDefinition.DisplayNameText;
        var size = picker.Grid.GridSizeEnum == VRage.Game.MyCubeSize.Large ? "Large" : "Small";
        var position = block.Position;
        return $"{name}   {size} grid \"{picker.Grid.DisplayName}\"   ({position.X}, {position.Y}, {position.Z})";
    }

    #endregion

    #region Building

    private static MyCubeBuilder Builder => MyCubeBuilder.Static;

    /// <summary>
    /// A palette tile stands for both sizes of its block. Like the size choice of the G menu's info panel, it gives
    /// the size the builder is set to. Like a toolbar slot, picking it again while its block is in hand switches size.
    /// </summary>
    private void PickTile(MyCubeBlockDefinition tileBlock)
    {
        var builder = Builder;
        var held = builder?.IsActivated == true ? builder.CurrentBlockDefinition : null;

        MyCubeBlockDefinition block;
        if (held != null && IsSameTile(held, tileBlock))
        {
            // Keep the variant in hand, in the other size if it has one
            block = InSize(held, held.CubeSize == MyCubeSize.Large ? MyCubeSize.Small : MyCubeSize.Large) ?? held;
            if (block == held)
                return;
        }
        else
        {
            var size = builder?.CubeBuilderState?.CubeSizeMode ?? tileBlock.CubeSize;
            block = InSize(tileBlock, size) ?? tileBlock;
        }

        SelectBlock(block);
    }

    private static bool IsSameTile(MyCubeBlockDefinition held, MyCubeBlockDefinition tileBlock)
    {
        if (held == tileBlock || (!string.IsNullOrEmpty(held.BlockPairName) && held.BlockPairName == tileBlock.BlockPairName))
            return true;

        return tileBlock.BlockVariantsGroup != null && tileBlock.BlockVariantsGroup == held.BlockVariantsGroup;
    }

    /// <summary>The block of the same pair in the given size, if it exists and can be used.</summary>
    private static MyCubeBlockDefinition InSize(MyCubeBlockDefinition block, MyCubeSize size)
    {
        if (block.CubeSize == size)
            return block;

        var sized = string.IsNullOrEmpty(block.BlockPairName) ? null : MyDefinitionManager.Static.TryGetDefinitionGroup(block.BlockPairName)?[size];
        return sized != null && sized.Public && sized.Enabled ? sized : null;
    }

    private void SelectBlock(MyCubeBlockDefinition definition)
    {
        CopyPaste.Cancel();
        var builder = Builder;
        if (builder == null || (builder.IsActivated && builder.CurrentBlockDefinition == definition))
            return;

        // Activating the block that is already selected makes the builder switch grid size,
        // so always start from a deactivated builder to get exactly the block that was picked
        if (builder.IsActivated)
            builder.Deactivate();

        // With nothing in hand the builder activates the block in its current size mode (a small block turns into
        // its large counterpart), so switch the size mode first, and make sure the exact variant picked is in hand
        builder.CubeBuilderState?.SetCubeSize(definition.CubeSize);
        builder.Activate(BaseOfVariants(definition).Id);
        if (builder.IsActivated && builder.CurrentBlockDefinition != definition)
            UpdateCubeBlockStageDefinition(builder, definition);

        MyBlockBuilderBase.PlacementProvider = placement;
    }

    /// <summary>
    /// The block whose variant list contains this variant, in the same size. The builder only fills its variant list
    /// (what Ctrl + wheel steps through) when that block is activated, then the variant is switched to.
    /// </summary>
    // BlockStages is what the builder itself still fills its variant list from
#pragma warning disable CS0618
    private static MyCubeBlockDefinition BaseOfVariants(MyCubeBlockDefinition variant)
    {
        if (variant.BlockStages != null && variant.BlockStages.Length > 0)
            return variant;

        var blocks = variant.BlockVariantsGroup?.Blocks;
        if (blocks == null)
            return variant;

        foreach (var candidate in blocks)
        {
            if (candidate.CubeSize == variant.CubeSize && candidate.BlockStages != null && Array.IndexOf(candidate.BlockStages, variant.Id) >= 0)
                return candidate;
        }

        return variant;
    }
#pragma warning restore CS0618

    private static readonly Action<MyCubeBuilder, MyCubeBlockDefinition> UpdateCubeBlockStageDefinition =
        HarmonyLib.AccessTools.MethodDelegate<Action<MyCubeBuilder, MyCubeBlockDefinition>>(
            HarmonyLib.AccessTools.Method(typeof(MyCubeBuilder), "UpdateCubeBlockStageDefinition"));

    /// <summary>
    /// Steps through the variants of the block in hand, the same list and filters the game uses for its mouse wheel
    /// (MyCubeBuilder.HandleBlockVariantsInput). The rotation of each variant is remembered by the game.
    /// </summary>
    private static void CycleVariant(int direction)
    {
        var builder = Builder;
        var current = builder?.CurrentBlockDefinition;
        var variants = GetVariants();
        if (current == null || variants.Count < 2)
            return;

        if (MyInput.Static.GetMouseScrollBlockSelectionInversion())
            direction = -direction;

        var index = Math.Max(0, variants.IndexOf(current));
        SetVariant(variants[((index + direction) % variants.Count + variants.Count) % variants.Count]);
    }

    /// <summary>Switches the block in hand to another variant of its group, as the game's mouse wheel does.</summary>
    private static void SetVariant(MyCubeBlockDefinition variant)
    {
        var builder = Builder;
        if (builder?.CubeBuilderState == null)
            return;

        UpdateCubeBlockStageDefinition(builder, variant);
        builder.CubeBuilderState.SetCurrentBlockForBlockVariantGroup(MyDefinitionManager.Static.GetDefinitionGroup(variant.BlockPairName));
    }

    /// <summary>The variants of the block in hand that can be used, with the game's own filters for its mouse wheel.</summary>
    private static List<MyCubeBlockDefinition> GetVariants()
    {
        var result = new List<MyCubeBlockDefinition>();
        var stages = Builder?.CubeBuilderState?.CurrentBlockDefinitionStages;
        if (stages == null)
            return result;

        var dlc = MySession.Static.GetComponent<MySessionComponentDLC>();
        foreach (var candidate in stages)
        {
            if (candidate.Public && !candidate.IsInventoryItem && (dlc == null || dlc.HasDefinitionDLC(candidate, Sync.MyId)))
                result.Add(candidate);
        }

        return result;
    }

#if DEBUG
    /// <summary>Builder state, to diagnose placement problems in debug builds.</summary>
    private void DrawBuilderDiagnostics()
    {
        var builder = Builder;
        if (builder == null)
            return;

        var state = HarmonyLib.Traverse.Create(builder);
        var space = state.Field("m_gizmo").Property("SpaceDefault");
        var currentGrid = state.Property("CurrentGrid").GetValue<MyCubeGrid>();
        var text = $"builder active={builder.IsActivated} dynamic={builder.DynamicMode} grid={currentGrid?.DisplayName ?? "none"} " +
                   $"provider={(MyBlockBuilderBase.PlacementProvider == placement ? "mouse" : "other")} dist={MyBlockBuilderBase.IntersectionDistance:0.0} " +
                   $"remove={(space.Field("m_removeBlock").GetValue() != null ? "yes" : "no")} start={space.Field("m_startBuild").GetValue() ?? "-"} " +
                   $"startRemove={space.Field("m_startRemove").GetValue() ?? "-"} " +
                   $"continue={space.Field("m_continueBuild").GetValue() ?? "-"} placementMode={builder.CubePlacementMode}";

        var position = new Vector2(PaletteArea.Right + ui.Px(10), ui.Screen.Y + ToolbarHeight + ui.Px(8));
        ui.Label(position, text, Theme.Accent);
    }
#endif

    #endregion

    #region Moving

    private bool IsGizmoShown => tool != EditTool.Select && Builder?.IsActivated != true && !CopyPaste.IsPasting && GizmoTarget(out _, out _);

    private bool IsVolumeShown => tool == EditTool.Select && move == null && Builder?.IsActivated != true && !CopyPaste.IsPasting && volume.IsVisible;

    private GizmoMode GizmoMode => tool == EditTool.Rotate ? GizmoMode.Rotate : GizmoMode.Move;

    /// <summary>The cursor is over a gizmo or volume handle, or one is being dragged.</summary>
    private bool IsOverHandle =>
        gizmo.IsDragging || volume.IsDragging ||
        (IsGizmoShown && gizmo.Hovered != TransformGizmo.Handle.None) ||
        (IsVolumeShown && volume.HoveredFace >= 0);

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

    private void SetTool(EditTool value)
    {
        if (Builder?.IsActivated == true)
            BlockInHand.PutAway();
        CopyPaste.Cancel();
        tool = value;
    }

    private void BeginGizmoDrag(RayD ray)
    {
        if (move == null)
        {
            move = PendingMove.Start(selection.Blocks);
            if (move == null)
            {
                ShowMessage("Select blocks on one grid to move them", Color.OrangeRed);
                return;
            }
        }

        if (!gizmo.BeginDrag(ray))
        {
            if (!move.HasChange)
                CancelMove();
            return;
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

        if (!TryGetCursorRay(out var ray))
            return;

        if (gizmo.Dragging >= TransformGizmo.Handle.RingX)
        {
            var turns = gizmo.DragTurns(ray, out var axis);
            move.SetTransform(CellTransform.Then(dragBaseTransform, CellTransform.Rotation(axis, turns, dragBaseBounds)));
        }
        else
        {
            var cells = gizmo.DragCells(ray);
            move.SetTransform(CellTransform.Then(dragBaseTransform, CellTransform.Translation(cells)));
        }
    }

    /// <summary>
    /// A move that ends somewhere free and keeps the grid in one piece is applied right away. Otherwise it waits, so
    /// it can be moved on from there, applied anyway with Enter (when only splitting), or cancelled.
    /// </summary>
    private void FinishGizmoDrag()
    {
        if (move == null)
            return;

        if (!move.HasChange)
            CancelMove();
        else if (move.IsBlocked)
            ShowMessage($"{Blocks(move.Obstructions.Count)} in the way: move on, or Esc to cancel", Color.OrangeRed, 4000);
        else if (move.Splits)
            ShowMessage("This would split the grid: Enter applies, or move on, or Esc to cancel", Color.Orange, 4000);
        else
            ApplyMove();
    }

    private void CancelGizmoDrag()
    {
        gizmo.EndDrag();
        if (move == null)
            return;

        move.SetTransform(dragBaseTransform);
        if (!move.HasChange)
            CancelMove();
    }

    private void ApplyMove()
    {
        if (move == null)
            return;

        if (move.IsBlocked)
        {
            ShowMessage($"Can't apply: {Blocks(move.Obstructions.Count)} in the way", Color.OrangeRed);
            return;
        }

        var count = move.Blocks.Count;
        var splits = move.Splits;
        var changed = move.HasChange;
        var applied = move.Apply();
        move = null;
        selection.Touch();
        volume.Reset();

        if (!applied)
            ShowMessage("The blocks could not be moved", Color.OrangeRed);
        else if (changed)
            ShowMessage(splits ? $"Moved {Blocks(count)}, the grid split" : $"Moved {Blocks(count)}", Theme.Accent);
    }

    private void CancelMove()
    {
        move?.Dispose();
        move = null;
    }

    private void UpdateMove()
    {
        if (move == null)
            return;

        if (!move.IsAlive)
        {
            gizmo.EndDrag();
            CancelMove();
            ShowMessage("The blocks being moved changed, the move was cancelled", Color.OrangeRed);
            return;
        }

        // Taking a block or pasting ends the move: applied if it can be, otherwise cancelled
        if (Builder?.IsActivated == true || CopyPaste.IsPasting)
        {
            gizmo.EndDrag();
            if (move.HasChange && !move.IsBlocked)
                ApplyMove();
            else
                CancelMove();
            return;
        }

        move.Update();
    }

    private string DescribeMove()
    {
        var target = move.TargetBounds;
        var offset = target.Min - move.Bounds.Min;
        var status = move.IsBlocked ? $"{Blocks(move.Obstructions.Count)} in the way"
            : move.Splits ? $"would split the grid into {move.PiecesAfter} pieces"
            : move.HasChange ? "free" : "not moved yet";
        return $"Moving {Blocks(move.Blocks.Count)}   offset ({offset.X}, {offset.Y}, {offset.Z})   {status}";
    }

    /// <summary>The selection box and the gizmo in screen space, and the target of a waiting move.</summary>
    private void DrawHandles(bool mouseInWorld)
    {
        if (move != null)
            DrawMoveTarget();

        if (IsVolumeShown)
        {
            volume.UpdateHover(ui.Mouse, mouseInWorld, ui.Scale);
            volume.Draw(ui);
        }

        if (IsGizmoShown && GizmoTarget(out var grid, out var box))
        {
            var center = Vector3D.Transform(((Vector3D)box.Min + (Vector3D)box.Max) / 2 * grid.GridSize, grid.WorldMatrix);
            gizmo.Layout(center, grid.WorldMatrix, grid.GridSize, ui.Scale);
            gizmo.UpdateHover(GizmoMode, ui.Mouse, mouseInWorld);
            gizmo.Draw(ui, GizmoMode);
        }
    }

    /// <summary>Box around where the blocks go: green when free, orange when it splits the grid, red when blocked.</summary>
    private void DrawMoveTarget()
    {
        if (!move.HasChange)
            return;

        var grid = move.Grid;
        var size = grid.GridSize;
        var target = move.TargetBounds;
        var local = new BoundingBoxD((Vector3D)target.Min * size - size / 2, (Vector3D)target.Max * size + size / 2);
        var color = move.IsBlocked ? new Color(255, 70, 60) : move.Splits ? new Color(255, 160, 40) : new Color(90, 220, 110);
        Screen3D.Box(ui, grid.WorldMatrix, local, color, Math.Max(1f, 1.5f * ui.Scale));

        var shown = 0;
        foreach (var block in move.Obstructions)
        {
            Overlay.DrawObstruction(block);
            if (++shown >= 200)
                break;
        }
    }

    /// <summary>While a move waits: what it would do, with Apply and Cancel.</summary>
    private void DrawMoveBar()
    {
        if (move == null || gizmo.IsDragging)
            return;

        var status = move.IsBlocked ? $"{Blocks(move.Obstructions.Count)} in the way"
            : move.Splits ? $"Splits the grid into {move.PiecesAfter} pieces"
            : move.HasChange ? "Free" : "Drag a handle to move";
        var text = $"Moving {Blocks(move.Blocks.Count)}:  {status}";

        var padding = ui.Px(8);
        var rowHeight = ui.Px(28);
        var gap = ui.Px(6);
        var applyWidth = ui.ButtonWidth("Apply");
        var cancelWidth = ui.ButtonWidth("Cancel");
        var textWidth = ui.MeasureText(text).X;
        var width = 2 * padding + textWidth + ui.Px(16) + applyWidth + gap + cancelWidth;
        var rect = new RectangleF(ui.Screen.Center.X - width / 2, ui.Screen.Y + ToolbarHeight + ui.Px(8), width, rowHeight + 2 * padding);
        ui.Panel(rect, Theme.Menu);
        var statusColor = move.IsBlocked ? new Color(255, 110, 90) : move.Splits ? new Color(255, 170, 70) : Theme.Text;
        ui.Label(new Vector2(rect.X + padding, rect.Center.Y), text, statusColor, MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_CENTER);

        var x = rect.X + padding + textWidth + ui.Px(16);
        if (ui.Button(new RectangleF(x, rect.Y + padding, applyWidth, rowHeight), "Apply", hint: "Move the blocks there (Enter)"))
            ApplyMove();
        x += applyWidth + gap;
        if (ui.Button(new RectangleF(x, rect.Y + padding, cancelWidth, rowHeight), "Cancel", hint: "Leave the blocks where they are (Esc)"))
        {
            CancelMove();
            ShowMessage("Move cancelled", Theme.Accent);
        }
    }

    #endregion

    #region Targeting

    private void FrameTarget()
    {
        // Prefer the grid under the cursor, so F also works to switch the target
        if (picker.Grid != null)
            target = picker.Grid;

        if (target == null)
            return;

        camera.SetFrame(target.WorldMatrix);
        camera.FrameBox(target.PositionComp.WorldAABB, VerticalFov);
    }

    /// <summary>The grid at the screen centre, or failing that the closest grid in range.</summary>
    private static MyCubeGrid FindTargetGrid()
    {
        var gameCamera = MySector.MainCamera;
        if (gameCamera == null)
            return null;

        var from = gameCamera.Position;
        var to = from + gameCamera.WorldMatrix.Forward * TargetSearchRange;
        var hits = new List<MyPhysics.HitInfo>();
        MyPhysics.CastRay(from, to, hits, MyPhysics.CollisionLayers.CollisionLayerWithoutCharacter);
        hits.Sort((a, b) => a.HkHitInfo.HitFraction.CompareTo(b.HkHitInfo.HitFraction));

        foreach (var hit in hits)
        {
            var entity = hit.HkHitInfo.GetHitEntity() as MyEntity;
            if (entity?.GetTopMostParent() is MyCubeGrid aimed)
                return aimed;
        }

        MyCubeGrid closest = null;
        var closestDistance = TargetSearchRange;
        foreach (var entity in MyEntities.GetEntities())
        {
            if (entity is not MyCubeGrid grid || grid.IsPreview || grid.Physics == null || grid.MarkedForClose)
                continue;

            var distance = grid.PositionComp.WorldAABB.Distance(from);
            if (distance < closestDistance)
            {
                closest = grid;
                closestDistance = distance;
            }
        }

        return closest;
    }

    #endregion

    private static readonly HarmonyLib.AccessTools.FieldRef<MyThirdPersonSpectator, bool> ThirdPersonSaveSettingsPending =
        HarmonyLib.AccessTools.FieldRefAccess<MyThirdPersonSpectator, bool>("m_saveSettings");

    private static float VerticalFov => MySector.MainCamera?.FieldOfView ?? MathHelper.ToRadians(70);

    private static float ViewportHeight => MySector.MainCamera?.Viewport.Height ?? 1080f;
}
