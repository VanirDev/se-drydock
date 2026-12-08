using System;
using System.Collections.Generic;
using System.Linq;
using ClientPlugin.UI;
using Sandbox.Definitions;
using Sandbox.Engine.Utils;
using Sandbox.Game;
using Sandbox.Game.Entities;
using Sandbox.Game.World;
using Sandbox.ModAPI;
using VRage;
using VRage.Game;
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
    private readonly OrbitCamera camera = new OrbitCamera();
    private readonly BlockPicker picker = new BlockPicker();
    private readonly Ui ui = new Ui();
    private readonly MouseRayPlacementProvider placement = new MouseRayPlacementProvider();
    private readonly ToolbarStrip toolbar;
    private readonly Selection selection = new Selection();
    private readonly SelectTool selectTool;
    private readonly PropertiesPanel properties;
    private readonly TransformTool transform;
    private readonly SelectionCommands commands;
    private readonly UndoTool undo;
    private readonly ClipboardTool clipboard;
    private readonly PaintTool paint;
    private readonly SidePanel side;
    private readonly SubassemblyTool subassemblies;

    private readonly EditFocus focus = new EditFocus();
    private readonly ExplorerPanel explorer = new ExplorerPanel();
    private float previousIntersectionDistance;
    private bool placerWasInHand;

    // The block last in hand, which the Build tool takes again
    private MyCubeBlockDefinition lastBlock;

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
    private readonly SymmetryMenu symmetryMenu;
    private readonly ViewMenu viewMenu;

#if DEBUG
    // The block builder's state as a line of text (Ctrl + Alt + D)
    private static bool showDiagnostics;
