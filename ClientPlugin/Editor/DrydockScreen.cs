using System;
using System.Collections.Generic;
using System.Linq;
using ClientPlugin.Editor.ShipCores;
using ClientPlugin.UI;
using Sandbox;
using Sandbox.Definitions;
using Sandbox.Engine.Utils;
using Sandbox.Game;
using Sandbox.Game.Entities;
using Sandbox.Game.GUI;
using Sandbox.Game.World;
using Sandbox.Graphics.GUI;
using Sandbox.ModAPI;
using VRage;
using VRage.Audio;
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
public sealed class DrydockScreen : MyModScreen
{
    private readonly OrbitCamera camera = new OrbitCamera();
    private readonly CameraControls cameraControls;
    private readonly BlockEyedropper eyedropper;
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
    private readonly EditorLayout layout;
    private readonly TopBar topBar;
    private readonly MenuHost menus;
    private readonly VariantPane variants;
    private readonly MessageBar messages = new MessageBar();
    private readonly ScreenLines lines;
    private readonly ChangelogWindow changelog;
    private readonly CorePanel corePanel;
    private readonly ConveyorOverlay conveyors;
    private readonly NonFunctionalFilter filter;

    private readonly EditFocus focus = new EditFocus();
    private readonly ExplorerPanel explorer = new ExplorerPanel();
    private float previousIntersectionDistance;
    private bool placerWasInHand;

    // The block last in hand, which the Build tool takes again
    private MyCubeBlockDefinition lastBlock;

    private MyCameraControllerEnum previousCameraMode;
    private MatrixD previousSpectatorView;

    // A click that closes a menu does nothing else
    private bool menuClosedThisFrame;
    private readonly SymmetryMenu symmetryMenu;
    private readonly SceneMenu sceneMenu;

#if DEBUG
    // The block builder's state as a line of text (Ctrl + Alt + D)
    private static bool showDiagnostics;
#endif

    private static MyCubeBuilder Builder => MyCubeBuilder.Static;

    public DrydockScreen()
        : base("Drydock")
    {
        cameraControls = new CameraControls(camera, FrameTarget, () => focus.Grid);
        eyedropper = new BlockEyedropper(ui, picker, placement);
        toolbar = new ToolbarStrip(text => ShowMessage(text, Color.OrangeRed));
        filter = new NonFunctionalFilter(focus);
        selectTool = new SelectTool(selection, focus, filter);
        properties = new PropertiesPanel(selection, focus);
        transform = new TransformTool(selection, ui, ShowMessage, filter);
        paint = new PaintTool(ui, picker, filter, () => transform.Tool == EditTool.Paint && Builder?.IsActivated != true && !CopyPaste.IsPasting && topBar.OpenMenu == null,
            () => transform.SetTool(EditTool.Select), ShowMessage);
        commands = new SelectionCommands(selection, ShowMessage, DropTransientState, filter);
        side = new SidePanel(ui, new PaintPanel(selection, focus, filter, ShowMessage, DropTransientState), paint,
            () => transform.Tool == EditTool.Paint && Builder?.IsActivated != true && !CopyPaste.IsPasting);
        undo = new UndoTool(selection, ShowMessage, () => transform.HasWaitingMove && transform.TryCancel(), DropTransientState);
        properties.DeleteRequested += commands.RequestDelete;
        properties.PaintRequested += commands.Paint;
        properties.FocusRequested += Focus;
        subassemblies = new SubassemblyTool(selection, ShowMessage, properties, explorer);
        symmetryMenu = new SymmetryMenu(ui, focus, selection, ShowMessage);
        sceneMenu = new SceneMenu(ui, camera);
        layout = new EditorLayout(ui, explorer, properties);
        corePanel = new CorePanel(ui, selection, ShowMessage);
        layout.CorePanelHeight = corePanel.Height;
        lines = new ScreenLines(ui);
        changelog = new ChangelogWindow(ui);
        conveyors = new ConveyorOverlay(ui, focus);
        picker.PassesThrough = filter.Filters;
        topBar = new TopBar(ui, layout, undo, () => side.ShowsPaint, () => symmetryMenu.IsOn, OverlaysMenu.AnyOn);
        topBar.BuildClicked += Build;
        topBar.ToolClicked += SwitchTool;
        topBar.CloseClicked += RequestClose;
        menus = new MenuHost(ui, topBar, new Dictionary<TopBarItem, IBarMenu>
        {
            [TopBarItem.Symmetry] = symmetryMenu,
            [TopBarItem.View] = new ViewMenu(ui, camera, FrameTarget, () => topBar.CloseMenu()),
            [TopBarItem.Overlays] = new OverlaysMenu(ui),
            [TopBarItem.Scene] = sceneMenu,
            [TopBarItem.Settings] = new SettingsMenu(ui),
        });
        variants = new VariantPane(ui, toolbar);
        explorer.GridClicked += PickGrid;
        explorer.FocusClicked += Focus;
        focus.Changed += explorer.Invalidate;
        clipboard = new ClipboardTool(selection, transform, commands, () => picker.Block, () => placement.RayStart, ShowMessage, DropTransientState);
        properties.CopyRequested += clipboard.CopyOnly;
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
        DrydockController.CameraBeforeEditor = (previousCameraMode, previousSpectatorView);
        CameraFov.Begin();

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
            camera.FrameBox(target.PositionComp.WorldAABB, CameraFov.Radians);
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
        UndoHistory.Track(selection);
        BuilderEdits.Open();
        clipboard.Open();

        side.Load(placement);

        toolbar.Open();
        Changelog.HideOldNewsOnFreshInstall();
        CoreGate.Notify = text => ShowMessage(text, Color.OrangeRed, 4000);
        CoreGate.NotifyAfter = text => messages.Append(text, Color.OrangeRed, 4000);
    }

    protected override void OnClosed(bool isUnloading)
    {
        DrydockController.Forget(this);
        CoreGate.Notify = null;
        CoreGate.NotifyAfter = null;
        HandCheck.Clear();
        BlockMarks.Clear();

        // Clearing the selection as the editor closes is not a step
        UndoHistory.Track(null);
        Icons.Release();
        OverlaySprites.Release();
        conveyors.Clear();
        filter.Release();
        cameraControls.EndDrag();
        picker.Clear();
        DropTransientState();
        side.Reset();
        selection.Clear();
        SubassemblyScope.CloseAll();
        toolbar.Close();
        DrydockController.HideBuilderGhost = false;
        DrydockController.CameraBeforeEditor = null;
        topBar.CloseMenu();
        Scene.LightDirection = null;
        CameraFov.End();
        MySector.ResetEyeAdaptation = true;

        // A paste committed by the end of recording must not select on a closing screen
        clipboard.Close();
        UndoHistory.Recording = false;
        BuilderEdits.Close();
        PasteGhosts.Reset();
        lines.Clear();
        Overlay.ForgetShells();
        DrydockController.RotationCubeArea = null;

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
        filter.Update();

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
        // Esc steps back one level: close the changelog or a menu, cancel a box selection, a handle drag or a waiting
        // move, stop pasting, leave the text box, stop placing, clear the selection, close a subassembly. With nothing
        // left to step back from, it opens the game's pause menu over the editor, like Esc in the game; the editor
        // closes with its hotkey or the Close button
        if (changelog.Close() || topBar.CloseMenu() || selectTool.TryCancel() || transform.TryCancel())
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
            OpenPauseMenu();
        return false;
    }

    /// <summary>The game's pause menu, as Esc opens it in the game. It opens over the editor, which stays open under it.</summary>
    private static void OpenPauseMenu()
    {
        MyGuiAudio.PlaySound(MyGuiSounds.HudMouseClick);
        MyGuiSandbox.AddScreen(MyGuiSandbox.CreateScreen(MyPerGameSettings.GUI.MainMenu, !MySandboxGame.IsPaused));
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
        // The editor hotkey is handled by DrydockController, both for opening and closing
        var input = MyInput.Static;
        menuClosedThisFrame = false;
        UpdateRay();
        transform.UpdateHover(IsMouseOverWorld && !selectTool.IsActive && topBar.OpenMenu == null);
        paint.Update(IsMouseOverWorld);
        HandleMouse(input);

        if (CopyPaste.IsPasting && !ui.KeyboardCaptured && !CopyPaste.HandleInput(IsMouseOverWorld))
            ShowMessage("The copy can't be pasted here", Color.OrangeRed);

        if (ui.KeyboardCaptured)
        {
            // Enter in the palette's search box takes the first block found. The other keys wait for the next frame,
            // so the same Enter doesn't also confirm an array or go back into the search box.
            side.HandleSearchKeys(input);
        }
        else if (!changelog.IsOpen)
        {
            cameraControls.HandleKeys(input);
            symmetryMenu.HandleKey(input);
            HandlePanelKeys(input);
            HandleSelectionKeys(input);
            toolbar.HandleKeys(input);
        }

        // A tool key is the editor's, also where the game's builder has a control on it (R switches the block's size)
        BuilderEdits.HandleInput(input, CanForwardToBuilder(input) && !TransformTool.IsToolKey(input));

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
               && topBar.OpenMenu == null
               && !menuClosedThisFrame
               && !selectTool.IsActive
               && !transform.CapturesMouse
               && !CopyPaste.IsPasting
               && !ui.KeyboardCaptured
               && !eyedropper.IsActive
               // The middle button is always kept from the builder, whichever button drags the camera: the game paints and
               // toggles the build planner with it
               && !input.IsMiddleMousePressed()
               && !input.IsNewKeyPressed(MyKeys.Escape)
               // The wheel zooms the camera, the builder would also cycle block variants with it
               && input.DeltaMouseScrollWheelValue() == 0;
    }