#endif

    /// <summary>A dropdown menu's size and contents.</summary>
    /// <param name="Spacing">The extra space between the menu's groups of rows, in pixels at 1080p.</param>
    private readonly record struct MenuLayout(float Width, int Rows, float Spacing, Action<RectangleF, float> Draw);

    private enum Menu
    {
        None,
        View,
        Scene,
        Symmetry,
    }

    private enum DragMode
    {
        None,
        Orbit,
        Pan,
    }

    private static MyCubeBuilder Builder => MyCubeBuilder.Static;

    public ShipyardScreen()
        : base("Shipyard")
    {
        toolbar = new ToolbarStrip(text => ShowMessage(text, Color.OrangeRed));
        selectTool = new SelectTool(selection, focus);
        properties = new PropertiesPanel(selection, focus);
        transform = new TransformTool(selection, ui, ShowMessage);
        paint = new PaintTool(ui, picker, () => transform.Tool == EditTool.Paint && Builder?.IsActivated != true && !CopyPaste.IsPasting && openMenu == Menu.None,
            () => transform.SetTool(EditTool.Select), ShowMessage);
        commands = new SelectionCommands(selection, ShowMessage, DropTransientState);
        side = new SidePanel(new PaintPanel(selection, focus, ShowMessage, DropTransientState), paint,
            () => transform.Tool == EditTool.Paint && Builder?.IsActivated != true && !CopyPaste.IsPasting);
        undo = new UndoTool(selection, ShowMessage, () => transform.HasWaitingMove && transform.TryCancel(), DropTransientState);
        properties.DeleteRequested += commands.RequestDelete;
        properties.PaintRequested += commands.Paint;
        properties.FocusRequested += Focus;
        subassemblies = new SubassemblyTool(selection, ShowMessage, properties, explorer);
        symmetryMenu = new SymmetryMenu(ui, focus, selection, ShowMessage);
        viewMenu = new ViewMenu(ui, camera, FrameTarget, () => openMenu = Menu.None);
        explorer.GridClicked += PickGrid;
        explorer.FocusClicked += Focus;
        focus.Changed += explorer.Invalidate;
        clipboard = new ClipboardTool(selection, transform, commands, () => picker.Block, () => placement.RayStart, ShowMessage, DropTransientState);
        properties.CopyRequested += clipboard.CopyInPlace;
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

        focus.Set(EditFocus.FindInView());
        var target = focus.Grid;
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

        // Grids stay in one piece while editing, they split when the editor closes
        HeldSplits.Begin();

        // Everything done to grids from here on can be undone
        UndoHistory.Recording = true;
        BuilderEdits.Open();
        clipboard.Open();

        side.Load(placement);

        toolbar.Open();
    }

    protected override void OnClosed(bool isUnloading)
    {
        Icons.Release();
        EndDrag();
        picker.Clear();
        DropTransientState();
        side.Reset();
        selection.Clear();
        SubassemblyScope.CloseAll();
        toolbar.Close();
        ShipyardController.HideBuilderGhost = false;
        ShipyardController.CameraBeforeEditor = null;
        openMenu = Menu.None;
        Scene.LightDirection = null;
        MySector.ResetEyeAdaptation = true;

        // A paste committed by the end of recording must not select on a closing screen
        clipboard.Close();
        UndoHistory.Recording = false;
        BuilderEdits.Close();
        Overlay.ForgetShells();
        Patches.RotationHintsPlacementPatch.Area = null;

        // The grids that are in pieces split now, the editor asked before closing
        HeldSplits.End(isUnloading);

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
        focus.Update();

        selection.Prune();
        UndoHistory.Update();
        CopyPaste.Update();
        transform.Update();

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
        // Esc steps back one level: close a menu, cancel a box selection, a handle drag or a waiting move, stop
        // pasting, leave the text box, stop placing, clear the selection, close a subassembly, then close the editor
        if (openMenu != Menu.None)
        {
            openMenu = Menu.None;
            return false;
        }

        if (selectTool.TryCancel())
            return false;

        if (transform.TryCancel())
            return false;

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

        if (paint.TryCancel())
            return false;

        if (!selection.IsEmpty)
            selection.Clear();
        else if (!subassemblies.CloseOne())
            RequestClose();
        return false;
    }

    /// <summary>Closes the editor, after asking first when grids would split (<see cref="HeldSplits"/>).</summary>
    public void RequestClose() => HeldSplits.ConfirmClose(Close, loose =>
    {
        selection.Set(loose);
        ShowMessage($"Selected the loose pieces: {Counts.Blocks(selection.Count)}", Theme.Warning, 4000);
    });

    #endregion

    #region Input

    protected override void OnHandleInput()
    {
        // The editor hotkey is handled by ShipyardController, both for opening and closing
        var input = MyInput.Static;
        menuClosedThisFrame = false;
        UpdateRay();
        transform.UpdateHover(IsMouseOverWorld && !selectTool.IsActive && openMenu == Menu.None);
        paint.Update(IsMouseOverWorld);
        HandleMouse(input);

        if (CopyPaste.IsPasting && !ui.KeyboardCaptured && !CopyPaste.HandleInput(IsMouseOverWorld))
            ShowMessage("The copy can't be pasted here", Color.OrangeRed);

        if (!ui.KeyboardCaptured)
        {
            HandleViewKeys(input);
            symmetryMenu.HandleKey(input);
            HandlePanelKeys(input);
            HandleSelectionKeys(input);
            toolbar.HandleKeys(input);
        }

        BuilderEdits.HandleInput(input, CanForwardToBuilder(input));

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
               && !transform.CapturesMouse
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
                selectTool.Update(input, held, () => focus.GridsWith(selection));
            }

            return;
        }

        // Handle drags and paint strokes follow the mouse anywhere, also over the panels; Shift + wheel sizes the brush
        if (transform.ContinueDrag(input) || paint.ContinueStroke(input) || paint.HandleKeys(input))
            return;

        // Ctrl + wheel steps through the variants of the block in hand wherever the cursor is, including over
        // the variant pane, which can be clicked and so counts as UI
        var wheel = Ui.WheelNotches;
        if (wheel != 0 && input.IsAnyCtrlKeyPressed() && Builder?.IsActivated == true)
        {
            BuilderBlocks.CycleVariant(wheel > 0 ? -1 : 1);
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
            if (paint.TryPress(input) || transform.TryPress())
                return;

            // With no grid being edited yet, the first grid clicked becomes the focus
            if (focus.Grid == null && picker.Grid != null)
                Focus(picker.Grid);
            selectTool.Press(cursor, picker.Block);
            return;
        }

        // The plain wheel zooms (the game would step through block variants with it)
        if (wheel != 0)
            camera.Zoom(wheel, Config.Current.ZoomStep);
    }

    private static bool TryGetCursor(out Vector2 cursor) => MyScreenSpace.TryGetCursorPositionPixels(out cursor);

    private void HandleSelectionKeys(IMyInput input)
    {
        // The game's colour picker key, also while placing
        if (input.IsNewGameControlPressed(MyControlsSpace.COLOR_PICKER) && !selectTool.IsActive)
        {
            Painter.OpenColorPicker();
            return;
        }

        if (selectTool.IsActive || transform.CapturesMouse)
            return;

        // Undo and redo, subassemblies, also while a block is in hand
        if (undo.HandleKeys(input) || subassemblies.HandleKeys(input))
            return;

        // Copy, cut and paste, also while a block is in hand or a move waits
        if (clipboard.HandleKeys(input))
            return;

        // The tool keys. While a move waits, the other selection keys wait.
        if (transform.HandleKeys(input))
            return;

        if (Builder?.IsActivated == true || CopyPaste.IsPasting)
            return;

        if (input.IsNewKeyPressed(MyKeys.Delete))
            commands.RequestDelete();
        else if (input.IsAnyCtrlKeyPressed() && input.IsNewKeyPressed(MyKeys.A))
            commands.SelectAll(focus.GridsWith(selection));
    }

    /// <summary>Drops what only lives while the user does something: a click or box, a waiting move, the paste preview.</summary>
    private void DropTransientState()
    {
        paint.Reset();
        selectTool.Cancel();
        transform.Close();
        CopyPaste.Cancel();
    }

    private void BeginDrag(IMyInput input, DragMode mode)
    {
        drag = mode;
        dragAnchor = input.GetMousePosition();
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
        ShipyardController.HideBuilderGhost = false;
    }

    private void HandlePanelKeys(IMyInput input)
    {
        var plain = !input.IsAnyCtrlKeyPressed() && !input.IsAnyAltKeyPressed() && !input.IsAnyShiftKeyPressed();
        if (plain && input.IsNewKeyPressed(MyKeys.G))
            ToggleSidePanel();
#if DEBUG
        if (input.IsAnyCtrlKeyPressed() && input.IsAnyAltKeyPressed() && input.IsNewKeyPressed(MyKeys.D))
            showDiagnostics = !showDiagnostics;
#endif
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
        Overlay.Ui = ui;
        transform.DrawUnder();
        Overlay.DrawSelection(selection, tint: Config.Current.SelectionTint && transform.Tool != EditTool.Paint);
        subassemblies.Draw();
        paint.Draw();
        side.DrawWorld();
        PasteGhosts.Draw();
        BuilderEdits.Draw();
        if (picker.HasBlock && !placing && !selectTool.IsBoxing && !transform.IsOverHandle && !paint.InUse && !CopyPaste.IsPasting)
        {
            // Another grid is picked as a whole first
            if (selectTool.PicksWholeGrid(picker.Block))
                Overlay.DrawGridBox(picker.Grid, hovered: true);
            else
                Overlay.DrawTarget(Targets.Of(picker.Block));
        }

        if (drag != DragMode.None)
            Overlay.DrawPivot(camera);

        // While the scene menu is open, show where the light comes from
        symmetryMenu.DrawPlanes(openMenu == Menu.Symmetry);
        if (openMenu == Menu.Scene && Scene.LightDirection.HasValue)
            Overlay.DrawLightDirection(camera, Scene.LightDirection.Value);

        // The handles over the outlines
        transform.Draw();

        var current = placing ? Builder.CurrentBlockDefinition : null;
        if (current != null)
            lastBlock = current;

        var free = FreeArea;
        side.Draw(ui, SideArea, current);
        explorer.Draw(ui, ExplorerArea, focus, selection);
        properties.Draw(ui, PropertiesArea);
        var bar = DrawTopBar(placing);
        DrawPanelTab(placing);

        // Under the bar: the opened subassembly, then the tool's options
        var below = subassemblies.DrawOpenedPath(ui, bar.Bottom + Gap, bar.Center.X);
        paint.DrawBar(new Vector2(bar.Center.X, below));
        transform.DrawMoveBar(new Vector2(bar.Center.X, below));

        // The block builder's rotation cube, in the free space at the top right, clear of the panels
        var hintsHeight = Math.Min(ui.Px(250), free.Height / 3);
        var hintsWidth = Math.Min(hintsHeight * 1.45f, free.Width / 2);
        Patches.RotationHintsPlacementPatch.Area = new RectangleF(free.Right - hintsWidth, free.Y, hintsWidth, hintsHeight);

        toolbar.Draw(ui, BuilderBlocks.IsActiveBlock);
        var messageBottom = (toolbar.Area.Width > 0 ? toolbar.Area.Y : ui.Screen.Bottom - Margin) - Gap;
        DrawMessage(messageBottom);
        DrawVariantPane(current, messageBottom - ui.Px(30) - Gap);
        selectTool.Draw(ui);
#if DEBUG
        if (showDiagnostics)
            BuilderDiagnostics.Draw(ui, new Vector2(free.X + Gap, free.Bottom - ui.LineHeight), placement);
#endif
        DrawMenus();

        ui.End();

        // While Alt takes a colour, the cursor is an eyedropper with its tip on the block it takes from
        var eyedropper = drag == DragMode.None && paint.IsEyedropping && ui.HasMouse && !ui.MouseOverUi;
        DrawMouseCursor = drag == DragMode.None && !eyedropper;
        if (eyedropper)
            Icons.DrawCursor(ui, Icon.Eyedropper, ui.Mouse);
    }

    private float Margin => ui.Px(8);

    private float Gap => ui.Px(6);

    private float BarHeight => ui.Px(34);

    private RectangleF SideArea => new RectangleF(ui.Screen.X + Margin, ui.Screen.Y + Margin, ui.Px(470), ui.Screen.Height - 2 * Margin);

    private float RightColumnWidth => ui.Px(380);

    private RectangleF ExplorerArea =>
        new RectangleF(ui.Screen.Right - Margin - RightColumnWidth, ui.Screen.Y + Margin, RightColumnWidth, explorer.Height(ui));

    private RectangleF PropertiesArea
    {
        get
        {
            var explorerArea = ExplorerArea;
            var top = explorerArea.Bottom + Gap;
            var available = ui.Screen.Bottom - Margin - top;
            return new RectangleF(explorerArea.X, top, explorerArea.Width, Math.Max(0, Math.Min(available, properties.Height(ui, available))));
        }
    }

    /// <summary>The part of the screen between the side panel and the right column, under the top bar, where the world shows.</summary>
    private RectangleF FreeArea
    {
        get
        {
            var left = Config.Current.ShowSidePanel ? SideArea.Right + Gap : ui.Screen.X + Margin;
            var right = ui.Screen.Right - Margin - RightColumnWidth - Gap;
            var top = TopBarArea.Bottom + Gap;
            return new RectangleF(left, top, Math.Max(0, right - left), Math.Max(0, ui.Screen.Bottom - Margin - top));
        }
    }

    private enum TopBarItem
    {
        Panel,
        Build,
        Select,
        Move,
        Rotate,
        Paint,
        Undo,
        Redo,
        Symmetry,
        View,
        Scene,
        Color,
        Close,
    }

    // Groups of the top bar, left to right. The side panel's toggle is a tab of its own (PanelTabArea).
    private static readonly TopBarItem[][] TopBarGroups =
    {
        new[] { TopBarItem.Build, TopBarItem.Select, TopBarItem.Move, TopBarItem.Rotate, TopBarItem.Paint },
        new[] { TopBarItem.Undo, TopBarItem.Redo },
        new[] { TopBarItem.Symmetry, TopBarItem.View, TopBarItem.Scene },
        new[] { TopBarItem.Color },
        new[] { TopBarItem.Close },
    };

    // Where the top bar's buttons were drawn, for the menus that open under them
    private readonly Dictionary<TopBarItem, RectangleF> topBarButtons = new Dictionary<TopBarItem, RectangleF>();

    private float TopBarButton => ui.Px(38);

    private float TopBarPadding => ui.Px(4);

    private float TopBarSeparator => ui.Px(11);

    private float TopBarHeight => TopBarButton + 2 * TopBarPadding;

    /// <summary>
    /// The side panel's toggle: a tab on the outside of the panel's top right corner, or at the top left of the
    /// screen while the panel is hidden.
    /// </summary>
    private RectangleF PanelTabArea =>
        Config.Current.ShowSidePanel
            ? new RectangleF(SideArea.Right - ui.Px(1), SideArea.Y, TopBarHeight, TopBarHeight)
            : new RectangleF(ui.Screen.X + Margin, ui.Screen.Y + Margin, TopBarHeight, TopBarHeight);

    /// <summary>The top bar: centred at the top of the screen, moved in between the panel tab and the right column when it would overlap them.</summary>
    private RectangleF TopBarArea
    {
        get
        {
            var width = 2 * TopBarPadding + TopBarGroups.Sum(group => group.Length) * TopBarButton + (TopBarGroups.Length - 1) * TopBarSeparator;
            var left = PanelTabArea.Right + Gap;
            var right = ui.Screen.Right - Margin - RightColumnWidth - Gap;
            var x = right - left >= width ? MathHelper.Clamp(ui.Screen.Center.X - width / 2, left, right - width) : (left + right - width) / 2;
            return new RectangleF(x, ui.Screen.Y + Margin, width, TopBarHeight);
        }
    }

    private void ToggleSidePanel()
    {
        Config.Current.ShowSidePanel = !Config.Current.ShowSidePanel;
        if (!Config.Current.ShowSidePanel)
            ui.ClearFocus();
    }

    /// <summary>
    /// The tools and the editor's commands as a row of icons at the top of the screen. Tooltips, menus and the
    /// tool's options open under it. Returns the bar.
    /// </summary>
    private RectangleF DrawTopBar(bool placing)
    {
        var bar = TopBarArea;
        ui.Panel(bar);

        var x = bar.X + TopBarPadding;
        for (var g = 0; g < TopBarGroups.Length; g++)
        {
            if (g > 0)
            {
                ui.VerticalDivider(x + TopBarSeparator / 2, bar.Center.Y, TopBarButton - ui.Px(14));
                x += TopBarSeparator;
            }

            foreach (var item in TopBarGroups[g])
            {
                var rect = topBarButtons[item] = new RectangleF(x, bar.Y + TopBarPadding, TopBarButton, TopBarButton);
                x += TopBarButton;
                var isMenu = item is TopBarItem.Symmetry or TopBarItem.View or TopBarItem.Scene;
                if (ui.IconButton(rect, IsTopBarItemActive(item, placing), TopBarHint(item, placing), new Vector2(rect.X, bar.Bottom + Gap), out var color, accent: !isMenu))
                    OnTopBarItem(item, placing);
                DrawTopBarIcon(item, rect, color);
            }
        }

        return bar;
    }

    /// <summary>The side panel's toggle, at <see cref="PanelTabArea"/>.</summary>
    private void DrawPanelTab(bool placing)
    {
        var tab = PanelTabArea;
        ui.Panel(tab);
        var rect = new RectangleF(tab.X + TopBarPadding, tab.Y + TopBarPadding, TopBarButton, TopBarButton);
        if (ui.IconButton(rect, false, TopBarHint(TopBarItem.Panel, placing), new Vector2(tab.X, tab.Bottom + Gap), out var color))
            ToggleSidePanel();
        DrawTopBarIcon(TopBarItem.Panel, rect, color);
    }

    private void DrawTopBarIcon(TopBarItem item, RectangleF button, Color color)
    {
        var icon = ui.Px(20);
        if (item == TopBarItem.Color)
        {
            var swatch = new RectangleF(button.Center.X - icon * 0.4f, button.Center.Y - icon * 0.4f, icon * 0.8f, icon * 0.8f);
            ui.Fill(swatch, Painter.CurrentColor);
            ui.Outline(swatch, color * 0.8f);
            return;
        }

        var iconRect = new RectangleF(button.Center.X - icon / 2, button.Center.Y - icon / 2, icon, icon);
        Icons.Draw(ui, TopBarIcon(item), iconRect, color, filled: item == TopBarItem.Panel && Config.Current.ShowSidePanel);

        // Symmetry that is on shows as a dot in the button's corner
        if (item == TopBarItem.Symmetry && symmetryMenu.IsOn)
            ui.Fill(new RectangleF(button.Right - ui.Px(9), button.Y + ui.Px(5), ui.Px(4), ui.Px(4)), Theme.Accent);
    }

    private bool IsTopBarItemActive(TopBarItem item, bool placing) => item switch
    {
        TopBarItem.Build => placing,
        TopBarItem.Select => !placing && transform.Tool == EditTool.Select,
        TopBarItem.Move => !placing && transform.Tool == EditTool.Move,
        TopBarItem.Rotate => !placing && transform.Tool == EditTool.Rotate,
        TopBarItem.Paint => !placing && transform.Tool == EditTool.Paint,
        TopBarItem.Symmetry => openMenu == Menu.Symmetry,
        TopBarItem.View => openMenu == Menu.View,
        TopBarItem.Scene => openMenu == Menu.Scene,
        _ => false,
    };

    private static Icon TopBarIcon(TopBarItem item) => item switch
    {
        TopBarItem.Panel => Icon.Panel,
        TopBarItem.Build => Icon.Build,
        TopBarItem.Select => Icon.Select,
        TopBarItem.Move => Icon.Move,
        TopBarItem.Rotate => Icon.Rotate,
        TopBarItem.Paint => Icon.Paint,
        TopBarItem.Undo => Icon.Undo,
        TopBarItem.Redo => Icon.Redo,
        TopBarItem.Symmetry => Icon.Symmetry,
        TopBarItem.View => Icon.View,
        TopBarItem.Scene => Icon.Scene,
        _ => Icon.Close,
    };

    private string TopBarHint(TopBarItem item, bool placing)
    {
        // A menu's button has no tooltip while its menu is open
        if (IsTopBarItemActive(item, placing) && item is TopBarItem.Symmetry or TopBarItem.View or TopBarItem.Scene)
            return null;

        var symmetryKey = MyInput.Static.GetGameControl(MyControlsSpace.USE_SYMMETRY)?.GetControlButtonName(MyGuiInputDeviceEnum.Keyboard);
        return item switch
        {
            TopBarItem.Panel => $"{(side.ShowsPaint ? "Paint panel" : "Block palette")}\tG\nShows or hides the panel at the left",
            TopBarItem.Build => "Build\nClick: the last block in hand again\n1-9: a toolbar slot\nLMB: place\nRMB: remove\nCtrl + drag: a line\nCtrl + Shift + drag: a plane\n" +
                              "Ctrl + wheel: variant\nPgUp-Del: turn the block\nEsc: put it away",
            TopBarItem.Select => "Select\tQ\nLMB: select\nShift / Ctrl: add / toggle\nDrag: box select\nFace handles: grow / shrink\nDouble click: open a subassembly\n" +
                               "Ctrl + A: select all\nDel: remove",
            TopBarItem.Move => "Move\tW\nDrag an arrow: along an axis\nDrag a square: in a plane\nEsc: cancel",
            TopBarItem.Rotate => "Rotate\tE\nDrag a ring: quarter turns\nEsc: cancel",
            TopBarItem.Paint => "Paint\tB\nLMB: paint, drag to keep painting\nShift + wheel, [ ]: radius\nAlt + click: take a block's colour\nEsc: back to Select",
            TopBarItem.Undo => undo.UndoHint,
            TopBarItem.Redo => undo.RedoHint,
            TopBarItem.Symmetry => $"Symmetry{(string.IsNullOrEmpty(symmetryKey) ? "" : "\t" + symmetryKey)}\nMirror mode, the mirror planes and rotational symmetry of the grid",
            TopBarItem.View => "View\nF: frame the grid\nNumpad 1 / 3 / 7: front, right, top\nCtrl + numpad: the opposite side\nNumpad 5: isometric\nMMB drag: orbit\n" +
                             "Shift + MMB drag: pan\nWheel: zoom",
            TopBarItem.Scene => "Scene\nBackdrop, light direction and ambient light",
            TopBarItem.Color => "Colour and skin\tP\nWhat blocks are built and painted with. Click to choose",
            _ => "Close the editor\tEsc\nBack to the character",
        };
    }

    private void OnTopBarItem(TopBarItem item, bool placing)
    {
        switch (item)
        {
            case TopBarItem.Panel:
                ToggleSidePanel();
                break;
            case TopBarItem.Build:
                Build();
                break;
            case TopBarItem.Select:
                SwitchTool(EditTool.Select, placing);
                break;
            case TopBarItem.Move:
                SwitchTool(EditTool.Move, placing);
                break;
            case TopBarItem.Rotate:
                SwitchTool(EditTool.Rotate, placing);
                break;
            case TopBarItem.Paint:
                SwitchTool(EditTool.Paint, placing);
                break;
            case TopBarItem.Undo:
                undo.Undo();
                break;
            case TopBarItem.Redo:
                undo.Redo();
                break;
            case TopBarItem.Symmetry:
                ToggleMenu(Menu.Symmetry);
                break;
            case TopBarItem.View:
                ToggleMenu(Menu.View);
                break;
            case TopBarItem.Scene:
                ToggleMenu(Menu.Scene);
                break;
            case TopBarItem.Color:
                Painter.OpenColorPicker();
                break;
            case TopBarItem.Close:
                RequestClose();
                break;
        }
    }

    private void ToggleMenu(Menu menu) => openMenu = openMenu == menu ? Menu.None : menu;

    /// <summary>Another tool puts the block in hand away and ends a paste.</summary>
    private void SwitchTool(EditTool tool, bool placing)
    {
        if (placing)
            BlockInHand.PutAway();
        CopyPaste.Cancel();
        transform.SetTool(tool);
    }

    /// <summary>The Build tool takes the last block used again; before any, it shows the palette to pick one from.</summary>
    private void Build()
    {
        if (Builder?.IsActivated == true)
            return;

        if (lastBlock != null)
        {
            BuilderBlocks.SelectBlock(lastBlock, placement);
            return;
        }

        Config.Current.ShowSidePanel = true;
        ShowMessage("Pick a block in the palette, or a toolbar slot (1-9)", Theme.Accent);
    }

    private static int Now => Sandbox.MySandboxGame.TotalGamePlayTimeInMilliseconds;

    private void DrawMenus()
    {
        if (openMenu == Menu.None)
            return;

        var layout = openMenu switch
        {
            Menu.View => new MenuLayout(280, viewMenu.Rows, ViewMenu.Spacing, viewMenu.Draw),
            Menu.Scene => new MenuLayout(340, 1 + 4 + 1 + 1, 8 + 8 + 4, DrawSceneMenu),
            _ => new MenuLayout(440, symmetryMenu.Rows, 16, symmetryMenu.Draw),
        };

        var anchor = topBarButtons.TryGetValue(openMenu switch { Menu.View => TopBarItem.View, Menu.Scene => TopBarItem.Scene, _ => TopBarItem.Symmetry }, out var button)
            ? button
            : new RectangleF(ui.Screen.Center.X, ui.Screen.Y + Margin, 0, 0);
        var rowHeight = ui.Px(26);
        var padding = ui.Px(8);
        var height = 2 * padding + layout.Rows * rowHeight + ui.Px(layout.Spacing);
        var width = ui.Px(layout.Width);
        var left = MathHelper.Clamp(anchor.X, ui.Screen.X + Margin, Math.Max(ui.Screen.X + Margin, ui.Screen.Right - Margin - width));
        var rect = new RectangleF(left, anchor.Bottom + TopBarPadding + Gap, width, height);

        // A click outside the menu and its button closes it
        var clickedOutside = MyInput.Static.IsNewLeftMousePressed() && ui.HasMouse && !rect.Contains(ui.Mouse) && !anchor.Contains(ui.Mouse);

        using (ui.Popup(rect))
        {
            var inner = new RectangleF(rect.X + padding, rect.Y + padding, rect.Width - 2 * padding, rect.Height - 2 * padding);
            layout.Draw(inner, rowHeight);
        }

        if (clickedOutside)
            openMenu = Menu.None;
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
    private void DrawVariantPane(MyCubeBlockDefinition current, float bottom)
    {
        if (!MyInput.Static.IsAnyCtrlKeyPressed())
            variantPaneUntil = 0;

        if (current == null || Now >= variantPaneUntil)
            return;

        var variants = BuilderBlocks.GetVariants();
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
        var pane = new RectangleF(x, bottom - height, width, height);

        ui.Panel(pane);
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
                    BuilderBlocks.SetVariant(variant);
            }
        }

        // More variants above or below the visible rows
        if (firstRow > 0)
            ui.Label(new Vector2(pane.Right - padding, pane.Y), "...", Theme.TextDim, MyGuiDrawAlignEnum.HORISONTAL_RIGHT_AND_VERTICAL_BOTTOM);
        if (firstRow + rows < totalRows)
            ui.Label(new Vector2(pane.Right - padding, pane.Bottom), "...", Theme.TextDim, MyGuiDrawAlignEnum.HORISONTAL_RIGHT_AND_VERTICAL_TOP);
    }

    public void ShowMessage(string text, Color color, int milliseconds = 2500)
    {
        message = text;
        messageColor = color;
        messageUntil = Now + milliseconds;
    }

    /// <summary>A short message centred above the status, with a bar in its colour, fading out at the end.</summary>
    private void DrawMessage(float bottom)
    {
        var remaining = messageUntil - Now;
        if (message == null || remaining <= 0)
            return;

        var alpha = Math.Min(1f, remaining / 500f);
        var size = ui.MeasureText(message) + new Vector2(ui.Px(28), ui.Px(12));
        var rect = new RectangleF(ui.Screen.Center.X - size.X / 2, bottom - size.Y, size.X, size.Y);
        ui.Fill(rect, Theme.Tooltip * alpha);
        ui.Outline(rect, Theme.Border * alpha);
        ui.Fill(new RectangleF(rect.X, rect.Y, ui.Px(3), rect.Height), messageColor * alpha);
        ui.Label(new Vector2(rect.Center.X + ui.Px(2), rect.Center.Y), message, Theme.Text * alpha, MyGuiDrawAlignEnum.HORISONTAL_CENTER_AND_VERTICAL_CENTER);
    }

    #endregion

    #region Targeting

    private void FrameTarget()
    {
        var target = focus.Grid;
        if (target == null)
            return;

        camera.SetFrame(target.WorldMatrix);
        camera.FrameBox(target.PositionComp.WorldAABB, VerticalFov);
    }

    /// <summary>Makes the grid the one being edited and centres the camera on it. Its blocks stay selected one by one.</summary>
    private void Focus(MyCubeGrid grid)
    {
        if (grid == null || grid.MarkedForClose)
            return;

        if (grid != focus.Grid)
            ShowMessage($"Editing {grid.DisplayName}", Theme.Accent);
        focus.Set(grid);
        FrameTarget();
    }

    /// <summary>A grid picked in the panel: the focus is framed, other grids are selected as a whole (Shift adds, Ctrl toggles).</summary>
    private void PickGrid(MyCubeGrid grid)
    {
        if (grid == focus.Grid)
            FrameTarget();
        else
            selection.Apply(grid.GetBlocks().ToList(), Selection.ModeFromKeys(MyInput.Static));
    }

    #endregion

    private static readonly HarmonyLib.AccessTools.FieldRef<MyThirdPersonSpectator, bool> ThirdPersonSaveSettingsPending =
        HarmonyLib.AccessTools.FieldRefAccess<MyThirdPersonSpectator, bool>("m_saveSettings");

    private static float VerticalFov => MySector.MainCamera?.FieldOfView ?? MathHelper.ToRadians(70);

    private static float ViewportHeight => MySector.MainCamera?.Viewport.Height ?? 1080f;
}