    private bool IsMouseOverWorld => !cameraControls.IsDragging && !ui.MouseOverUi;

    private void UpdateRay()
    {
        if (cameraControls.IsDragging || !MyScreenSpace.TryGetCursorPositionPixels(out var cursor))
            return;

        if (BlockPicker.TryGetRay(cursor, out var from, out var to))
            placement.SetRay(from, Vector3D.Normalize(to - from));
    }

    private void HandleMouse(IMyInput input)
    {
        if (cameraControls.IsDragging)
        {
            cameraControls.ContinueDrag(input, ViewportHeight, CameraFov.Radians);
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
        if (variants.HandleWheel(input, wheel))
            return;

        // Ctrl + wheel moves the paste preview closer or further (CopyPaste.HandleInput)
        if (wheel != 0 && input.IsAnyCtrlKeyPressed() && CopyPaste.IsPasting)
            return;

        if (ui.MouseOverUi)
            return;

        if (cameraControls.TryBeginDrag(input))
            return;

        // A click in the world while a menu is open only closes the menu
        if ((input.IsNewLeftMousePressed() || input.IsNewRightMousePressed()) && topBar.CloseMenu())
        {
            menuClosedThisFrame = true;
            return;
        }

        // With a block in hand, Alt + click takes the block under the cursor instead
        if (eyedropper.TryPress(input))
            return;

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
        cameraControls.Zoom(wheel);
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

        // Enter confirms a waiting array; otherwise it searches the block palette, also with a block in hand
        if (!transform.HasWaitingMove && IsPlain(input) && input.IsNewKeyPressed(MyKeys.Enter))
        {
            side.FocusSearch();
            return;
        }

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

    /// <summary>No Ctrl, Alt or Shift is held.</summary>
    private static bool IsPlain(IMyInput input) =>
        !input.IsAnyCtrlKeyPressed() && !input.IsAnyAltKeyPressed() && !input.IsAnyShiftKeyPressed();

    private void HandlePanelKeys(IMyInput input)
    {
        // G for the panel at the left, Shift + G for the grids panel at the right
        if (!input.IsAnyCtrlKeyPressed() && !input.IsAnyAltKeyPressed() && input.IsNewKeyPressed(MyKeys.G))
        {
            if (input.IsAnyShiftKeyPressed())
                topBar.ToggleGridsPanel();
            else
                topBar.ToggleSidePanel();
        }
#if DEBUG
        if (input.IsAnyCtrlKeyPressed() && input.IsAnyAltKeyPressed() && input.IsNewKeyPressed(MyKeys.D))
            showDiagnostics = !showDiagnostics;
#endif
    }

    #endregion

    #region Drawing

    protected override void OnDraw(float transitionAlpha)
    {
        ui.Begin(Config.Current.UiScale);
        CoreLimits.Tick();

        // The ghost block follows the cursor, hide it while the cursor is over the editor's panels and toolbar
        var dragging = cameraControls.IsDragging;
        DrydockController.HideBuilderGhost = dragging || ui.MouseOverUi || eyedropper.IsActive;

        if (!dragging && ui.HasMouse && !ui.MouseOverUi)
            picker.Update(ui.Mouse);
        else
            picker.Clear();

        // While placing, the builder draws its own ghost block and removal highlight
        var placing = Builder?.IsActivated == true;

        // The overlay goes under the outlines, which show what an action would act on
        conveyors.DrawWorld();
        cameraControls.DrawWorld(lines);
        transform.DrawUnder(lines);
        Overlay.DrawSelection(lines, selection, tint: Config.Current.SelectionTint && transform.Tool != EditTool.Paint);
        subassemblies.Draw(lines);
        paint.Draw(lines);
        side.DrawWorld(lines);
        corePanel.DrawWorld(lines);
        PasteGhosts.Draw(lines);
        BuilderEdits.Draw(lines);
        eyedropper.Draw(lines);
        if (picker.HasBlock && !placing && !selectTool.IsBoxing && !transform.IsOverHandle && !paint.InUse && !CopyPaste.IsPasting)
        {
            // Another grid is picked as a whole first
            if (selectTool.PicksWholeGrid(picker.Block))
                Overlay.DrawGridBox(lines, picker.Grid, hovered: true);
            else
                Overlay.DrawTarget(lines, Targets.Of(picker.Block));
        }

        symmetryMenu.DrawPlanes(lines, topBar.OpenMenu == TopBarItem.Symmetry);
        sceneMenu.DrawWorld(topBar.OpenMenu == TopBarItem.Scene);
        lines.Draw();

        // After BuilderEdits, which checks the block in hand against the core limits
        corePanel.Update(focus.Grid);
        corePanel.DrawWeights();

        // On top of everything in the world, under the editor's panels
        cameraControls.DrawPivot(ui);

        // The handles over the outlines
        transform.Draw();

        var current = placing ? Builder.CurrentBlockDefinition : null;
        if (current != null)
            lastBlock = current;

        side.Draw(layout.Side);
        explorer.Draw(ui, layout.Explorer, focus, selection);
        corePanel.Draw(layout.CorePanel);
        properties.Draw(ui, layout.Properties);
        topBar.Draw(placing, transform.Tool);
        conveyors.DrawLegend(topBar.Free);

        // Under the bar (or at the top, with the bar at the left): the opened subassembly, then the tool's options
        var options = topBar.OptionsTop;
        var below = subassemblies.DrawOpenedPath(ui, options.Y, options.X);
        paint.DrawBar(new Vector2(options.X, below));

        // The block builder's rotation cube, in the free space at the top right, clear of the panels
        var free = topBar.Free;
        DrydockController.RotationCubeArea = layout.RotationCube(free);

        toolbar.Draw(ui, BuilderBlocks.IsActiveBlock);
        eyedropper.Update();
        var aboveToolbar = (toolbar.Area.Width > 0 ? toolbar.Area.Y : ui.Screen.Bottom - layout.Margin) - layout.Gap;
        var toolbarCenter = toolbar.Area.Width > 0 ? toolbar.Area.Center.X : ui.Screen.Center.X;
        var aboveWaiting = transform.DrawWaitingBox(new Vector2(toolbarCenter, aboveToolbar), layout.Gap);
        if (PasteGhosts.Status is { } pasteStatus)
            aboveWaiting = MessageBar.DrawLine(ui, pasteStatus.Text, pasteStatus.Color, new Vector2(toolbarCenter, aboveWaiting)) - layout.Gap;
        messages.Draw(ui, new Vector2(toolbarCenter, aboveWaiting));
        variants.Draw(current, messages.Top - layout.Gap);
        selectTool.Draw(ui);
#if DEBUG
        if (showDiagnostics)
            BuilderDiagnostics.Draw(ui, new Vector2(free.X + layout.Gap, free.Bottom - ui.LineHeight), placement);
#endif
        menus.Draw();
        changelog.Draw(layout.Margin);

        ui.End();

        // While Alt takes a colour or a block, the cursor is an eyedropper with its tip on the block it takes from
        var eyedropping = !dragging && ((paint.IsEyedropping && ui.HasMouse && !ui.MouseOverUi) || eyedropper.ShowsCursor);
        DrawMouseCursor = !dragging && !eyedropping;
        if (eyedropping)
            Icons.DrawCursor(ui, Icon.Eyedropper, ui.Mouse);
    }

    /// <summary>Another tool puts the block in hand away and ends a paste.</summary>
    private void SwitchTool(EditTool tool)
    {
        if (Builder?.IsActivated == true)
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

    private void ShowMessage(string text, Color color, int milliseconds = 2500) => messages.Show(text, color, milliseconds);

    #endregion

    #region Targeting

    private void FrameTarget()
    {
        var target = focus.Grid;
        if (target == null)
            return;

        camera.SetFrame(target.WorldMatrix);
        camera.FrameBox(target.PositionComp.WorldAABB, CameraFov.Radians);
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

    private static float ViewportHeight => MySector.MainCamera?.Viewport.Height ?? 1080f;
}
